using HamLog.Core.Adif;
using HamLog.Core.Data;
using HamLog.Core.Models;

namespace HamLog.Core.Tests;

public class RepositoryTests
{
    private static Qso NewQso(string call = "K1ABC", string band = "20m", string mode = "FT8", int minute = 5)
    {
        return new Qso
        {
            Callsign = call,
            QsoDateUtc = new DateTime(2026, 5, 1, 12, minute, 0, DateTimeKind.Utc),
            Band = band,
            Mode = mode,
            FrequencyMhz = 14.074,
            RstSent = "-10",
            RstReceived = "-08",
            GridSquare = "FN42",
            Country = "United States",
            MyCallsign = "W1AW",
            Source = QsoSource.Manual,
        };
    }

    [Fact]
    public async Task AllRowsIncludesOldestContactBeyondThirtyThousandAndRespectsFilters()
    {
        using var fixture = new TestDatabase();
        using var connection = fixture.Database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE numbers(n) AS (
                SELECT 1 UNION ALL SELECT n + 1 FROM numbers WHERE n < 30001
            )
            INSERT INTO qsos (callsign, qso_date_utc, band, mode, dedupe_key, created_utc, modified_utc)
            SELECT 'K' || n, '2026-05-01 12:00:00', CASE WHEN n = 1 THEN '40m' ELSE '20m' END,
                   'FT8', n, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP FROM numbers;
            """;
        await command.ExecuteNonQueryAsync();

        var repo = fixture.Repository;
        var limited = await repo.QueryAsync(new LogbookQuery { Limit = 2000 });
        Assert.Equal(2000, limited.Count);
        Assert.Equal("K30001", limited[0].Callsign);

        var all = await repo.QueryAsync(new LogbookQuery { Limit = null });
        Assert.Equal(30001, all.Count);
        Assert.Equal("K1", all[^1].Callsign);
        var filtered = await repo.QueryAsync(new LogbookQuery { Limit = null, Band = "40m" });
        Assert.Equal("K1", Assert.Single(filtered).Callsign);
    }

    [Fact]
    public async Task AddsQueriesUpdatesAndDeletesQso()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        var id = await repo.AddAsync(NewQso());
        Assert.True(id > 0);

        var stored = await repo.GetAsync(id);
        Assert.NotNull(stored);
        Assert.Equal("K1ABC", stored.Callsign);
        Assert.Equal("20m", stored.Band);
        Assert.Equal(14.074, stored.FrequencyMhz!.Value, 6);

        var stats = await repo.GetStatsAsync();
        Assert.Equal(1, stats.TotalQsos);
        Assert.Equal(1, stats.LotwPendingUpload);
        Assert.Equal(1, stats.Bands);

        stored.Country = "Canada";
        stored.Notes = "Updated";
        await repo.UpdateAsync(stored);

        var updated = await repo.GetAsync(id);
        Assert.Equal("Canada", updated!.Country);
        Assert.Equal("Updated", updated.Notes);

        Assert.True(await repo.DeleteAsync(id));
        Assert.Equal(0, await repo.CountAsync());
    }

    [Fact]
    public async Task SkipsDuplicatesAndCanImportDuplicatesWhenAsked()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        Assert.True(await repo.AddAsync(NewQso()) > 0);
        Assert.Equal(0, await repo.AddAsync(NewQso()));

        var duplicates = new[] { NewQso(), NewQso() };
        Assert.Equal(2, await repo.AddRangeAsync(duplicates, skipDuplicates: false));
        Assert.Equal(3, await repo.CountAsync());
    }

    [Fact]
    public async Task EditingIdentityRefreshesDuplicateDetection()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        var stored = await repo.GetAsync(await repo.AddAsync(NewQso(minute: 5)));
        stored!.QsoDateUtc = stored.QsoDateUtc.AddMinutes(10);
        await repo.UpdateAsync(stored);

        Assert.Equal(0, await repo.AddAsync(NewQso(minute: 15))); // the corrected contact is a duplicate
        Assert.True(await repo.AddAsync(NewQso(minute: 5)) > 0); // the original details are free again
    }

    [Fact]
    public async Task EditingIntoAnotherContactIsRejected()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        await repo.AddAsync(NewQso(minute: 5));
        var id = await repo.AddAsync(NewQso(minute: 15));
        var stored = await repo.GetAsync(id);
        stored!.QsoDateUtc = stored.QsoDateUtc.AddMinutes(-10);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => repo.UpdateAsync(stored));
        Assert.Contains("already in the logbook", error.Message);
        Assert.Equal(15, (await repo.GetAsync(id))!.QsoDateUtc.Minute);
    }

    [Fact]
    public async Task EditingNotesOnDeliberateDuplicateStillWorks()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        await repo.AddAsync(NewQso());
        var id = await repo.AddAsync(NewQso(), skipDuplicates: false);
        var stored = await repo.GetAsync(id);
        stored!.Notes = "Kept on purpose";
        await repo.UpdateAsync(stored);

        Assert.Equal("Kept on purpose", (await repo.GetAsync(id))!.Notes);
    }

    [Fact]
    public async Task FiltersBySearchBandModeAndConfirmation()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        await repo.AddAsync(NewQso("K1ABC", "20m", "FT8", 1));
        await repo.AddAsync(NewQso("DL1ABC", "40m", "CW", 2));
        var confirmed = NewQso("JA1ABC", "20m", "FT8", 3);
        confirmed.LotwQslReceived = "Y";
        confirmed.LotwQslReceivedDate = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        await repo.AddAsync(confirmed);

        var bySearch = await repo.QueryAsync(new LogbookQuery { SearchText = "DL1" });
        Assert.Equal("DL1ABC", Assert.Single(bySearch).Callsign);

        var byBandAndMode = await repo.QueryAsync(new LogbookQuery { Band = "20M", Mode = "ft8" });
        Assert.Equal(2, byBandAndMode.Count);

        var confirmedOnly = await repo.QueryAsync(new LogbookQuery { ConfirmedOnly = true });
        Assert.Equal("JA1ABC", Assert.Single(confirmedOnly).Callsign);

        var byDate = await repo.QueryAsync(new LogbookQuery
        {
            FromUtc = new DateTime(2026, 5, 1, 12, 2, 0, DateTimeKind.Utc),
            ToUtc = new DateTime(2026, 5, 1, 12, 2, 30, DateTimeKind.Utc),
        });
        Assert.Equal("DL1ABC", Assert.Single(byDate).Callsign);
    }

    [Fact]
    public async Task EscapeCharactersInSearchAreTreatedLiterally()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        var qso = NewQso();
        qso.Notes = "100%_literal";
        await repo.AddAsync(qso);
        await repo.AddAsync(NewQso("W1AW", "40m", "CW", 9));

        var results = await repo.QueryAsync(new LogbookQuery { SearchText = "%_" });
        Assert.Equal("K1ABC", Assert.Single(results).Callsign);
    }

    [Fact]
    public async Task TracksLoTWUploadState()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        await repo.AddAsync(NewQso("K1ABC", "20m", "FT8", 1));
        await repo.AddAsync(NewQso("W1AW", "40m", "CW", 2));

        Assert.Equal(2, await repo.CountPendingLotwAsync());
        var pending = await repo.GetPendingLotwAsync(
            new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 5, 2, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(2, pending.Count);

        var marked = await repo.MarkLotwUploadedAsync(
            [pending[0].Id],
            new DateTime(2026, 5, 3, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(1, marked);
        var stored = await repo.GetAsync(pending[0].Id);
        Assert.Equal("Y", stored!.LotwQslSent);
        Assert.Equal(new DateTime(2026, 5, 3, 0, 0, 0, DateTimeKind.Utc), stored.LotwQslSentDate);
        Assert.Equal(1, await repo.CountPendingLotwAsync());
    }

    [Fact]
    public async Task MatchesAndAppliesLoTWConfirmation()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        var qso = NewQso("K1ABC", "20m", "SSB", 7);
        var id = await repo.AddAsync(qso);

        var confirmation = new Qso
        {
            Callsign = "K1ABC",
            QsoDateUtc = new DateTime(2026, 5, 1, 12, 7, 45, DateTimeKind.Utc),
            Band = "20m",
            Mode = "USB",
            Country = "United States",
            State = "MA",
            LotwQslReceived = "Y",
            LotwQslReceivedDate = new DateTime(2026, 6, 4, 0, 0, 0, DateTimeKind.Utc),
        };

        var match = await repo.FindLotwMatchAsync(confirmation, TimeSpan.FromMinutes(10));
        Assert.NotNull(match);
        Assert.Equal(id, match.Id);

        var applied = await repo.ApplyLotwConfirmationAsync(id, confirmation, confirmation.LotwQslReceivedDate!.Value);
        Assert.True(applied);

        var stored = await repo.GetAsync(id);
        Assert.NotNull(stored);
        Assert.True(stored.IsLotwConfirmed);
        Assert.Equal("Y", stored.LotwQslSent);
        Assert.Equal(new DateTime(2026, 6, 4, 0, 0, 0, DateTimeKind.Utc), stored.LotwQslReceivedDate);
        Assert.Equal("MA", stored.State);
        Assert.Null(stored.QslReceived);
    }

    [Fact]
    public async Task DoesNotApplyConfirmationWithoutModeOrTimeMatch()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        await repo.AddAsync(NewQso("K1ABC", "20m", "CW", 7));

        var wrongMode = new Qso
        {
            Callsign = "K1ABC",
            QsoDateUtc = new DateTime(2026, 5, 1, 12, 7, 0, DateTimeKind.Utc),
            Band = "20m",
            Mode = "FT8",
        };
        Assert.Null(await repo.FindLotwMatchAsync(wrongMode, TimeSpan.FromMinutes(10)));

        var wrongTime = new Qso
        {
            Callsign = "K1ABC",
            QsoDateUtc = new DateTime(2026, 5, 1, 13, 30, 0, DateTimeKind.Utc),
            Band = "20m",
            Mode = "CW",
        };
        Assert.Null(await repo.FindLotwMatchAsync(wrongTime, TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public async Task MarksLargeLoTWUploadBatchesWithoutSQLiteParameterOverflow()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;
        var start = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);

        var qsos = Enumerable.Range(0, 600)
            .Select(i => new Qso
            {
                Callsign = $"K{i}ABC",
                QsoDateUtc = start.AddSeconds(i),
                Band = "20m",
                Mode = "FT8",
            })
            .ToArray();

        Assert.Equal(600, await repo.AddRangeAsync(qsos));
        var stored = await repo.QueryAsync(new LogbookQuery { Limit = 1000 });
        var marked = await repo.MarkLotwUploadedAsync(
            stored.Select(q => q.Id).ToArray(),
            new DateTime(2026, 8, 2, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(600, marked);
        Assert.Equal(0, await repo.CountPendingLotwAsync());
        Assert.All(await repo.QueryAsync(new LogbookQuery { Limit = 1000 }), q => Assert.Equal("Y", q.LotwQslSent));
    }

    [Fact]
    public async Task BacksUpDatabaseToAReadableCopy()
    {
        using var fixture = new TestDatabase();
        await fixture.Repository.AddAsync(NewQso("K1ABC", "20m", "FT8", 1));

        var backupPath = Path.Combine(fixture.Directory, "backup.db");
        fixture.Database.BackupTo(backupPath);
        Assert.True(File.Exists(backupPath));

        var backupDatabase = new LogbookDatabase(backupPath);
        backupDatabase.Initialize();
        var backupRepository = new LogbookRepository(backupDatabase);

        Assert.Equal(1, await backupRepository.CountAsync());
        var qso = Assert.Single(await backupRepository.QueryAsync(new LogbookQuery { Limit = 10 }));
        Assert.Equal("K1ABC", qso.Callsign);
    }

    [Fact]
    public async Task RestoresBackupOverwritingExistingDataAndWritesSafetyBackup()
    {
        using var fixture = new TestDatabase();
        await fixture.Profiles.AddAsync(new StationProfile { Name = "Original", Callsign = "W1AW", TqslStationLocation = "Home" });
        await fixture.Repository.AddAsync(NewQso("K1ORIG", "20m", "FT8", 1));
        await fixture.Repository.AddAsync(NewQso("W2ORIG", "40m", "CW", 2));

        var backupPath = Path.Combine(fixture.Directory, "snapshot.db");
        fixture.Database.BackupTo(backupPath);

        // Mutate the live database so its contents differ completely from the backup.
        var existing = await fixture.Repository.QueryAsync(new LogbookQuery { Limit = 10 });
        foreach (var q in existing) await fixture.Repository.DeleteAsync(q.Id);
        await fixture.Repository.AddAsync(NewQso("DL9NEW", "15m", "SSB", 9));
        await fixture.Profiles.AddAsync(new StationProfile { Name = "Temporary", Callsign = "K9TMP" });
        Assert.Equal(1, await fixture.Repository.CountAsync());

        var inspection = fixture.Database.InspectBackup(backupPath);
        Assert.True(inspection.IsValid, inspection.ErrorMessage);
        Assert.Equal(2, inspection.QsoCount);
        Assert.Equal(1, inspection.StationProfileCount);

        var safetyPath = Path.Combine(fixture.Directory, "before-restore.db");
        fixture.Database.RestoreFrom(backupPath, safetyPath);

        // Live DB now matches the backup (2 original QSOs, 1 original profile).
        Assert.Equal(2, await fixture.Repository.CountAsync());
        var restoredCalls = (await fixture.Repository.QueryAsync(new LogbookQuery { Limit = 10 }))
            .Select(q => q.Callsign)
            .OrderBy(c => c)
            .ToArray();
        Assert.Equal(["K1ORIG", "W2ORIG"], restoredCalls);
        var restoredProfile = Assert.Single(await fixture.Profiles.GetAllAsync());
        Assert.Equal("W1AW", restoredProfile.Callsign);

        // Safety backup preserved the pre-restore state (DL9NEW).
        Assert.True(File.Exists(safetyPath));
        var safetyDb = new LogbookDatabase(safetyPath);
        safetyDb.Initialize();
        var safetyRepo = new LogbookRepository(safetyDb);
        Assert.Equal("DL9NEW", Assert.Single(await safetyRepo.QueryAsync(new LogbookQuery { Limit = 10 })).Callsign);
    }

    [Fact]
    public void InspectBackupRejectsInvalidAndActiveDatabases()
    {
        using var fixture = new TestDatabase();

        var selfCheck = fixture.Database.InspectBackup(fixture.Database.DatabasePath);
        Assert.False(selfCheck.IsValid);
        Assert.Contains("active database", selfCheck.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var notSqlitePath = Path.Combine(fixture.Directory, "not-a-db.db");
        File.WriteAllText(notSqlitePath, "this is plain text, not sqlite");
        var corruptCheck = fixture.Database.InspectBackup(notSqlitePath);
        Assert.False(corruptCheck.IsValid);

        var missingCheck = fixture.Database.InspectBackup(Path.Combine(fixture.Directory, "missing.db"));
        Assert.False(missingCheck.IsValid);
    }

    [Fact]
    public async Task RestoresLegacyV1BackupAndUpgradesSchemaAutomatically()
    {
        using var fixture = new TestDatabase();
        await fixture.Repository.AddAsync(NewQso("K9CURR", "20m", "FT8", 5));

        var v1Path = Path.Combine(fixture.Directory, "v1-backup.db");
        await using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = v1Path }.ToString()))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE qsos (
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
                CREATE UNIQUE INDEX ix_qsos_dedupe ON qsos(dedupe_key);
                CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO settings (key, value) VALUES
                    ('station.callsign', 'N1OLD'),
                    ('lotw.location', 'Old-Home');
                INSERT INTO qsos (callsign, qso_date_utc, band, mode, my_callsign, source, dedupe_key, created_utc, modified_utc)
                VALUES ('G3OLD', '2021-06-01 10:00:00', '40m', 'CW', 'N1OLD', 'ADIF', 'G3OLD|20210601100000|40m|CW|', '2021-06-01 10:00:00', '2021-06-01 10:00:00');
                PRAGMA user_version = 1;
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var inspection = fixture.Database.InspectBackup(v1Path);
        Assert.True(inspection.IsValid, inspection.ErrorMessage);
        Assert.Equal(1, inspection.QsoCount);
        Assert.Equal(1, inspection.SchemaVersion);

        fixture.Database.RestoreFrom(v1Path);

        var restored = Assert.Single(await fixture.Repository.QueryAsync(new LogbookQuery { Limit = 10 }));
        Assert.Equal("G3OLD", restored.Callsign);
        var migratedProfile = Assert.Single(await fixture.Profiles.GetAllAsync());
        Assert.Equal("N1OLD", migratedProfile.Callsign);
        Assert.Equal("Old-Home", migratedProfile.TqslStationLocation);
    }

    [Fact]
    public async Task MergesWsjtxLoggedAndAdifMessagesIntoOneContact()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        var loggedMessage = new Qso
        {
            Callsign = "K1ABC",
            QsoDateUtc = new DateTime(2026, 11, 17, 20, 0, 45, DateTimeKind.Utc),
            Band = "20m",
            Mode = "FT8",
            RstSent = "-10",
            RstReceived = "-12",
            Source = QsoSource.Wsjtx,
            ExternalId = "WSJT-X",
        };

        var adifMessage = new Qso
        {
            Callsign = "K1ABC",
            QsoDateUtc = new DateTime(2026, 11, 17, 19, 59, 45, DateTimeKind.Utc),
            Band = "20m",
            Mode = "FT8",
            GridSquare = "FN42",
            Source = QsoSource.Wsjtx,
        };

        var id = await repo.AddAsync(loggedMessage);
        var duplicate = await repo.FindRecentWsjtxDuplicateAsync(
            adifMessage,
            TimeSpan.FromMinutes(5),
            TimeSpan.FromMinutes(2));

        Assert.NotNull(duplicate);
        Assert.Equal(id, duplicate.Id);

        var merged = await repo.MergeWsjtxDuplicateAsync(duplicate.Id, adifMessage);
        Assert.NotNull(merged);
        Assert.Equal(new DateTime(2026, 11, 17, 19, 59, 45, DateTimeKind.Utc), merged.QsoDateUtc);
        Assert.Equal(new DateTime(2026, 11, 17, 20, 0, 45, DateTimeKind.Utc), merged.QsoDateOffUtc);
        Assert.Equal("FN42", merged.GridSquare);
        Assert.Equal("WSJT-X", merged.ExternalId);
        Assert.Equal(1, await repo.CountAsync());

        // The merged row now uses the ADIF start time in its dedupe key.
        Assert.Equal(0, await repo.AddAsync(adifMessage.Clone()));
    }

    [Fact]
    public async Task DoesNotMergeTwoGenuineQsoLoggedMessages()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;

        await repo.AddAsync(new Qso
        {
            Callsign = "K1ABC",
            QsoDateUtc = new DateTime(2026, 11, 17, 20, 0, 45, DateTimeKind.Utc),
            Band = "20m",
            Mode = "FT8",
            Source = QsoSource.Wsjtx,
            ExternalId = "WSJT-X",
        });

        var repeat = new Qso
        {
            Callsign = "K1ABC",
            QsoDateUtc = new DateTime(2026, 11, 17, 20, 1, 30, DateTimeKind.Utc),
            Band = "20m",
            Mode = "FT8",
            Source = QsoSource.Wsjtx,
            ExternalId = "WSJT-X",
        };

        Assert.Null(await repo.FindRecentWsjtxDuplicateAsync(
            repeat,
            TimeSpan.FromMinutes(5),
            TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public async Task CleansUpOnlyObviousWsjtxDualMessagePairs()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;
        var baseTime = new DateTime(2026, 11, 17, 19, 59, 45, DateTimeKind.Utc);
        var created = DateTime.UtcNow;

        Qso Qso(string call, int seconds, string? externalId) => new()
        {
            Callsign = call,
            QsoDateUtc = baseTime.AddSeconds(seconds),
            Band = "20m",
            Mode = "FT8",
            Source = QsoSource.Wsjtx,
            ExternalId = externalId,
            CreatedUtc = created,
        };

        await repo.AddRangeAsync(
        [
            Qso("W1DUAL", 0, null),
            Qso("W1DUAL", 60, "WSJT-X"),
            Qso("W2DUAL", 0, "WSJT-X"),
            Qso("W2DUAL", 60, null),
            Qso("W3HIST", 0, null),
            Qso("W3HIST", 90, null),
            Qso("W4REAL", 0, "WSJT-X"),
            Qso("W4REAL", 60, "WSJT-X"),
        ], skipDuplicates: false);

        Assert.Equal(2, await repo.CountWsjtxDuplicatePairsAsync());

        var result = await repo.RemoveWsjtxDuplicatePairsAsync();

        Assert.Equal(2, result.PairsCleaned);
        Assert.Equal(2, result.ContactsDeleted);
        Assert.Equal(6, await repo.CountAsync());
        Assert.Equal(0, await repo.CountWsjtxDuplicatePairsAsync());

        var dual = Assert.Single(await repo.QueryAsync(new LogbookQuery { SearchText = "W1DUAL" }));
        Assert.Equal(baseTime, dual.QsoDateUtc);
        Assert.Equal(baseTime.AddSeconds(60), dual.QsoDateOffUtc);
        Assert.Equal("WSJT-X", dual.ExternalId);

        Assert.Equal(2, (await repo.QueryAsync(new LogbookQuery { SearchText = "W3HIST" })).Count);
        Assert.Equal(2, (await repo.QueryAsync(new LogbookQuery { SearchText = "W4REAL" })).Count);
    }

    [Fact]
    public async Task ImportsAdifFileAndSkipsExistingContacts()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Repository;
        await repo.AddAsync(NewQso("K1ABC", "20m", "FT8", 1));

        var path = Path.Combine(fixture.Directory, "import.adi");
        await File.WriteAllTextAsync(path, """
            <ADIF_VER:5>3.1.4
            <EOH>
            <CALL:5>K1ABC<QSO_DATE:8>20260501<TIME_ON:6>120100<BAND:3>20m<MODE:3>FT8<EOR>
            <CALL:4>W1AW<QSO_DATE:8>20260502<TIME_ON:6>130000<BAND:3>40m<MODE:2>CW<NAME:4>Jörg<EOR>
            <CALL:0><QSO_DATE:8>20260502<TIME_ON:6>130000<EOR>
            """);

        var importer = new AdifImportService(repo);
        var result = await importer.ImportFileAsync(path, new QsoDefaults("W1AW", "FN31", "W1AW"));

        Assert.Equal(3, result.TotalRecords);
        Assert.Equal(1, result.Imported);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(1, result.Invalid);
        Assert.Equal(2, await repo.CountAsync());
    }
}
