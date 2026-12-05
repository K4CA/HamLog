using HamLog.Core.Data;
using HamLog.Core.Models;
using Microsoft.Data.Sqlite;

namespace HamLog.Core.Tests;

public class StationProfileTests
{
    [Fact]
    public async Task MigratesV1DatabaseAndLegacySettingsIntoStationProfiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "HamLogTests", "v1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "legacy.db");

        try
        {
            // Construct a genuine v1 database without station_profile_id or station_profiles.
            await using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()))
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
                        ('station.callsign', 'W1AW'),
                        ('station.operator', 'W1AW'),
                        ('station.grid', 'FN31'),
                        ('lotw.callsign', 'N1OLD'),
                        ('lotw.location', 'Old-QTH');
                    INSERT INTO qsos (callsign, qso_date_utc, band, mode, my_callsign, source, dedupe_key, created_utc, modified_utc)
                    VALUES ('K1ABC', '2024-05-01 12:00:00', '20m', 'FT8', 'N1OLD', 'ADIF', 'K1ABC|20240501120000|20m|FT8|', '2024-05-01 12:00:00', '2024-05-01 12:00:00');
                    PRAGMA user_version = 1;
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            var db = new LogbookDatabase(dbPath);
            db.Initialize();

            Assert.NotNull(db.LastMigrationBackupPath);
            Assert.True(File.Exists(db.LastMigrationBackupPath));

            var profileRepo = new StationProfileRepository(db);
            var profiles = await profileRepo.GetAllAsync();
            Assert.Equal(2, profiles.Count);

            var primary = profiles.Single(p => p.IsDefault);
            Assert.Equal("W1AW", primary.Callsign);
            Assert.Equal("FN31", primary.GridSquare);

            var secondary = profiles.Single(p => !p.IsDefault);
            Assert.Equal("N1OLD", secondary.Callsign);
            Assert.Equal("Old-QTH", secondary.TqslStationLocation);

            var qsoRepo = new LogbookRepository(db);
            var existing = Assert.Single(await qsoRepo.QueryAsync(new LogbookQuery { Limit = 10 }));
            Assert.Equal("K1ABC", existing.Callsign);
            Assert.Equal("N1OLD", existing.MyCallsign);
            Assert.Null(existing.StationProfileId);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ManagesMultipleProfilesAndDefaultPromotion()
    {
        using var fixture = new TestDatabase();
        var repo = fixture.Profiles;

        var id1 = await repo.AddAsync(new StationProfile
        {
            Name = "Current Home",
            Callsign = "w1aw",
            GridSquare = "fn31",
            TqslStationLocation = "W1AW-Home",
        });

        var id2 = await repo.AddAsync(new StationProfile
        {
            Name = "Previous Call",
            Callsign = "n1old",
            GridSquare = "fn42",
            TqslStationLocation = "N1OLD-Boston",
            ActiveFromUtc = new DateTime(2018, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ActiveToUtc = new DateTime(2024, 12, 31, 0, 0, 0, DateTimeKind.Utc),
        });

        var all = await repo.GetAllAsync();
        Assert.Equal(2, all.Count);
        Assert.True(all.Single(p => p.Id == id1).IsDefault);
        Assert.False(all.Single(p => p.Id == id2).IsDefault);

        await repo.SetDefaultAsync(id2);
        var defaultProfile = await repo.GetDefaultAsync();
        Assert.NotNull(defaultProfile);
        Assert.Equal(id2, defaultProfile.Id);
        Assert.Equal("N1OLD", defaultProfile.Callsign);

        // Link a QSO to profile 2, then delete profile 2; QSO stays intact with StationProfileId cleared.
        var qsoId = await fixture.Repository.AddAsync(new Qso
        {
            Callsign = "K1ABC",
            QsoDateUtc = new DateTime(2023, 6, 1, 15, 0, 0, DateTimeKind.Utc),
            Band = "20m",
            Mode = "CW",
            MyCallsign = "N1OLD",
            StationProfileId = id2,
        });

        Assert.True(await repo.DeleteAsync(id2));

        var remainingDefault = await repo.GetDefaultAsync();
        Assert.NotNull(remainingDefault);
        Assert.Equal(id1, remainingDefault.Id);

        var qso = await fixture.Repository.GetAsync(qsoId);
        Assert.NotNull(qso);
        Assert.Equal("N1OLD", qso.MyCallsign);
        Assert.Null(qso.StationProfileId);
    }

    [Fact]
    public void ResolverSelectsProfileByIdDateRangeAndGrid()
    {
        var oldQth = new StationProfile
        {
            Id = 1,
            Name = "Old QTH",
            Callsign = "W1AW",
            GridSquare = "FN42",
            TqslStationLocation = "W1AW-Boston",
            ActiveFromUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ActiveToUtc = new DateTime(2023, 12, 31, 0, 0, 0, DateTimeKind.Utc),
        };
        var newQth = new StationProfile
        {
            Id = 2,
            Name = "New QTH",
            Callsign = "W1AW",
            GridSquare = "FN31",
            TqslStationLocation = "W1AW-Newington",
            ActiveFromUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            IsDefault = true,
        };
        var prevCall = new StationProfile
        {
            Id = 3,
            Name = "Previous",
            Callsign = "N1OLD",
            GridSquare = "FN42",
            TqslStationLocation = "N1OLD-Boston",
            ActiveToUtc = new DateTime(2019, 12, 31, 0, 0, 0, DateTimeKind.Utc),
        };
        var profiles = new[] { oldQth, newQth, prevCall };

        Assert.Equal(3, StationProfileResolver.Resolve(profiles, new Qso
        {
            Callsign = "K1ABC",
            MyCallsign = "N1OLD",
            QsoDateUtc = new DateTime(2019, 6, 1, 0, 0, 0, DateTimeKind.Utc),
        })?.Id);

        Assert.Equal(1, StationProfileResolver.Resolve(profiles, new Qso
        {
            Callsign = "K1ABC",
            MyCallsign = "W1AW",
            QsoDateUtc = new DateTime(2022, 5, 1, 0, 0, 0, DateTimeKind.Utc),
        })?.Id);

        Assert.Equal(2, StationProfileResolver.Resolve(profiles, new Qso
        {
            Callsign = "K1ABC",
            MyCallsign = "W1AW",
            QsoDateUtc = new DateTime(2025, 5, 1, 0, 0, 0, DateTimeKind.Utc),
        })?.Id);
    }

    [Fact]
    public async Task FiltersAndBulkAssignsByStationCallsignAndRespectsOwnCallInLotwMatching()
    {
        using var fixture = new TestDatabase();
        var prevProfile = new StationProfile
        {
            Name = "Previous",
            Callsign = "N1OLD",
            OperatorCallsign = "N1OLD",
            GridSquare = "FN42",
            TqslStationLocation = "N1OLD-Boston",
        };
        prevProfile.Id = await fixture.Profiles.AddAsync(prevProfile);

        var idCurrent = await fixture.Repository.AddAsync(new Qso
        {
            Callsign = "DL1ABC",
            QsoDateUtc = new DateTime(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc),
            Band = "20m",
            Mode = "FT8",
            MyCallsign = "W1AW",
            LotwQslSent = "Y",
        });

        var idUnassigned = await fixture.Repository.AddAsync(new Qso
        {
            Callsign = "JA1XYZ",
            QsoDateUtc = new DateTime(2023, 3, 15, 14, 0, 0, DateTimeKind.Utc),
            Band = "40m",
            Mode = "CW",
            MyCallsign = null,
            LotwQslSent = "Y",
        });

        var unassigned = await fixture.Repository.QueryAsync(new LogbookQuery { StationCallsign = LogbookQuery.UnassignedStation });
        Assert.Equal(idUnassigned, Assert.Single(unassigned).Id);

        // Bulk assign unassigned QSO to previous callsign and reset LoTW sent flag.
        var assigned = await fixture.Repository.AssignStationProfileAsync([idUnassigned], prevProfile, resetLotwSent: true);
        Assert.Equal(1, assigned);

        var updated = await fixture.Repository.GetAsync(idUnassigned);
        Assert.Equal("N1OLD", updated!.MyCallsign);
        Assert.Equal("FN42", updated.MyGridSquare);
        Assert.Equal(prevProfile.Id, updated.StationProfileId);
        Assert.Equal("N", updated.LotwQslSent);

        var onlyPrev = await fixture.Repository.QueryAsync(new LogbookQuery { StationCallsign = "N1OLD" });
        Assert.Equal(idUnassigned, Assert.Single(onlyPrev).Id);

        // LoTW confirmation for N1OLD must NOT cross-match a local QSO logged under W1AW.
        var mismatchedOwnCall = new Qso
        {
            Callsign = "DL1ABC",
            MyCallsign = "N1OLD",
            QsoDateUtc = new DateTime(2026, 1, 10, 12, 1, 0, DateTimeKind.Utc),
            Band = "20m",
            Mode = "FT8",
        };
        Assert.Null(await fixture.Repository.FindLotwMatchAsync(mismatchedOwnCall, TimeSpan.FromMinutes(30)));

        // Matching own call DOES find the W1AW QSO.
        var matchingOwnCall = mismatchedOwnCall.Clone();
        matchingOwnCall.MyCallsign = "W1AW";
        var found = await fixture.Repository.FindLotwMatchAsync(matchingOwnCall, TimeSpan.FromMinutes(30));
        Assert.NotNull(found);
        Assert.Equal(idCurrent, found.Id);
    }
}
