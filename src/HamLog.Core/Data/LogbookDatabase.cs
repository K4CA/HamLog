using System.Globalization;
using HamLog.Core.Util;
using Microsoft.Data.Sqlite;

namespace HamLog.Core.Data;

public sealed record DatabaseBackupInfo(
    bool IsValid,
    string? ErrorMessage,
    int QsoCount,
    int StationProfileCount,
    int SchemaVersion);

/// <summary>Owns the SQLite file, schema creation and database-level maintenance.</summary>
public sealed class LogbookDatabase
{
    public const int CurrentSchemaVersion = 2;

    public LogbookDatabase(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath)) throw new ArgumentException("A database path is required.", nameof(databasePath));

        DatabasePath = Path.GetFullPath(databasePath);
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default,
            Pooling = true,
            DefaultTimeout = 15,
        }.ToString();
    }

    public string DatabasePath { get; }

    public string ConnectionString { get; }

    public string? LastMigrationBackupPath { get; private set; }

    public void Initialize(bool createMigrationBackup = true)
    {
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var existingFile = File.Exists(DatabasePath) && new FileInfo(DatabasePath).Length > 0;
        var priorVersion = 0;

        if (existingFile)
        {
            using var probe = OpenConnection();
            priorVersion = ReadUserVersion(probe);
            if (createMigrationBackup && priorVersion > 0 && priorVersion < CurrentSchemaVersion && !string.IsNullOrEmpty(directory))
            {
                try
                {
                    var backupPath = Path.Combine(
                        directory,
                        "backups",
                        $"hamlog-before-v{CurrentSchemaVersion}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.db");
                    BackupTo(backupPath);
                    LastMigrationBackupPath = backupPath;
                }
                catch (Exception)
                {
                    // Do not block opening the database if a pre-migration backup cannot be written.
                }
            }
        }

        using var connection = OpenConnection();
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery();
        }

        using var transaction = connection.BeginTransaction();

        using (var create = connection.CreateCommand())
        {
            create.Transaction = transaction;
            create.CommandText = SchemaSql;
            create.ExecuteNonQuery();
        }

        EnsureQsoColumn(connection, transaction, "station_profile_id", "INTEGER");

        using (var postIndexes = connection.CreateCommand())
        {
            postIndexes.Transaction = transaction;
            postIndexes.CommandText = PostMigrationIndexSql;
            postIndexes.ExecuteNonQuery();
        }

        if (priorVersion < CurrentSchemaVersion)
        {
            MigrateLegacyStationSettings(connection, transaction);
        }

        using (var version = connection.CreateCommand())
        {
            version.Transaction = transaction;
            version.CommandText = $"PRAGMA user_version = {CurrentSchemaVersion};";
            version.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static int ReadUserVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        var result = command.ExecuteScalar();
        return result is null or DBNull ? 0 : Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private static void EnsureQsoColumn(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string columnName,
        string columnDefinition)
    {
        using var pragma = connection.CreateCommand();
        pragma.Transaction = transaction;
        pragma.CommandText = "PRAGMA table_info(qsos);";
        using var reader = pragma.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        using var alter = connection.CreateCommand();
        alter.Transaction = transaction;
        alter.CommandText = $"ALTER TABLE qsos ADD COLUMN {columnName} {columnDefinition};";
        alter.ExecuteNonQuery();
    }

    private static void MigrateLegacyStationSettings(SqliteConnection connection, SqliteTransaction transaction)
    {
        using (var countCmd = connection.CreateCommand())
        {
            countCmd.Transaction = transaction;
            countCmd.CommandText = "SELECT COUNT(*) FROM station_profiles;";
            var existingCount = Convert.ToInt32(countCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (existingCount > 0) return;
        }

        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var readCmd = connection.CreateCommand())
        {
            readCmd.Transaction = transaction;
            readCmd.CommandText = """
                SELECT key, value FROM settings
                WHERE key IN ('station.callsign', 'station.operator', 'station.grid', 'lotw.callsign', 'lotw.location');
                """;
            using var reader = readCmd.ExecuteReader();
            while (reader.Read())
            {
                settings[reader.GetString(0)] = reader.GetString(1);
            }
        }

        string GetSetting(string key) =>
            settings.TryGetValue(key, out var val) ? val.Trim() : string.Empty;

        var stationCall = GetSetting("station.callsign").ToUpperInvariant();
        var lotwCall = GetSetting("lotw.callsign").ToUpperInvariant();
        var stationOperator = GetSetting("station.operator").ToUpperInvariant();
        var stationGrid = GetSetting("station.grid").ToUpperInvariant();
        var lotwLocation = GetSetting("lotw.location");

        var primaryCall = !string.IsNullOrWhiteSpace(stationCall) ? stationCall : lotwCall;
        if (string.IsNullOrWhiteSpace(primaryCall)) return;

        var now = DateTimeUtil.ToSql(DateTime.UtcNow);
        var primaryLocation = string.IsNullOrWhiteSpace(lotwCall) ||
                              string.Equals(primaryCall, lotwCall, StringComparison.OrdinalIgnoreCase)
            ? lotwLocation
            : string.Empty;

        var primaryName = string.IsNullOrWhiteSpace(primaryLocation) ? "Primary" : primaryLocation;
        InsertProfile(
            connection,
            transaction,
            primaryName,
            primaryCall,
            string.IsNullOrWhiteSpace(stationOperator) ? null : stationOperator,
            string.IsNullOrWhiteSpace(stationGrid) ? null : stationGrid,
            string.IsNullOrWhiteSpace(primaryLocation) ? null : primaryLocation,
            isDefault: true,
            now);

        if (!string.IsNullOrWhiteSpace(lotwCall) &&
            !string.Equals(lotwCall, primaryCall, StringComparison.OrdinalIgnoreCase))
        {
            var secondaryName = string.IsNullOrWhiteSpace(lotwLocation) ? "LoTW" : lotwLocation;
            InsertProfile(
                connection,
                transaction,
                secondaryName,
                lotwCall,
                string.IsNullOrWhiteSpace(stationOperator) ? null : stationOperator,
                null,
                string.IsNullOrWhiteSpace(lotwLocation) ? null : lotwLocation,
                isDefault: false,
                now);
        }
    }

    private static void InsertProfile(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string name,
        string callsign,
        string? operatorCallsign,
        string? gridSquare,
        string? tqslStationLocation,
        bool isDefault,
        string now)
    {
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO station_profiles (
                name, callsign, operator_callsign, grid_square, tqsl_station_location,
                active_from_utc, active_to_utc, is_default, notes, created_utc, modified_utc
            ) VALUES (
                $name, $callsign, $operator_callsign, $grid_square, $tqsl_station_location,
                NULL, NULL, $is_default, NULL, $created_utc, $modified_utc
            );
            """;
        insert.Parameters.AddWithValue("$name", name);
        insert.Parameters.AddWithValue("$callsign", callsign);
        insert.Parameters.AddWithValue("$operator_callsign", (object?)operatorCallsign ?? DBNull.Value);
        insert.Parameters.AddWithValue("$grid_square", (object?)gridSquare ?? DBNull.Value);
        insert.Parameters.AddWithValue("$tqsl_station_location", (object?)tqslStationLocation ?? DBNull.Value);
        insert.Parameters.AddWithValue("$is_default", isDefault ? 1 : 0);
        insert.Parameters.AddWithValue("$created_utc", now);
        insert.Parameters.AddWithValue("$modified_utc", now);
        insert.ExecuteNonQuery();
    }

    public SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(ConnectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        command.ExecuteNonQuery();

        return connection;
    }

    public long GetFileSizeBytes() => File.Exists(DatabasePath) ? new FileInfo(DatabasePath).Length : 0;

    /// <summary>Creates a consistent copy of the database using SQLite's online backup API.</summary>
    public void BackupTo(string destinationPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        using var source = OpenConnection();
        var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(destinationPath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());

        destination.Open();
        try
        {
            source.BackupDatabase(destination);
        }
        finally
        {
            destination.Dispose();
        }
    }

    /// <summary>
    /// Validates that <paramref name="sourcePath"/> is a readable HamLog SQLite database backup
    /// and returns its contact/profile counts before restoring.
    /// </summary>
    public DatabaseBackupInfo InspectBackup(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return new DatabaseBackupInfo(false, "Choose a database backup file first.", 0, 0, 0);
        }

        var fullSource = Path.GetFullPath(sourcePath);
        if (!File.Exists(fullSource))
        {
            return new DatabaseBackupInfo(false, $"Backup file not found: {fullSource}", 0, 0, 0);
        }

        if (string.Equals(fullSource, DatabasePath, StringComparison.OrdinalIgnoreCase))
        {
            return new DatabaseBackupInfo(false, "The selected file is the active database. Choose a backup file instead.", 0, 0, 0);
        }

        if (new FileInfo(fullSource).Length == 0)
        {
            return new DatabaseBackupInfo(false, "The selected file is empty.", 0, 0, 0);
        }

        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = fullSource,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 10,
            }.ToString());
            connection.Open();

            using (var check = connection.CreateCommand())
            {
                check.CommandText = "PRAGMA quick_check;";
                var status = Convert.ToString(check.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (!string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    return new DatabaseBackupInfo(false, $"The backup file failed SQLite integrity verification ({status}).", 0, 0, 0);
                }
            }

            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var tablesCmd = connection.CreateCommand())
            {
                tablesCmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
                using var reader = tablesCmd.ExecuteReader();
                while (reader.Read()) tables.Add(reader.GetString(0));
            }

            if (!tables.Contains("qsos") || !tables.Contains("settings"))
            {
                return new DatabaseBackupInfo(false, "The selected SQLite file is not a HamLog database (missing qsos/settings tables).", 0, 0, 0);
            }

            var qsoColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var colsCmd = connection.CreateCommand())
            {
                colsCmd.CommandText = "PRAGMA table_info(qsos);";
                using var reader = colsCmd.ExecuteReader();
                while (reader.Read()) qsoColumns.Add(reader.GetString(1));
            }

            if (!qsoColumns.Contains("callsign") ||
                !qsoColumns.Contains("qso_date_utc") ||
                !qsoColumns.Contains("band") ||
                !qsoColumns.Contains("mode") ||
                !qsoColumns.Contains("dedupe_key"))
            {
                return new DatabaseBackupInfo(false, "The selected database's qsos table does not match HamLog's schema.", 0, 0, 0);
            }

            int qsoCount;
            using (var countCmd = connection.CreateCommand())
            {
                countCmd.CommandText = "SELECT COUNT(*) FROM qsos;";
                qsoCount = Convert.ToInt32(countCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var profileCount = 0;
            if (tables.Contains("station_profiles"))
            {
                using var profCmd = connection.CreateCommand();
                profCmd.CommandText = "SELECT COUNT(*) FROM station_profiles;";
                profileCount = Convert.ToInt32(profCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var version = ReadUserVersion(connection);
            return new DatabaseBackupInfo(true, null, qsoCount, profileCount, version);
        }
        catch (SqliteException ex)
        {
            return new DatabaseBackupInfo(false, $"Could not read backup file as a SQLite database: {ex.Message}", 0, 0, 0);
        }
        catch (IOException ex)
        {
            return new DatabaseBackupInfo(false, $"Could not open backup file: {ex.Message}", 0, 0, 0);
        }
    }

    /// <summary>
    /// Overwrites the active database with the contents of <paramref name="sourcePath"/> using
    /// SQLite's online backup API, optionally saving a safety backup of the current database first,
    /// and upgrades older schemas automatically.
    /// </summary>
    public void RestoreFrom(string sourcePath, string? safetyBackupPath = null)
    {
        var inspection = InspectBackup(sourcePath);
        if (!inspection.IsValid)
        {
            throw new InvalidOperationException(inspection.ErrorMessage ?? "The selected backup file is not valid.");
        }

        var fullSource = Path.GetFullPath(sourcePath);

        if (!string.IsNullOrWhiteSpace(safetyBackupPath) &&
            File.Exists(DatabasePath) &&
            new FileInfo(DatabasePath).Length > 0)
        {
            BackupTo(safetyBackupPath);
        }

        SqliteConnection.ClearAllPools();

        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fullSource,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 15,
        }.ToString()))
        using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 15,
        }.ToString()))
        {
            source.Open();
            destination.Open();

            using (var busy = destination.CreateCommand())
            {
                busy.CommandText = "PRAGMA busy_timeout=5000;";
                busy.ExecuteNonQuery();
            }

            source.BackupDatabase(destination);

            using (var checkpoint = destination.CreateCommand())
            {
                checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                checkpoint.ExecuteNonQuery();
            }
        }

        SqliteConnection.ClearAllPools();
        Initialize(createMigrationBackup: false);
    }

    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS qsos (
            id                     INTEGER PRIMARY KEY AUTOINCREMENT,
            callsign               TEXT NOT NULL COLLATE NOCASE,
            qso_date_utc           TEXT NOT NULL,
            qso_date_off_utc       TEXT,
            band                   TEXT NOT NULL DEFAULT '',
            freq_mhz               REAL,
            mode                   TEXT NOT NULL DEFAULT '',
            submode                TEXT,
            rst_sent               TEXT,
            rst_received           TEXT,
            name                   TEXT,
            qth                    TEXT,
            grid_square            TEXT,
            country                TEXT,
            state                  TEXT,
            county                 TEXT,
            email                  TEXT,
            comment                TEXT,
            notes                  TEXT,
            tx_power               INTEGER,
            contest_id             TEXT,
            stx                    TEXT,
            srx                    TEXT,
            stx_string             TEXT,
            srx_string             TEXT,
            my_callsign            TEXT,
            my_grid_square         TEXT,
            operator               TEXT,
            station_profile_id     INTEGER,
            dxcc                   INTEGER,
            cq_zone                INTEGER,
            itu_zone               INTEGER,
            prop_mode              TEXT,
            sat_name               TEXT,
            pota_ref               TEXT,
            sota_ref               TEXT,
            qsl_sent               TEXT,
            qsl_received           TEXT,
            lotw_qsl_sent          TEXT,
            lotw_qsl_sent_date     TEXT,
            lotw_qsl_received      TEXT,
            lotw_qsl_received_date TEXT,
            source                 TEXT NOT NULL DEFAULT 'Manual',
            external_id            TEXT,
            extra_fields           TEXT,
            dedupe_key             TEXT NOT NULL,
            created_utc            TEXT NOT NULL,
            modified_utc           TEXT NOT NULL
        );

        CREATE UNIQUE INDEX IF NOT EXISTS ix_qsos_dedupe ON qsos(dedupe_key);
        CREATE INDEX IF NOT EXISTS ix_qsos_callsign ON qsos(callsign);
        CREATE INDEX IF NOT EXISTS ix_qsos_date ON qsos(qso_date_utc DESC);
        CREATE INDEX IF NOT EXISTS ix_qsos_lotw_pending ON qsos(lotw_qsl_sent, qso_date_utc);
        CREATE INDEX IF NOT EXISTS ix_qsos_band_mode ON qsos(band, mode);

        CREATE TABLE IF NOT EXISTS settings (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS station_profiles (
            id                    INTEGER PRIMARY KEY AUTOINCREMENT,
            name                  TEXT NOT NULL DEFAULT '',
            callsign              TEXT NOT NULL COLLATE NOCASE,
            operator_callsign     TEXT,
            grid_square           TEXT,
            tqsl_station_location TEXT,
            active_from_utc       TEXT,
            active_to_utc         TEXT,
            is_default            INTEGER NOT NULL DEFAULT 0,
            notes                 TEXT,
            created_utc           TEXT NOT NULL,
            modified_utc          TEXT NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_station_profiles_callsign ON station_profiles(callsign);
        """;

    private const string PostMigrationIndexSql = """
        CREATE INDEX IF NOT EXISTS ix_qsos_my_callsign ON qsos(my_callsign);
        CREATE INDEX IF NOT EXISTS ix_qsos_station_profile ON qsos(station_profile_id);
        """;
}

public sealed class SettingsRepository
{
    private readonly LogbookDatabase _database;

    public SettingsRepository(LogbookDatabase database)
    {
        _database = database;
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is null or DBNull ? null : Convert.ToString(result);
    }

    public async Task SetAsync(string key, string? value, CancellationToken cancellationToken = default)
    {
        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();

        if (value is null)
        {
            command.CommandText = "DELETE FROM settings WHERE key = $key;";
            command.Parameters.AddWithValue("$key", key);
        }
        else
        {
            command.CommandText = """
                INSERT INTO settings (key, value) VALUES ($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<Dictionary<string, string>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        await using var connection = _database.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT key, value FROM settings;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            values[reader.GetString(0)] = reader.GetString(1);
        }

        return values;
    }
}
