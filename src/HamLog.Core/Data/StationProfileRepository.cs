using System.Globalization;
using HamLog.Core.Adif;
using HamLog.Core.Models;
using HamLog.Core.Util;
using Microsoft.Data.Sqlite;

namespace HamLog.Core.Data;

public sealed class StationProfileRepository : IStationProfileRepository
{
    private readonly LogbookDatabase _database;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public StationProfileRepository(LogbookDatabase database)
    {
        _database = database;
    }

    public async Task<IReadOnlyList<StationProfile>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT * FROM station_profiles
            ORDER BY is_default DESC, callsign ASC, name ASC, id ASC;
            """;

        var list = new List<StationProfile>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadProfile(reader));
        }

        return list;
    }

    public async Task<StationProfile?> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM station_profiles WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadProfile(reader) : null;
    }

    public async Task<StationProfile?> GetDefaultAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT * FROM station_profiles
            ORDER BY is_default DESC, id ASC
            LIMIT 1;
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadProfile(reader) : null;
    }

    public async Task<long> AddAsync(StationProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Normalize(profile);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var sqliteTx = (SqliteTransaction)transaction;

            var existingCount = await CountProfilesAsync(connection, sqliteTx, cancellationToken).ConfigureAwait(false);
            if (existingCount == 0) profile.IsDefault = true;

            if (profile.IsDefault)
            {
                await ClearDefaultAsync(connection, sqliteTx, cancellationToken).ConfigureAwait(false);
            }

            await using var command = connection.CreateCommand();
            command.Transaction = sqliteTx;
            command.CommandText = """
                INSERT INTO station_profiles (
                    name, callsign, operator_callsign, grid_square, tqsl_station_location,
                    active_from_utc, active_to_utc, is_default, notes, created_utc, modified_utc
                ) VALUES (
                    $name, $callsign, $operator_callsign, $grid_square, $tqsl_station_location,
                    $active_from_utc, $active_to_utc, $is_default, $notes, $created_utc, $modified_utc
                ) RETURNING id;
                """;
            BindProfile(command, profile);

            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            var id = Convert.ToInt64(result, CultureInfo.InvariantCulture);
            profile.Id = id;

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return id;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task UpdateAsync(StationProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Normalize(profile);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var sqliteTx = (SqliteTransaction)transaction;

            if (profile.IsDefault)
            {
                await ClearDefaultAsync(connection, sqliteTx, cancellationToken).ConfigureAwait(false);
            }

            await using var command = connection.CreateCommand();
            command.Transaction = sqliteTx;
            command.CommandText = """
                UPDATE station_profiles SET
                    name = $name,
                    callsign = $callsign,
                    operator_callsign = $operator_callsign,
                    grid_square = $grid_square,
                    tqsl_station_location = $tqsl_station_location,
                    active_from_utc = $active_from_utc,
                    active_to_utc = $active_to_utc,
                    is_default = $is_default,
                    notes = $notes,
                    modified_utc = $modified_utc
                WHERE id = $id;
                """;
            BindProfile(command, profile);
            command.Parameters.AddWithValue("$id", profile.Id);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            await EnsureOneDefaultExistsAsync(connection, sqliteTx, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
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
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var sqliteTx = (SqliteTransaction)transaction;

            await using (var unlink = connection.CreateCommand())
            {
                unlink.Transaction = sqliteTx;
                unlink.CommandText = "UPDATE qsos SET station_profile_id = NULL WHERE station_profile_id = $id;";
                unlink.Parameters.AddWithValue("$id", id);
                await unlink.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            int deleted;
            await using (var delete = connection.CreateCommand())
            {
                delete.Transaction = sqliteTx;
                delete.CommandText = "DELETE FROM station_profiles WHERE id = $id;";
                delete.Parameters.AddWithValue("$id", id);
                deleted = await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await EnsureOneDefaultExistsAsync(connection, sqliteTx, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return deleted > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SetDefaultAsync(long id, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = _database.OpenConnection();
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var sqliteTx = (SqliteTransaction)transaction;

            await ClearDefaultAsync(connection, sqliteTx, cancellationToken).ConfigureAwait(false);

            await using (var setCmd = connection.CreateCommand())
            {
                setCmd.Transaction = sqliteTx;
                setCmd.CommandText = """
                    UPDATE station_profiles
                    SET is_default = 1, modified_utc = $modified
                    WHERE id = $id;
                    """;
                setCmd.Parameters.AddWithValue("$id", id);
                setCmd.Parameters.AddWithValue("$modified", DateTimeUtil.ToSql(DateTime.UtcNow));
                await setCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await EnsureOneDefaultExistsAsync(connection, sqliteTx, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<Dictionary<string, int>> GetQsoCountsByCallsignAsync(CancellationToken cancellationToken = default)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT UPPER(TRIM(COALESCE(my_callsign, ''))) AS call_key, COUNT(*)
            FROM qsos
            GROUP BY UPPER(TRIM(COALESCE(my_callsign, '')));
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            counts[reader.GetString(0)] = reader.GetInt32(1);
        }

        return counts;
    }

    public async Task<Dictionary<long, int>> GetQsoCountsByProfileIdAsync(CancellationToken cancellationToken = default)
    {
        var counts = new Dictionary<long, int>();

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT station_profile_id, COUNT(*)
            FROM qsos
            WHERE station_profile_id IS NOT NULL
            GROUP BY station_profile_id;
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            counts[reader.GetInt64(0)] = reader.GetInt32(1);
        }

        return counts;
    }

    private static async Task<int> CountProfilesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT COUNT(*) FROM station_profiles;";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static async Task ClearDefaultAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "UPDATE station_profiles SET is_default = 0 WHERE is_default <> 0;";
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnsureOneDefaultExistsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using (var check = connection.CreateCommand())
        {
            check.Transaction = transaction;
            check.CommandText = "SELECT COUNT(*) FROM station_profiles WHERE is_default = 1;";
            var count = Convert.ToInt32(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            if (count > 0) return;
        }

        await using var promote = connection.CreateCommand();
        promote.Transaction = transaction;
        promote.CommandText = """
            UPDATE station_profiles
            SET is_default = 1
            WHERE id = (SELECT id FROM station_profiles ORDER BY id ASC LIMIT 1);
            """;
        await promote.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void Normalize(StationProfile profile)
    {
        var callsign = AdifMapper.NormalizeCallsign(profile.Callsign)
                       ?? throw new ArgumentException("A valid station callsign is required.", nameof(profile));

        profile.Callsign = callsign;
        profile.Name = string.IsNullOrWhiteSpace(profile.Name) ? callsign : profile.Name.Trim();
        profile.OperatorCallsign = AdifMapper.NormalizeCallsign(profile.OperatorCallsign);
        profile.GridSquare = string.IsNullOrWhiteSpace(profile.GridSquare) ? null : profile.GridSquare.Trim().ToUpperInvariant();
        profile.TqslStationLocation = string.IsNullOrWhiteSpace(profile.TqslStationLocation) ? null : profile.TqslStationLocation.Trim();
        profile.ActiveFromUtc = profile.ActiveFromUtc.HasValue ? AsUtcDate(profile.ActiveFromUtc.Value) : null;
        profile.ActiveToUtc = profile.ActiveToUtc.HasValue ? AsUtcDate(profile.ActiveToUtc.Value) : null;
        if (profile.ActiveFromUtc.HasValue && profile.ActiveToUtc.HasValue && profile.ActiveFromUtc > profile.ActiveToUtc)
        {
            (profile.ActiveFromUtc, profile.ActiveToUtc) = (profile.ActiveToUtc, profile.ActiveFromUtc);
        }

        profile.Notes = string.IsNullOrWhiteSpace(profile.Notes) ? null : profile.Notes.Trim();
        if (profile.CreatedUtc == default) profile.CreatedUtc = DateTime.UtcNow;
        profile.CreatedUtc = AsUtc(profile.CreatedUtc);
        profile.ModifiedUtc = DateTime.UtcNow;
    }

    private static void BindProfile(SqliteCommand command, StationProfile profile)
    {
        command.Parameters.AddWithValue("$name", profile.Name);
        command.Parameters.AddWithValue("$callsign", profile.Callsign);
        command.Parameters.AddWithValue("$operator_callsign", (object?)profile.OperatorCallsign ?? DBNull.Value);
        command.Parameters.AddWithValue("$grid_square", (object?)profile.GridSquare ?? DBNull.Value);
        command.Parameters.AddWithValue("$tqsl_station_location", (object?)profile.TqslStationLocation ?? DBNull.Value);
        command.Parameters.AddWithValue("$active_from_utc", profile.ActiveFromUtc.HasValue ? DateTimeUtil.ToSql(profile.ActiveFromUtc.Value) : DBNull.Value);
        command.Parameters.AddWithValue("$active_to_utc", profile.ActiveToUtc.HasValue ? DateTimeUtil.ToSql(profile.ActiveToUtc.Value) : DBNull.Value);
        command.Parameters.AddWithValue("$is_default", profile.IsDefault ? 1 : 0);
        command.Parameters.AddWithValue("$notes", (object?)profile.Notes ?? DBNull.Value);
        command.Parameters.AddWithValue("$created_utc", DateTimeUtil.ToSql(profile.CreatedUtc));
        command.Parameters.AddWithValue("$modified_utc", DateTimeUtil.ToSql(profile.ModifiedUtc));
    }

    private static StationProfile ReadProfile(SqliteDataReader reader)
    {
        string? Text(string name)
        {
            var ordinal = reader.GetOrdinal(name);
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }

        DateTime? Timestamp(string name) => DateTimeUtil.FromSqlNullable(Text(name));

        return new StationProfile
        {
            Id = reader.GetInt64(reader.GetOrdinal("id")),
            Name = Text("name") ?? string.Empty,
            Callsign = Text("callsign") ?? string.Empty,
            OperatorCallsign = Text("operator_callsign"),
            GridSquare = Text("grid_square"),
            TqslStationLocation = Text("tqsl_station_location"),
            ActiveFromUtc = Timestamp("active_from_utc"),
            ActiveToUtc = Timestamp("active_to_utc"),
            IsDefault = reader.GetInt64(reader.GetOrdinal("is_default")) != 0,
            Notes = Text("notes"),
            CreatedUtc = Timestamp("created_utc") ?? DateTime.UtcNow,
            ModifiedUtc = Timestamp("modified_utc") ?? DateTime.UtcNow,
        };
    }

    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private static DateTime AsUtcDate(DateTime value) =>
        DateTime.SpecifyKind(value.Date, DateTimeKind.Utc);
}
