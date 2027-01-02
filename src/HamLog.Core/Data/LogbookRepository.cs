using System.Globalization;
using System.Text;
using System.Text.Json;
using HamLog.Core.Models;
using HamLog.Core.Util;
using Microsoft.Data.Sqlite;

namespace HamLog.Core.Data;

public sealed class LogbookRepository : ILogbookRepository
{
    private const int SqliteConstraintUnique = 2067; // SQLITE_CONSTRAINT_UNIQUE

    private readonly LogbookDatabase _database;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public LogbookRepository(LogbookDatabase database)
    {
        _database = database;
    }

    public async Task<long> AddAsync(Qso qso, bool skipDuplicates = true, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(qso);
        Normalize(qso);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            await using var command = CreateInsertCommand(connection, skipDuplicates);
            BindQso(command, qso, skipDuplicates);
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return result is null or DBNull ? 0 : Convert.ToInt64(result, CultureInfo.InvariantCulture);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<int> AddRangeAsync(
        IEnumerable<Qso> qsos,
        bool skipDuplicates = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(qsos);
        var items = qsos as IReadOnlyCollection<Qso> ?? qsos.ToList();
        if (items.Count == 0) return 0;

        foreach (var qso in items) Normalize(qso);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = CreateInsertCommand(connection, skipDuplicates);
            command.Transaction = (SqliteTransaction)transaction;

            var inserted = 0;
            foreach (var qso in items)
            {
                BindQso(command, qso, skipDuplicates);
                var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (result is not null and not DBNull) inserted++;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return inserted;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task UpdateAsync(Qso qso, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(qso);
        Normalize(qso);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            var stored = await ReadQsoByIdAsync(connection, null, qso.Id, cancellationToken).ConfigureAwait(false);

            // Rewrite the key only when the contact's identity changed. Contacts deliberately added as
            // duplicates have a unique suffix on their key, which an unrelated edit must not remove.
            var identityChanged = stored is not null &&
                                  !string.Equals(stored.BuildDedupeKey(), qso.BuildDedupeKey(), StringComparison.Ordinal);

            try
            {
                await UpdateOnConnectionAsync(
                    connection,
                    qso,
                    cancellationToken,
                    includeDedupeKey: identityChanged).ConfigureAwait(false);
            }
            catch (SqliteException ex) when (identityChanged && ex.SqliteExtendedErrorCode == SqliteConstraintUnique)
            {
                throw new InvalidOperationException(
                    $"{qso.Callsign} at {qso.QsoDateUtc:yyyy-MM-dd HH:mm:ss} UTC is already in the logbook.", ex);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM qsos WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<Qso?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM qsos WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadQso(reader) : null;
    }

    public async Task<IReadOnlyList<Qso>> QueryAsync(LogbookQuery query, CancellationToken cancellationToken = default)
    {
        var (sql, parameters) = BuildQuery(query);

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);

        var results = new List<Qso>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) results.Add(ReadQso(reader));
        return results;
    }

    public Task<IReadOnlyList<Qso>> GetForExportAsync(LogbookQuery query, CancellationToken cancellationToken = default)
    {
        var exportQuery = new LogbookQuery
        {
            SearchText = query.SearchText,
            Band = query.Band,
            Mode = query.Mode,
            StationCallsign = query.StationCallsign,
            StationProfileId = query.StationProfileId,
            ConfirmedOnly = query.ConfirmedOnly,
            FromUtc = query.FromUtc,
            ToUtc = query.ToUtc,
            Ascending = true,
            Limit = 1_000_000,
        };

        return QueryAsync(exportQuery, cancellationToken);
    }

    public Task<LogbookStats> GetStatsAsync(CancellationToken cancellationToken = default) =>
        GetStatsAsync(null, cancellationToken);

    public async Task<LogbookStats> GetStatsAsync(string? stationCallsign, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        var where = BuildStationFilterClause(stationCallsign, command, "WHERE");
        command.CommandText = $"""
            SELECT COUNT(*),
                   COALESCE(SUM(CASE WHEN lotw_qsl_received = 'Y' THEN 1 ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN lotw_qsl_sent IS NULL OR lotw_qsl_sent <> 'Y' THEN 1 ELSE 0 END), 0),
                   COUNT(DISTINCT CASE WHEN band <> '' THEN band END),
                   COUNT(DISTINCT CASE WHEN country IS NOT NULL AND country <> '' THEN country END),
                   MAX(qso_date_utc)
            FROM qsos
            {where};
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return LogbookStats.Empty;

        return new LogbookStats(
            reader.GetInt32(0),
            reader.GetInt32(1),
            reader.GetInt32(2),
            reader.GetInt32(3),
            reader.GetInt32(4),
            reader.IsDBNull(5) ? null : DateTimeUtil.FromSql(reader.GetString(5)));
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM qsos;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    public Task<int> CountPendingLotwAsync(CancellationToken cancellationToken = default) =>
        CountPendingLotwAsync(null, cancellationToken);

    public async Task<int> CountPendingLotwAsync(string? stationCallsign, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        var stationClause = BuildStationFilterClause(stationCallsign, command, "AND");
        command.CommandText = $"""
            SELECT COUNT(*) FROM qsos
            WHERE (lotw_qsl_sent IS NULL OR lotw_qsl_sent <> 'Y')
            {stationClause};
            """;
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    public Task<IReadOnlyList<Qso>> GetPendingLotwAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int limit = 100_000,
        CancellationToken cancellationToken = default) =>
        GetLotwUploadCandidatesAsync(
            fromUtc,
            toUtc,
            stationCallsign: null,
            stationProfileId: null,
            includeAlreadySent: false,
            limit: limit,
            cancellationToken: cancellationToken);

    public async Task<IReadOnlyList<Qso>> GetLotwUploadCandidatesAsync(
        DateTime fromUtc,
        DateTime toUtc,
        string? stationCallsign = null,
        long? stationProfileId = null,
        bool includeAlreadySent = false,
        int limit = 100_000,
        CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();

        var sql = new StringBuilder("""
            SELECT * FROM qsos
            WHERE qso_date_utc >= $from AND qso_date_utc <= $to
            """);

        if (!includeAlreadySent)
        {
            sql.Append(" AND (lotw_qsl_sent IS NULL OR lotw_qsl_sent <> 'Y')");
        }

        if (stationProfileId.HasValue)
        {
            if (!string.IsNullOrWhiteSpace(stationCallsign))
            {
                sql.Append(" AND (station_profile_id = $profile_id OR (station_profile_id IS NULL AND UPPER(TRIM(COALESCE(my_callsign, ''))) = $station_call))");
                command.Parameters.AddWithValue("$profile_id", stationProfileId.Value);
                command.Parameters.AddWithValue("$station_call", stationCallsign.Trim().ToUpperInvariant());
            }
            else
            {
                sql.Append(" AND station_profile_id = $profile_id");
                command.Parameters.AddWithValue("$profile_id", stationProfileId.Value);
            }
        }
        else
        {
            sql.Append(' ').Append(BuildStationFilterClause(stationCallsign, command, "AND"));
        }

        sql.Append(" ORDER BY qso_date_utc ASC LIMIT $limit;");

        command.CommandText = sql.ToString();
        command.Parameters.AddWithValue("$from", DateTimeUtil.ToSql(AsUtc(fromUtc)));
        command.Parameters.AddWithValue("$to", DateTimeUtil.ToSql(AsUtc(toUtc)));
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1_000_000));

        var results = new List<Qso>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) results.Add(ReadQso(reader));
        return results;
    }

    public async Task<int> MarkLotwPendingAsync(
        IReadOnlyCollection<long> ids,
        CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0) return 0;

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var modified = DateTimeUtil.ToSql(DateTime.UtcNow);
            var total = 0;

            foreach (var chunk in ids.Chunk(500))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = (SqliteTransaction)transaction;

                var parameterNames = new List<string>(chunk.Length);
                var index = 0;
                foreach (var id in chunk)
                {
                    var name = $"$id{index++}";
                    parameterNames.Add(name);
                    command.Parameters.AddWithValue(name, id);
                }

                command.CommandText = $"""
                    UPDATE qsos
                    SET lotw_qsl_sent = 'N',
                        lotw_qsl_sent_date = NULL,
                        modified_utc = $modified
                    WHERE id IN ({string.Join(", ", parameterNames)});
                    """;
                command.Parameters.AddWithValue("$modified", modified);

                total += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return total;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<string>> GetDistinctStationCallsignsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT UPPER(TRIM(my_callsign)) AS call_key
            FROM qsos
            WHERE my_callsign IS NOT NULL AND TRIM(my_callsign) <> ''
            ORDER BY call_key ASC;
            """;

        var list = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }

    public async Task<int> AssignStationProfileAsync(
        IReadOnlyCollection<long> ids,
        StationProfile profile,
        bool resetLotwSent = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (ids.Count == 0) return 0;

        var callsign = Adif.AdifMapper.NormalizeCallsign(profile.Callsign)
                       ?? throw new ArgumentException("A valid callsign is required.", nameof(profile));
        var operatorCall = Adif.AdifMapper.NormalizeCallsign(profile.EffectiveOperator) ?? callsign;
        var grid = string.IsNullOrWhiteSpace(profile.GridSquare) ? null : profile.GridSquare.Trim().ToUpperInvariant();
        long? profileId = profile.Id > 0 ? profile.Id : null;

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var modified = DateTimeUtil.ToSql(DateTime.UtcNow);
            var total = 0;

            foreach (var chunk in ids.Chunk(500))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = (SqliteTransaction)transaction;

                var parameterNames = new List<string>(chunk.Length);
                var index = 0;
                foreach (var id in chunk)
                {
                    var name = $"$id{index++}";
                    parameterNames.Add(name);
                    command.Parameters.AddWithValue(name, id);
                }

                var lotwClause = resetLotwSent
                    ? ", lotw_qsl_sent = 'N', lotw_qsl_sent_date = NULL"
                    : string.Empty;

                command.CommandText = $"""
                    UPDATE qsos
                    SET my_callsign = $my_callsign,
                        operator = $operator,
                        my_grid_square = COALESCE($my_grid_square, my_grid_square),
                        station_profile_id = $profile_id
                        {lotwClause},
                        modified_utc = $modified
                    WHERE id IN ({string.Join(", ", parameterNames)});
                    """;
                command.Parameters.AddWithValue("$my_callsign", callsign);
                command.Parameters.AddWithValue("$operator", operatorCall);
                command.Parameters.AddWithValue("$my_grid_square", (object?)grid ?? DBNull.Value);
                command.Parameters.AddWithValue("$profile_id", (object?)profileId ?? DBNull.Value);
                command.Parameters.AddWithValue("$modified", modified);

                total += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return total;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<int> MarkLotwUploadedAsync(
        IReadOnlyCollection<long> ids,
        DateTime sentOnUtc,
        CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0) return 0;

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var sentDate = DateTimeUtil.ToSql(AsUtc(sentOnUtc).Date);
            var modified = DateTimeUtil.ToSql(DateTime.UtcNow);
            var total = 0;

            // Keep each statement well below SQLite's bound-variable limit.
            foreach (var chunk in ids.Chunk(500))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = (SqliteTransaction)transaction;

                var parameterNames = new List<string>(chunk.Length);
                var index = 0;
                foreach (var id in chunk)
                {
                    var name = $"$id{index++}";
                    parameterNames.Add(name);
                    command.Parameters.AddWithValue(name, id);
                }

                command.CommandText = $"""
                    UPDATE qsos
                    SET lotw_qsl_sent = 'Y',
                        lotw_qsl_sent_date = $sent,
                        modified_utc = $modified
                    WHERE id IN ({string.Join(", ", parameterNames)});
                    """;
                command.Parameters.AddWithValue("$sent", sentDate);
                command.Parameters.AddWithValue("$modified", modified);

                total += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return total;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<Qso?> FindLotwMatchAsync(
        Qso confirmation,
        TimeSpan tolerance,
        CancellationToken cancellationToken = default)
    {
        if (tolerance < TimeSpan.Zero) tolerance = tolerance.Negate();
        if (tolerance == TimeSpan.Zero) tolerance = TimeSpan.FromMinutes(10);

        var from = AsUtc(confirmation.QsoDateUtc).Subtract(tolerance);
        var to = AsUtc(confirmation.QsoDateUtc).Add(tolerance);
        var band = BandPlanner.Normalize(confirmation.Band) ?? string.Empty;

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT * FROM qsos
            WHERE callsign = $call
              AND qso_date_utc >= $from AND qso_date_utc <= $to
              AND ($band = '' OR band = $band)
            ORDER BY qso_date_utc ASC;
            """;
        command.Parameters.AddWithValue("$call", confirmation.Callsign);
        command.Parameters.AddWithValue("$from", DateTimeUtil.ToSql(from));
        command.Parameters.AddWithValue("$to", DateTimeUtil.ToSql(to));
        command.Parameters.AddWithValue("$band", band);

        var candidates = new List<Qso>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) candidates.Add(ReadQso(reader));
        }

        var expectedOwnCall = Adif.AdifMapper.NormalizeCallsign(confirmation.MyCallsign);

        return candidates
            .Where(candidate => ModeUtil.ModesMatch(
                candidate.Mode, candidate.Submode, confirmation.Mode, confirmation.Submode))
            // Do not cross-match a LoTW record for callsign A onto a local QSO explicitly logged under callsign B.
            .Where(candidate =>
                expectedOwnCall is null ||
                string.IsNullOrWhiteSpace(candidate.MyCallsign) ||
                string.Equals(candidate.MyCallsign.Trim(), expectedOwnCall, StringComparison.OrdinalIgnoreCase))
            // Prefer exact station callsign matches over legacy rows with blank MyCallsign.
            .OrderBy(candidate =>
                expectedOwnCall is not null &&
                string.Equals(candidate.MyCallsign?.Trim(), expectedOwnCall, StringComparison.OrdinalIgnoreCase)
                    ? 0
                    : 1)
            .ThenBy(candidate => candidate.IsLotwConfirmed ? 1 : 0)
            .ThenBy(candidate => Math.Abs((candidate.QsoDateUtc - confirmation.QsoDateUtc).Ticks))
            .FirstOrDefault();
    }

    public async Task<Qso?> FindRecentWsjtxDuplicateAsync(
        Qso candidate,
        TimeSpan timeTolerance,
        TimeSpan recency,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (timeTolerance <= TimeSpan.Zero) timeTolerance = TimeSpan.FromMinutes(5);
        if (recency <= TimeSpan.Zero) recency = TimeSpan.FromMinutes(2);

        var qsoTime = AsUtc(candidate.QsoDateUtc);
        var from = DateTimeUtil.ToSql(qsoTime.Subtract(timeTolerance));
        var to = DateTimeUtil.ToSql(qsoTime.Add(timeTolerance));
        var recent = DateTimeUtil.ToSql(DateTime.UtcNow.Subtract(recency));
        var band = BandPlanner.Normalize(candidate.Band) ?? string.Empty;

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT * FROM qsos
            WHERE callsign = $call
              AND band = $band
              AND source = $source
              AND qso_date_utc >= $from AND qso_date_utc <= $to
              AND created_utc >= $recent
            ORDER BY created_utc DESC, qso_date_utc ASC;
            """;
        command.Parameters.AddWithValue("$call", candidate.Callsign.Trim().ToUpperInvariant());
        command.Parameters.AddWithValue("$band", band);
        command.Parameters.AddWithValue("$source", QsoSource.Wsjtx);
        command.Parameters.AddWithValue("$from", from);
        command.Parameters.AddWithValue("$to", to);
        command.Parameters.AddWithValue("$recent", recent);

        var candidates = new List<Qso>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) candidates.Add(ReadQso(reader));
        }

        return candidates
            .Where(item => item.Id != candidate.Id)
            // QSO_LOGGED carries an instance id; LOGGED_ADIF does not. Requiring exactly one
            // side to have an id avoids merging two genuine repeat contacts.
            .Where(item => string.IsNullOrWhiteSpace(item.ExternalId) != string.IsNullOrWhiteSpace(candidate.ExternalId))
            .Where(item => ModeUtil.ModesMatch(
                item.Mode, item.Submode, candidate.Mode, candidate.Submode))
            .OrderBy(item => Math.Abs((item.QsoDateUtc - qsoTime).Ticks))
            .FirstOrDefault();
    }

    public async Task<Qso?> MergeWsjtxDuplicateAsync(
        long existingId,
        Qso incoming,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        Normalize(incoming);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            var existing = await ReadQsoByIdAsync(connection, null, existingId, cancellationToken).ConfigureAwait(false);

            if (existing is null ||
                !string.Equals(existing.Source, QsoSource.Wsjtx, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            MergeWsjtxFields(existing, incoming);
            await UpdateOnConnectionAsync(
                connection,
                existing,
                cancellationToken,
                includeDedupeKey: true).ConfigureAwait(false);

            return existing;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<int> CountWsjtxDuplicatePairsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT COUNT(*)
            FROM qsos a
            JOIN qsos b ON a.id < b.id
            WHERE {WsjtxDuplicatePairPredicate};
            """;

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    public async Task<DuplicateCleanupResult> RemoveWsjtxDuplicatePairsAsync(
        CancellationToken cancellationToken = default)
    {
        const int maxPairs = 10_000;
        var warnings = new List<string>();
        var pairs = 0;
        var deleted = 0;

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var sqliteTransaction = (SqliteTransaction)transaction;

            for (var index = 0; index < maxPairs; index++)
            {
                var pair = await FindFirstWsjtxDuplicatePairAsync(
                    connection,
                    sqliteTransaction,
                    cancellationToken).ConfigureAwait(false);

                if (pair is null) break;

                var first = await ReadQsoByIdAsync(connection, sqliteTransaction, pair.FirstId, cancellationToken)
                    .ConfigureAwait(false);
                var second = await ReadQsoByIdAsync(connection, sqliteTransaction, pair.SecondId, cancellationToken)
                    .ConfigureAwait(false);

                if (first is null || second is null) break;

                var (keep, drop) = ChooseDuplicateToKeep(first, second);
                MergeWsjtxFields(keep, drop);

                try
                {
                    await UpdateOnConnectionAsync(
                        connection,
                        keep,
                        cancellationToken,
                        includeDedupeKey: true,
                        transaction: sqliteTransaction).ConfigureAwait(false);
                }
                catch (SqliteException ex)
                {
                    warnings.Add($"Could not rewrite contact #{keep.Id}: {ex.Message}");
                }

                await DeleteQsoByIdAsync(connection, sqliteTransaction, drop.Id, cancellationToken).ConfigureAwait(false);
                pairs++;
                deleted++;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }

        return new DuplicateCleanupResult(pairs, deleted, warnings);
    }

    public async Task<bool> ApplyLotwConfirmationAsync(
        long id,
        Qso confirmation,
        DateTime confirmationDateUtc,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();

            Qso? existing;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT * FROM qsos WHERE id = $id;";
                command.Parameters.AddWithValue("$id", id);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                existing = await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadQso(reader) : null;
            }

            if (existing is null) return false;

            FillIfMissing(existing, confirmation);

            existing.LotwQslReceived = "Y";
            existing.LotwQslReceivedDate = AsUtc(confirmationDateUtc).Date;
            existing.LotwQslSent = "Y";
            existing.LotwQslSentDate ??= AsUtc(confirmationDateUtc).Date;
            existing.ModifiedUtc = DateTime.UtcNow;

            foreach (var (tag, value) in confirmation.ExtraFields)
            {
                existing.ExtraFields.TryAdd(tag, value);
            }

            return await UpdateOnConnectionAsync(connection, existing, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> ApplyLotwAcceptedAsync(
        long id,
        Qso lotwRecord,
        DateTime? uploadedDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();

            Qso? existing;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT * FROM qsos WHERE id = $id;";
                command.Parameters.AddWithValue("$id", id);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                existing = await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadQso(reader) : null;
            }

            if (existing is null) return false;

            FillIfMissing(existing, lotwRecord);

            existing.LotwQslSent = "Y";
            existing.LotwQslSentDate ??= uploadedDateUtc.HasValue ? AsUtc(uploadedDateUtc.Value).Date : DateTime.UtcNow.Date;
            existing.ModifiedUtc = DateTime.UtcNow;

            foreach (var (tag, value) in lotwRecord.ExtraFields)
            {
                existing.ExtraFields.TryAdd(tag, value);
            }

            return await UpdateOnConnectionAsync(connection, existing, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static void FillIfMissing(Qso target, Qso source)
    {
        target.MyCallsign ??= source.MyCallsign;
        target.MyGridSquare ??= source.MyGridSquare;
        target.Operator ??= source.Operator;
        target.StationProfileId ??= source.StationProfileId;
        target.Name ??= source.Name;
        target.Qth ??= source.Qth;
        target.GridSquare ??= source.GridSquare;
        target.Country ??= source.Country;
        target.State ??= source.State;
        target.County ??= source.County;
        target.Email ??= source.Email;
        target.Dxcc ??= source.Dxcc;
        target.CqZone ??= source.CqZone;
        target.ItuZone ??= source.ItuZone;
        target.PotaRef ??= source.PotaRef;
        target.SotaRef ??= source.SotaRef;
    }

    /// <summary>
    /// Combines QSO_LOGGED and LOGGED_ADIF variants of the same contact. The earlier timestamp
    /// is treated as the QSO start, and the later one becomes the end time.
    /// </summary>
    private static void MergeWsjtxFields(Qso target, Qso source)
    {
        var targetTime = AsUtc(target.QsoDateUtc);
        var sourceTime = AsUtc(source.QsoDateUtc);

        if (sourceTime < targetTime)
        {
            target.QsoDateOffUtc ??= targetTime;
            target.QsoDateUtc = sourceTime;
        }
        else if (sourceTime > targetTime)
        {
            target.QsoDateOffUtc ??= sourceTime;
        }

        target.QsoDateOffUtc ??= source.QsoDateOffUtc;
        if (target.QsoDateOffUtc.HasValue && target.QsoDateOffUtc.Value <= target.QsoDateUtc)
        {
            target.QsoDateOffUtc = null;
        }

        if (string.IsNullOrWhiteSpace(target.Band)) target.Band = source.Band;
        target.FrequencyMhz ??= source.FrequencyMhz;
        if (string.IsNullOrWhiteSpace(target.Mode)) target.Mode = source.Mode;
        target.Submode ??= source.Submode;
        target.RstSent ??= source.RstSent;
        target.RstReceived ??= source.RstReceived;
        target.Name ??= source.Name;
        target.Qth ??= source.Qth;
        target.GridSquare ??= source.GridSquare;
        target.Country ??= source.Country;
        target.State ??= source.State;
        target.County ??= source.County;
        target.Email ??= source.Email;
        target.TxPower ??= source.TxPower;
        target.ContestId ??= source.ContestId;
        target.Stx ??= source.Stx;
        target.Srx ??= source.Srx;
        target.StxString ??= source.StxString;
        target.SrxString ??= source.SrxString;
        target.MyCallsign ??= source.MyCallsign;
        target.MyGridSquare ??= source.MyGridSquare;
        target.Operator ??= source.Operator;
        target.StationProfileId ??= source.StationProfileId;
        target.Dxcc ??= source.Dxcc;
        target.CqZone ??= source.CqZone;
        target.ItuZone ??= source.ItuZone;
        target.PropMode ??= source.PropMode;
        target.SatName ??= source.SatName;
        target.PotaRef ??= source.PotaRef;
        target.SotaRef ??= source.SotaRef;
        target.QslSent ??= source.QslSent;
        target.QslReceived ??= source.QslReceived;
        target.LotwQslSent ??= source.LotwQslSent;
        target.LotwQslSentDate ??= source.LotwQslSentDate;
        target.LotwQslReceived ??= source.LotwQslReceived;
        target.LotwQslReceivedDate ??= source.LotwQslReceivedDate;
        target.Comment = CombineText(target.Comment, source.Comment, " ");
        target.Notes = CombineText(target.Notes, source.Notes, Environment.NewLine);
        target.ExternalId ??= source.ExternalId;

        if (source.CreatedUtc < target.CreatedUtc) target.CreatedUtc = source.CreatedUtc;
        target.ModifiedUtc = DateTime.UtcNow;

        foreach (var (tag, value) in source.ExtraFields) target.ExtraFields.TryAdd(tag, value);
    }

    private static string? CombineText(string? first, string? second, string separator)
    {
        if (string.IsNullOrWhiteSpace(first)) return string.IsNullOrWhiteSpace(second) ? null : second;
        if (string.IsNullOrWhiteSpace(second)) return first;
        if (string.Equals(first.Trim(), second.Trim(), StringComparison.OrdinalIgnoreCase)) return first;
        return first + separator + second;
    }

    private static (Qso Keep, Qso Drop) ChooseDuplicateToKeep(Qso first, Qso second)
    {
        if (first.QsoDateUtc < second.QsoDateUtc) return (first, second);
        if (second.QsoDateUtc < first.QsoDateUtc) return (second, first);
        return string.IsNullOrWhiteSpace(first.ExternalId) ? (first, second) : (second, first);
    }

    private static async Task<Qso?> ReadQsoByIdAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        long id,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM qsos WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadQso(reader) : null;
    }

    private static async Task DeleteQsoByIdAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long id,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM qsos WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<WsjtxDuplicatePair?> FindFirstWsjtxDuplicatePairAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT a.id, b.id
            FROM qsos a
            JOIN qsos b ON a.id < b.id
            WHERE {WsjtxDuplicatePairPredicate}
            ORDER BY a.qso_date_utc ASC
            LIMIT 1;
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new WsjtxDuplicatePair(reader.GetInt64(0), reader.GetInt64(1))
            : null;
    }

    private async Task<bool> UpdateOnConnectionAsync(
        SqliteConnection connection,
        Qso qso,
        CancellationToken cancellationToken,
        bool includeDedupeKey = false,
        SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = includeDedupeKey ? UpdateSqlWithDedupeKey : UpdateSql;
        BindQso(command, qso, skipDuplicates: true, includeDedupeKey: includeDedupeKey);
        command.Parameters.AddWithValue("$id", qso.Id);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    private SqliteCommand CreateInsertCommand(SqliteConnection connection, bool skipDuplicates)
    {
        var command = connection.CreateCommand();
        command.CommandText = skipDuplicates
            ? InsertSql.Replace("INSERT INTO", "INSERT OR IGNORE INTO", StringComparison.Ordinal) + " RETURNING id;"
            : InsertSql + " RETURNING id;";
        return command;
    }

    private static void BindQso(SqliteCommand command, Qso qso, bool skipDuplicates, bool includeDedupeKey = true)
    {
        Set(command, "$callsign", qso.Callsign);
        Set(command, "$qso_date_utc", DateTimeUtil.ToSql(AsUtc(qso.QsoDateUtc)));
        Set(command, "$qso_date_off_utc", qso.QsoDateOffUtc.HasValue ? DateTimeUtil.ToSql(AsUtc(qso.QsoDateOffUtc.Value)) : null);
        Set(command, "$band", qso.Band);
        Set(command, "$freq_mhz", qso.FrequencyMhz);
        Set(command, "$mode", qso.Mode);
        Set(command, "$submode", qso.Submode);
        Set(command, "$rst_sent", qso.RstSent);
        Set(command, "$rst_received", qso.RstReceived);
        Set(command, "$name", qso.Name);
        Set(command, "$qth", qso.Qth);
        Set(command, "$grid_square", qso.GridSquare);
        Set(command, "$country", qso.Country);
        Set(command, "$state", qso.State);
        Set(command, "$county", qso.County);
        Set(command, "$email", qso.Email);
        Set(command, "$comment", qso.Comment);
        Set(command, "$notes", qso.Notes);
        Set(command, "$tx_power", qso.TxPower);
        Set(command, "$contest_id", qso.ContestId);
        Set(command, "$stx", qso.Stx);
        Set(command, "$srx", qso.Srx);
        Set(command, "$stx_string", qso.StxString);
        Set(command, "$srx_string", qso.SrxString);
        Set(command, "$my_callsign", qso.MyCallsign);
        Set(command, "$my_grid_square", qso.MyGridSquare);
        Set(command, "$operator", qso.Operator);
        Set(command, "$station_profile_id", qso.StationProfileId);
        Set(command, "$dxcc", qso.Dxcc);
        Set(command, "$cq_zone", qso.CqZone);
        Set(command, "$itu_zone", qso.ItuZone);
        Set(command, "$prop_mode", qso.PropMode);
        Set(command, "$sat_name", qso.SatName);
        Set(command, "$pota_ref", qso.PotaRef);
        Set(command, "$sota_ref", qso.SotaRef);
        Set(command, "$qsl_sent", qso.QslSent);
        Set(command, "$qsl_received", qso.QslReceived);
        Set(command, "$lotw_qsl_sent", qso.LotwQslSent);
        Set(command, "$lotw_qsl_sent_date", qso.LotwQslSentDate.HasValue ? DateTimeUtil.ToSql(AsUtc(qso.LotwQslSentDate.Value).Date) : null);
        Set(command, "$lotw_qsl_received", qso.LotwQslReceived);
        Set(command, "$lotw_qsl_received_date", qso.LotwQslReceivedDate.HasValue ? DateTimeUtil.ToSql(AsUtc(qso.LotwQslReceivedDate.Value).Date) : null);
        Set(command, "$source", qso.Source);
        Set(command, "$external_id", qso.ExternalId);
        Set(command, "$extra_fields", qso.ExtraFields.Count > 0 ? JsonSerializer.Serialize(qso.ExtraFields, JsonOptions) : "{}");
        Set(command, "$created_utc", DateTimeUtil.ToSql(AsUtc(qso.CreatedUtc)));
        Set(command, "$modified_utc", DateTimeUtil.ToSql(AsUtc(qso.ModifiedUtc)));

        if (includeDedupeKey)
        {
            var key = qso.BuildDedupeKey();
            if (!skipDuplicates) key += "|" + Guid.NewGuid().ToString("N");
            Set(command, "$dedupe_key", key);
        }
    }

    private static void Set(SqliteCommand command, string name, object? value)
    {
        var sqlValue = value ?? DBNull.Value;
        if (command.Parameters.Contains(name))
        {
            command.Parameters[name].Value = sqlValue;
        }
        else
        {
            command.Parameters.AddWithValue(name, sqlValue);
        }
    }

    private static void Normalize(Qso qso)
    {
        var callsign = Adif.AdifMapper.NormalizeCallsign(qso.Callsign)
                       ?? throw new ArgumentException("A valid callsign is required.", nameof(qso));

        qso.Callsign = callsign;
        qso.QsoDateUtc = AsUtc(qso.QsoDateUtc).FloorToSecond();
        qso.QsoDateOffUtc = qso.QsoDateOffUtc.HasValue ? AsUtc(qso.QsoDateOffUtc.Value) : null;
        qso.Band = BandPlanner.Normalize(qso.Band) ?? string.Empty;
        qso.Mode = ModeUtil.Normalize(qso.Mode);
        qso.Submode = string.IsNullOrWhiteSpace(qso.Submode) ? null : ModeUtil.NormalizeSubmode(qso.Submode);
        qso.GridSquare = string.IsNullOrWhiteSpace(qso.GridSquare) ? null : qso.GridSquare.Trim().ToUpperInvariant();
        qso.MyCallsign = string.IsNullOrWhiteSpace(qso.MyCallsign) ? null : qso.MyCallsign.Trim().ToUpperInvariant();
        qso.MyGridSquare = string.IsNullOrWhiteSpace(qso.MyGridSquare) ? null : qso.MyGridSquare.Trim().ToUpperInvariant();
        qso.Operator = string.IsNullOrWhiteSpace(qso.Operator) ? null : qso.Operator.Trim().ToUpperInvariant();
        qso.LotwQslSent = NormalizeFlag(qso.LotwQslSent);
        qso.LotwQslReceived = NormalizeFlag(qso.LotwQslReceived);

        if (qso.CreatedUtc == default) qso.CreatedUtc = DateTime.UtcNow;
        qso.CreatedUtc = AsUtc(qso.CreatedUtc);
        qso.ModifiedUtc = DateTime.UtcNow;
        qso.Source = string.IsNullOrWhiteSpace(qso.Source) ? QsoSource.Manual : qso.Source.Trim();
    }

    private static string? NormalizeFlag(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var flag = char.ToUpperInvariant(value.Trim()[0]);
        return flag is 'Y' or 'N' or 'R' or 'Q' or 'I' ? flag.ToString() : null;
    }

    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private static (string Sql, List<(string Name, object Value)> Parameters) BuildQuery(LogbookQuery query)
    {
        var sql = new StringBuilder("SELECT * FROM qsos WHERE 1 = 1");
        var parameters = new List<(string, object)>();

        if (!string.IsNullOrWhiteSpace(query.SearchText))
        {
            sql.Append("""
                 AND (callsign LIKE $search ESCAPE '\'
                   OR COALESCE(my_callsign, '') LIKE $search ESCAPE '\'
                   OR COALESCE(operator, '') LIKE $search ESCAPE '\'
                   OR COALESCE(name, '') LIKE $search ESCAPE '\'
                   OR COALESCE(qth, '') LIKE $search ESCAPE '\'
                   OR COALESCE(grid_square, '') LIKE $search ESCAPE '\'
                   OR COALESCE(country, '') LIKE $search ESCAPE '\'
                   OR COALESCE(state, '') LIKE $search ESCAPE '\'
                   OR COALESCE(comment, '') LIKE $search ESCAPE '\'
                   OR COALESCE(notes, '') LIKE $search ESCAPE '\'
                   OR COALESCE(pota_ref, '') LIKE $search ESCAPE '\'
                   OR COALESCE(sota_ref, '') LIKE $search ESCAPE '\'
                   OR COALESCE(source, '') LIKE $search ESCAPE '\')
                """);
            parameters.Add(("$search", $"%{EscapeLike(query.SearchText.Trim())}%"));
        }

        if (!string.IsNullOrWhiteSpace(query.StationCallsign))
        {
            if (string.Equals(query.StationCallsign, LogbookQuery.UnassignedStation, StringComparison.Ordinal))
            {
                sql.Append(" AND (my_callsign IS NULL OR TRIM(my_callsign) = '')");
            }
            else
            {
                sql.Append(" AND UPPER(TRIM(COALESCE(my_callsign, ''))) = $station_call");
                parameters.Add(("$station_call", query.StationCallsign.Trim().ToUpperInvariant()));
            }
        }

        if (query.StationProfileId.HasValue)
        {
            sql.Append(" AND station_profile_id = $station_profile_id");
            parameters.Add(("$station_profile_id", query.StationProfileId.Value));
        }

        var band = BandPlanner.Normalize(query.Band);
        if (!string.IsNullOrWhiteSpace(band))
        {
            sql.Append(" AND band = $band");
            parameters.Add(("$band", band));
        }

        if (!string.IsNullOrWhiteSpace(query.Mode))
        {
            sql.Append(" AND mode = $mode");
            parameters.Add(("$mode", ModeUtil.Normalize(query.Mode)));
        }

        if (query.ConfirmedOnly) sql.Append(" AND lotw_qsl_received = 'Y'");

        if (query.FromUtc.HasValue)
        {
            sql.Append(" AND qso_date_utc >= $from");
            parameters.Add(("$from", DateTimeUtil.ToSql(AsUtc(query.FromUtc.Value))));
        }

        if (query.ToUtc.HasValue)
        {
            sql.Append(" AND qso_date_utc <= $to");
            parameters.Add(("$to", DateTimeUtil.ToSql(AsUtc(query.ToUtc.Value))));
        }

        sql.Append(query.Ascending
            ? " ORDER BY qso_date_utc ASC, id ASC"
            : " ORDER BY qso_date_utc DESC, id DESC");
        if (query.Limit is int limit)
        {
            sql.Append(" LIMIT $limit");
            parameters.Add(("$limit", Math.Clamp(limit, 1, 1_000_000)));
        }

        return (sql.ToString(), parameters);
    }

    private static string BuildStationFilterClause(string? stationCallsign, SqliteCommand command, string prefix)
    {
        if (string.IsNullOrWhiteSpace(stationCallsign)) return string.Empty;

        if (string.Equals(stationCallsign, LogbookQuery.UnassignedStation, StringComparison.Ordinal))
        {
            return $"{prefix} (my_callsign IS NULL OR TRIM(my_callsign) = '')";
        }

        command.Parameters.AddWithValue("$station_call", stationCallsign.Trim().ToUpperInvariant());
        return $"{prefix} UPPER(TRIM(COALESCE(my_callsign, ''))) = $station_call";
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static Qso ReadQso(SqliteDataReader reader)
    {
        string? Text(string name)
        {
            var ordinal = reader.GetOrdinal(name);
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }

        long? LongInt(string name)
        {
            var ordinal = reader.GetOrdinal(name);
            return reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);
        }

        int? Integer(string name)
        {
            var ordinal = reader.GetOrdinal(name);
            return reader.IsDBNull(ordinal) ? null : Convert.ToInt32(reader.GetInt64(ordinal), CultureInfo.InvariantCulture);
        }

        double? Number(string name)
        {
            var ordinal = reader.GetOrdinal(name);
            return reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);
        }

        DateTime? Timestamp(string name) => DateTimeUtil.FromSqlNullable(Text(name));

        var qso = new Qso
        {
            Id = reader.GetInt64(reader.GetOrdinal("id")),
            Callsign = reader.GetString(reader.GetOrdinal("callsign")),
            QsoDateUtc = DateTimeUtil.FromSql(Text("qso_date_utc")!),
            QsoDateOffUtc = Timestamp("qso_date_off_utc"),
            Band = Text("band") ?? string.Empty,
            FrequencyMhz = Number("freq_mhz"),
            Mode = Text("mode") ?? string.Empty,
            Submode = Text("submode"),
            RstSent = Text("rst_sent"),
            RstReceived = Text("rst_received"),
            Name = Text("name"),
            Qth = Text("qth"),
            GridSquare = Text("grid_square"),
            Country = Text("country"),
            State = Text("state"),
            County = Text("county"),
            Email = Text("email"),
            Comment = Text("comment"),
            Notes = Text("notes"),
            TxPower = Integer("tx_power"),
            ContestId = Text("contest_id"),
            Stx = Text("stx"),
            Srx = Text("srx"),
            StxString = Text("stx_string"),
            SrxString = Text("srx_string"),
            MyCallsign = Text("my_callsign"),
            MyGridSquare = Text("my_grid_square"),
            Operator = Text("operator"),
            StationProfileId = LongInt("station_profile_id"),
            Dxcc = Integer("dxcc"),
            CqZone = Integer("cq_zone"),
            ItuZone = Integer("itu_zone"),
            PropMode = Text("prop_mode"),
            SatName = Text("sat_name"),
            PotaRef = Text("pota_ref"),
            SotaRef = Text("sota_ref"),
            QslSent = Text("qsl_sent"),
            QslReceived = Text("qsl_received"),
            LotwQslSent = Text("lotw_qsl_sent"),
            LotwQslSentDate = Timestamp("lotw_qsl_sent_date"),
            LotwQslReceived = Text("lotw_qsl_received"),
            LotwQslReceivedDate = Timestamp("lotw_qsl_received_date"),
            Source = Text("source") ?? QsoSource.Manual,
            ExternalId = Text("external_id"),
            CreatedUtc = Timestamp("created_utc") ?? DateTime.UtcNow,
            ModifiedUtc = Timestamp("modified_utc") ?? DateTime.UtcNow,
        };

        var extraJson = Text("extra_fields");
        if (!string.IsNullOrWhiteSpace(extraJson))
        {
            try
            {
                var extra = JsonSerializer.Deserialize<Dictionary<string, string>>(extraJson, JsonOptions);
                if (extra is not null)
                {
                    qso.ExtraFields = new Dictionary<string, string>(extra, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (JsonException)
            {
                // Preserve the QSO even if an old row has malformed supplementary JSON.
            }
        }

        return qso;
    }

    private sealed record WsjtxDuplicatePair(long FirstId, long SecondId);

    private const string WsjtxDuplicatePairPredicate = """
        a.source = 'WSJT-X'
        AND b.source = 'WSJT-X'
        AND upper(a.callsign) = upper(b.callsign)
        AND a.band = b.band
        AND upper(a.mode) = upper(b.mode)
        AND (
            (COALESCE(a.external_id, '') = '' AND COALESCE(b.external_id, '') <> '')
            OR (COALESCE(a.external_id, '') <> '' AND COALESCE(b.external_id, '') = '')
        )
        AND abs(julianday(a.qso_date_utc) - julianday(b.qso_date_utc)) * 86400 <= 300
        AND abs(julianday(a.created_utc) - julianday(b.created_utc)) * 86400 <= 600
        """;

    private static readonly string UpdateSqlWithDedupeKey = UpdateSql.Replace(
        "modified_utc = $modified_utc",
        "dedupe_key = $dedupe_key,\n            modified_utc = $modified_utc",
        StringComparison.Ordinal);

    private const string InsertSql = """
        INSERT INTO qsos (
            callsign, qso_date_utc, qso_date_off_utc, band, freq_mhz, mode, submode,
            rst_sent, rst_received, name, qth, grid_square, country, state, county, email,
            comment, notes, tx_power, contest_id, stx, srx, stx_string, srx_string,
            my_callsign, my_grid_square, operator, station_profile_id, dxcc, cq_zone, itu_zone, prop_mode, sat_name,
            pota_ref, sota_ref, qsl_sent, qsl_received,
            lotw_qsl_sent, lotw_qsl_sent_date, lotw_qsl_received, lotw_qsl_received_date,
            source, external_id, extra_fields, dedupe_key, created_utc, modified_utc
        ) VALUES (
            $callsign, $qso_date_utc, $qso_date_off_utc, $band, $freq_mhz, $mode, $submode,
            $rst_sent, $rst_received, $name, $qth, $grid_square, $country, $state, $county, $email,
            $comment, $notes, $tx_power, $contest_id, $stx, $srx, $stx_string, $srx_string,
            $my_callsign, $my_grid_square, $operator, $station_profile_id, $dxcc, $cq_zone, $itu_zone, $prop_mode, $sat_name,
            $pota_ref, $sota_ref, $qsl_sent, $qsl_received,
            $lotw_qsl_sent, $lotw_qsl_sent_date, $lotw_qsl_received, $lotw_qsl_received_date,
            $source, $external_id, $extra_fields, $dedupe_key, $created_utc, $modified_utc
        )
        """;

    private const string UpdateSql = """
        UPDATE qsos SET
            callsign = $callsign,
            qso_date_utc = $qso_date_utc,
            qso_date_off_utc = $qso_date_off_utc,
            band = $band,
            freq_mhz = $freq_mhz,
            mode = $mode,
            submode = $submode,
            rst_sent = $rst_sent,
            rst_received = $rst_received,
            name = $name,
            qth = $qth,
            grid_square = $grid_square,
            country = $country,
            state = $state,
            county = $county,
            email = $email,
            comment = $comment,
            notes = $notes,
            tx_power = $tx_power,
            contest_id = $contest_id,
            stx = $stx,
            srx = $srx,
            stx_string = $stx_string,
            srx_string = $srx_string,
            my_callsign = $my_callsign,
            my_grid_square = $my_grid_square,
            operator = $operator,
            station_profile_id = $station_profile_id,
            dxcc = $dxcc,
            cq_zone = $cq_zone,
            itu_zone = $itu_zone,
            prop_mode = $prop_mode,
            sat_name = $sat_name,
            pota_ref = $pota_ref,
            sota_ref = $sota_ref,
            qsl_sent = $qsl_sent,
            qsl_received = $qsl_received,
            lotw_qsl_sent = $lotw_qsl_sent,
            lotw_qsl_sent_date = $lotw_qsl_sent_date,
            lotw_qsl_received = $lotw_qsl_received,
            lotw_qsl_received_date = $lotw_qsl_received_date,
            source = $source,
            external_id = $external_id,
            extra_fields = $extra_fields,
            modified_utc = $modified_utc
        WHERE id = $id;
        """;
}
