using System.IO.Compression;
using System.Text;
using HamLog.Core.Lotw;
using HamLog.Core.Models;

namespace HamLog.Core.Tests;

public class LotwServiceTests
{
    private sealed class FakeSigner : ITqslSigner
    {
        public bool Success { get; set; } = true;

        public int StatusCode { get; set; }

        /// <summary>When set, a gzip file with this text is written, like a real .tq8.</summary>
        public string? SignedLog { get; set; }

        public HashSet<string> FailCallsigns { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<TqslSignRequest> Requests { get; } = [];

        public List<string> SignedAdifContents { get; } = [];

        public TqslSignRequest? LastRequest => Requests.LastOrDefault();

        public Task<TqslSignResult> SignAsync(TqslSignRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (File.Exists(request.InputAdifPath))
            {
                SignedAdifContents.Add(File.ReadAllText(request.InputAdifPath));
            }

            var ok = Success && !FailCallsigns.Contains(request.Callsign);
            if (ok && SignedLog is not null)
            {
                using var gzip = new GZipStream(File.Create(request.OutputTq8Path), CompressionMode.Compress);
                gzip.Write(Encoding.Latin1.GetBytes(SignedLog));
            }
            else if (ok) File.WriteAllText(request.OutputTq8Path, $"fake tq8 payload for {request.Callsign}");
            return Task.FromResult(ok
                ? new TqslSignResult(true, "signed", request.TqslPath, request.OutputTq8Path, StatusCode)
                : new TqslSignResult(false, $"certificate not found for {request.Callsign}"));
        }
    }

    private sealed class FakeClient : ILotwClient
    {
        public bool UploadSuccess { get; set; } = true;

        public bool DownloadSuccess { get; set; } = true;

        public string UploadedPath { get; private set; } = string.Empty;

        public List<string> UploadedPaths { get; } = [];

        public DateTime? DownloadSince { get; private set; }

        public LotwQueryOptions? LastQueryOptions { get; private set; }

        public string Report { get; set; } = string.Empty;

        public Task<LotwHttpResponse> UploadAsync(
            string username,
            string password,
            string tq8Path,
            CancellationToken cancellationToken = default)
        {
            UploadedPath = tq8Path;
            UploadedPaths.Add(tq8Path);
            return Task.FromResult(UploadSuccess
                ? new LotwHttpResponse(true, 200, "accepted")
                : new LotwHttpResponse(false, 401, "LoTW rejected the username or password."));
        }

        public Task<LotwHttpResponse> DownloadReportAsync(
            string username,
            string password,
            DateTime sinceUtc,
            CancellationToken cancellationToken = default) =>
            DownloadReportAsync(username, password, sinceUtc, new LotwQueryOptions(), cancellationToken);

        public Task<LotwHttpResponse> DownloadReportAsync(
            string username,
            string password,
            DateTime sinceUtc,
            LotwQueryOptions? options,
            CancellationToken cancellationToken = default)
        {
            DownloadSince = sinceUtc;
            LastQueryOptions = options;
            return Task.FromResult(DownloadSuccess
                ? new LotwHttpResponse(true, 200, "report", Report)
                : new LotwHttpResponse(false, 401, "LoTW rejected the username or password."));
        }
    }

    private static Qso NewQso(string call = "K1ABC")
    {
        return new Qso
        {
            Callsign = call,
            QsoDateUtc = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc),
            Band = "20m",
            FrequencyMhz = 14.074,
            Mode = "FT8",
            Source = QsoSource.Manual,
        };
    }

    [Fact]
    public async Task UploadSignsSendsAndMarksPendingQso()
    {
        using var fixture = new TestDatabase();
        var qso = NewQso();
        var id = await fixture.Repository.AddAsync(qso);
        var signer = new FakeSigner();
        var client = new FakeClient();
        var service = new LotwService(fixture.Repository, signer, client);

        var outcome = await service.UploadAsync(new LotwUploadRequest(
            new LotwCredentials("user", "pass", "W1AW", "Home", null),
            new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)));

        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(1, outcome.PendingCount);
        Assert.Equal(1, outcome.UploadedCount);
        Assert.NotNull(signer.LastRequest);
        Assert.Equal("W1AW", signer.LastRequest!.Callsign);
        Assert.Equal("Home", signer.LastRequest.StationLocation);
        Assert.NotEmpty(client.UploadedPath);
        Assert.False(File.Exists(client.UploadedPath));

        var stored = await fixture.Repository.GetAsync(id);
        Assert.Equal("Y", stored!.LotwQslSent);
        Assert.NotNull(stored.LotwQslSentDate);
        Assert.Equal(0, await fixture.Repository.CountPendingLotwAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PartlySkippedUploadMarksOnlySignedQsos(bool readable)
    {
        using var fixture = new TestDatabase();
        var signedId = await fixture.Repository.AddAsync(NewQso("K1ABC"));
        var skippedId = await fixture.Repository.AddAsync(NewQso("K2XYZ"));
        // Same layout as a file written by TQSL, including the signature tag.
        const string signedLog = """
            <TQSL_IDENT:12>TQSL V2.8.10

            <Rec_Type:5>tCERT
            <CERT_UID:1>1
            <eor>

            <Rec_Type:8>tCONTACT
            <STATION_UID:1>1
            <CALL:5>K1ABC
            <BAND:3>20M
            <MODE:3>FT8
            <QSO_DATE:10>2026-01-01
            <QSO_TIME:9>12:00:00Z
            <SIGN_LOTW_V2.0:8:6>Fj1ZwlPX
            <SIGNDATA:5>K1ABC
            <eor>
            """;
        var signer = new FakeSigner { StatusCode = 9, SignedLog = readable ? signedLog : null };
        var service = new LotwService(fixture.Repository, signer, new FakeClient());

        var outcome = await service.UploadAsync(new LotwUploadRequest(
            new LotwCredentials("user", "pass", "W1AW"),
            new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)));

        Assert.Equal(readable, outcome.Success);
        Assert.Equal(readable ? 1 : 0, outcome.UploadedCount);
        Assert.Contains(outcome.Warnings!, w => w.Contains("stay pending"));
        Assert.Equal(readable, (await fixture.Repository.GetAsync(signedId))!.IsLotwSent);
        Assert.False((await fixture.Repository.GetAsync(skippedId))!.IsLotwSent);
    }

    [Fact]
    public async Task UploadFailureLeavesQsoPending()
    {
        using var fixture = new TestDatabase();
        var id = await fixture.Repository.AddAsync(NewQso());
        var signer = new FakeSigner();
        var client = new FakeClient { UploadSuccess = false };
        var service = new LotwService(fixture.Repository, signer, client);

        var outcome = await service.UploadAsync(new LotwUploadRequest(
            new LotwCredentials("user", "wrong", "W1AW"),
            new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)));

        Assert.False(outcome.Success);
        Assert.Equal(1, outcome.PendingCount);
        Assert.Equal(0, outcome.UploadedCount);
        var stored = await fixture.Repository.GetAsync(id);
        Assert.Null(stored!.LotwQslSent);
    }

    [Fact]
    public async Task InvalidSigningLeavesQsoPending()
    {
        using var fixture = new TestDatabase();
        await fixture.Repository.AddAsync(NewQso());
        var signer = new FakeSigner { Success = false };
        var service = new LotwService(fixture.Repository, signer, new FakeClient());

        var outcome = await service.UploadAsync(new LotwUploadRequest(
            new LotwCredentials("user", "pass", "W1AW"),
            new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)));

        Assert.False(outcome.Success);
        Assert.Equal(1, await fixture.Repository.CountPendingLotwAsync());
    }

    [Fact]
    public async Task DownloadMatchesConfirmationAndFillsMissingDetails()
    {
        using var fixture = new TestDatabase();
        var id = await fixture.Repository.AddAsync(NewQso());

        var report = """
            <ADIF_VER:5>3.1.4
            <EOH>
            <CALL:5>K1ABC<QSO_DATE:8>20260101<TIME_ON:6>120000<BAND:3>20m<MODE:3>FT8<LOTW_QSL_RCVD:1>Y<LOTW_QSLRDATE:8>20260201<COUNTRY:13>United States<EOR>
            """;

        var client = new FakeClient { Report = report };
        var service = new LotwService(fixture.Repository, new FakeSigner(), client, clock: () => new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        var reportPath = Path.Combine(fixture.Directory, "reports", "lotw.adi");

        var outcome = await service.DownloadAsync(new LotwDownloadRequest(
            "user",
            "pass",
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ImportUnmatched: false,
            SaveReportPath: reportPath));

        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(1, outcome.RecordsReceived);
        Assert.Equal(1, outcome.Matched);
        Assert.Equal(0, outcome.Imported);
        Assert.True(File.Exists(reportPath));

        var stored = await fixture.Repository.GetAsync(id);
        Assert.True(stored!.IsLotwConfirmed);
        Assert.Equal(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), stored.LotwQslReceivedDate);
        Assert.Equal("United States", stored.Country);
        Assert.Equal("Y", stored.LotwQslSent);
    }

    [Fact]
    public async Task DownloadCanImportUnmatchedConfirmations()
    {
        using var fixture = new TestDatabase();
        await fixture.Repository.AddAsync(NewQso("K1ABC"));

        var report = """
            <ADIF_VER:5>3.1.4
            <EOH>
            <CALL:5>DL1AB<QSO_DATE:8>20260101<TIME_ON:6>120000<BAND:3>40m<MODE:2>CW<LOTW_QSL_RCVD:1>Y<LOTW_QSLRDATE:8>20260201<COUNTRY:7>Germany<EOR>
            """;

        var service = new LotwService(
            fixture.Repository,
            new FakeSigner(),
            new FakeClient { Report = report },
            clock: () => new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));

        var withoutImport = await service.DownloadAsync(new LotwDownloadRequest(
            "user", "pass", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), ImportUnmatched: false));
        Assert.Equal(1, withoutImport.Unmatched);
        Assert.Equal(0, withoutImport.Imported);
        Assert.Equal(1, await fixture.Repository.CountAsync());

        var withImport = await service.DownloadAsync(new LotwDownloadRequest(
            "user", "pass", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), ImportUnmatched: true));
        Assert.Equal(1, withImport.Imported);
        Assert.Equal(2, await fixture.Repository.CountAsync());

        var imported = (await fixture.Repository.QueryAsync(new LogbookQuery { SearchText = "DL1AB" })).Single();
        Assert.True(imported.IsLotwConfirmed);
        Assert.Equal(QsoSource.Lotw, imported.Source);
    }

    [Fact]
    public async Task EmptyDownloadIsSuccessful()
    {
        using var fixture = new TestDatabase();
        var service = new LotwService(fixture.Repository, new FakeSigner(), new FakeClient { Report = string.Empty });

        var outcome = await service.DownloadAsync(new LotwDownloadRequest(
            "user", "pass", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

        Assert.True(outcome.Success);
        Assert.Equal(0, outcome.RecordsReceived);
        Assert.Contains("No new LoTW confirmations", outcome.Message);
    }

    [Fact]
    public async Task RequiresCredentials()
    {
        using var fixture = new TestDatabase();
        var service = new LotwService(fixture.Repository, new FakeSigner(), new FakeClient());

        var upload = await service.UploadAsync(new LotwUploadRequest(
            new LotwCredentials("", "", "W1AW"),
            DateTime.UtcNow.AddDays(-1),
            DateTime.UtcNow));
        var download = await service.DownloadAsync(new LotwDownloadRequest("", "", DateTime.UtcNow.AddDays(-1)));

        Assert.False(upload.Success);
        Assert.False(download.Success);
    }

    [Fact]
    public async Task MultiCallsignUploadSplitsBatchesPerCallsignAndSkipsUnconfigured()
    {
        using var fixture = new TestDatabase();
        var current = new StationProfile
        {
            Name = "Home",
            Callsign = "W1AW",
            TqslStationLocation = "W1AW-Home",
            IsDefault = true,
        };
        current.Id = await fixture.Profiles.AddAsync(current);

        var previous = new StationProfile
        {
            Name = "Previous",
            Callsign = "N1OLD",
            TqslStationLocation = "N1OLD-Boston",
            ActiveToUtc = new DateTime(2024, 12, 31, 0, 0, 0, DateTimeKind.Utc),
        };
        previous.Id = await fixture.Profiles.AddAsync(previous);

        var qsoCurrent = NewQso("K1ABC");
        qsoCurrent.MyCallsign = "W1AW";
        qsoCurrent.StationProfileId = current.Id;
        var idCurrent = await fixture.Repository.AddAsync(qsoCurrent);

        var qsoPrev = NewQso("DL1ABC");
        qsoPrev.QsoDateUtc = new DateTime(2023, 5, 10, 12, 0, 0, DateTimeKind.Utc);
        qsoPrev.MyCallsign = "N1OLD";
        qsoPrev.StationProfileId = previous.Id;
        var idPrev = await fixture.Repository.AddAsync(qsoPrev);

        var qsoUnknown = NewQso("JA1XYZ");
        qsoUnknown.QsoDateUtc = new DateTime(2021, 3, 4, 10, 0, 0, DateTimeKind.Utc);
        qsoUnknown.MyCallsign = "KA1UNCONF";
        var idUnknown = await fixture.Repository.AddAsync(qsoUnknown);

        var signer = new FakeSigner();
        var client = new FakeClient();
        var service = new LotwService(fixture.Repository, signer, client);

        var outcome = await service.UploadAsync(new LotwUploadRequest(
            new LotwCredentials("W1AW", "pass", "W1AW", "W1AW-Home"),
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            Profiles: [current, previous]));

        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(2, signer.Requests.Count);
        Assert.Equal(2, client.UploadedPaths.Count);
        Assert.Equal(2, outcome.UploadedCount);
        Assert.Contains(signer.Requests, r => r.Callsign == "N1OLD" && r.StationLocation == "N1OLD-Boston" && !r.AllowDuplicates);
        Assert.Contains(signer.Requests, r => r.Callsign == "W1AW" && r.StationLocation == "W1AW-Home" && !r.AllowDuplicates);
        Assert.Contains(signer.SignedAdifContents, adif => adif.Contains("<STATION_CALLSIGN:5>N1OLD") && !adif.Contains("W1AW"));
        Assert.Contains(signer.SignedAdifContents, adif => adif.Contains("<STATION_CALLSIGN:4>W1AW") && !adif.Contains("N1OLD"));

        // Configured callsigns marked uploaded; unconfigured callsign left pending with warning.
        Assert.Equal("Y", (await fixture.Repository.GetAsync(idCurrent))!.LotwQslSent);
        Assert.Equal("Y", (await fixture.Repository.GetAsync(idPrev))!.LotwQslSent);
        Assert.Null((await fixture.Repository.GetAsync(idUnknown))!.LotwQslSent);
        Assert.NotNull(outcome.Warnings);
        Assert.Contains(outcome.Warnings!, w => w.Contains("KA1UNCONF"));
    }

    [Fact]
    public async Task ResubmitTargetsPreviousCallsignWithAllowDuplicates()
    {
        using var fixture = new TestDatabase();
        var current = new StationProfile
        {
            Name = "Home",
            Callsign = "W1AW",
            TqslStationLocation = "W1AW-Home",
            IsDefault = true,
        };
        current.Id = await fixture.Profiles.AddAsync(current);

        var previous = new StationProfile
        {
            Name = "Previous",
            Callsign = "N1OLD",
            TqslStationLocation = "N1OLD-Boston",
        };
        previous.Id = await fixture.Profiles.AddAsync(previous);

        var qsoPrev = NewQso("S51ABC");
        qsoPrev.QsoDateUtc = new DateTime(2022, 6, 1, 14, 0, 0, DateTimeKind.Utc);
        qsoPrev.MyCallsign = "N1OLD";
        qsoPrev.StationProfileId = previous.Id;
        qsoPrev.LotwQslSent = "Y";
        qsoPrev.LotwQslSentDate = new DateTime(2022, 6, 2, 0, 0, 0, DateTimeKind.Utc);
        await fixture.Repository.AddAsync(qsoPrev);

        var qsoCurrent = NewQso("K1ABC");
        qsoCurrent.MyCallsign = "W1AW";
        qsoCurrent.StationProfileId = current.Id;
        qsoCurrent.LotwQslSent = "Y";
        await fixture.Repository.AddAsync(qsoCurrent);

        var signer = new FakeSigner();
        var client = new FakeClient();
        var service = new LotwService(fixture.Repository, signer, client);

        var outcome = await service.UploadAsync(new LotwUploadRequest(
            new LotwCredentials("W1AW", "pass", "W1AW", "W1AW-Home"),
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            Profiles: [current, previous],
            TargetProfileId: previous.Id,
            ResubmitAlreadySent: true));

        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(1, outcome.UploadedCount);
        var signReq = Assert.Single(signer.Requests);
        Assert.Equal("N1OLD", signReq.Callsign);
        Assert.Equal("N1OLD-Boston", signReq.StationLocation);
        Assert.True(signReq.AllowDuplicates);
    }

    [Fact]
    public async Task PartialFailureInMultiCallsignUploadIsolatesFailedBatch()
    {
        using var fixture = new TestDatabase();
        var p1 = new StationProfile { Name = "Home", Callsign = "W1AW", TqslStationLocation = "W1AW-Home", IsDefault = true };
        p1.Id = await fixture.Profiles.AddAsync(p1);
        var p2 = new StationProfile { Name = "Old", Callsign = "N1OLD", TqslStationLocation = "N1OLD-Old" };
        p2.Id = await fixture.Profiles.AddAsync(p2);

        var q1 = NewQso("K1ABC");
        q1.MyCallsign = "W1AW";
        q1.StationProfileId = p1.Id;
        var id1 = await fixture.Repository.AddAsync(q1);

        var q2 = NewQso("DL1ABC");
        q2.QsoDateUtc = new DateTime(2023, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        q2.MyCallsign = "N1OLD";
        q2.StationProfileId = p2.Id;
        var id2 = await fixture.Repository.AddAsync(q2);

        var signer = new FakeSigner();
        signer.FailCallsigns.Add("N1OLD");
        var client = new FakeClient();
        var service = new LotwService(fixture.Repository, signer, client);

        var outcome = await service.UploadAsync(new LotwUploadRequest(
            new LotwCredentials("W1AW", "pass", "W1AW", "W1AW-Home"),
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            Profiles: [p1, p2]));

        Assert.False(outcome.Success);
        Assert.Equal(1, outcome.UploadedCount);
        Assert.Equal("Y", (await fixture.Repository.GetAsync(id1))!.LotwQslSent);
        Assert.Null((await fixture.Repository.GetAsync(id2))!.LotwQslSent);
    }

    [Fact]
    public async Task DownloadPreservesPreviousStationCallsignAndDistinguishesUnconfirmedAcceptedQsos()
    {
        using var fixture = new TestDatabase();
        var prev = new StationProfile { Name = "Old", Callsign = "N1OLD", GridSquare = "FN42", TqslStationLocation = "N1OLD-Boston" };
        prev.Id = await fixture.Profiles.AddAsync(prev);

        var localUnconfirmed = new Qso
        {
            Callsign = "G3ABC",
            QsoDateUtc = new DateTime(2022, 8, 1, 15, 0, 0, DateTimeKind.Utc),
            Band = "20m",
            Mode = "CW",
            MyCallsign = "N1OLD",
        };
        var localId = await fixture.Repository.AddAsync(localUnconfirmed);

        var report = """
            <ADIF_VER:5>3.1.4
            <EOH>
            <STATION_CALLSIGN:5>N1OLD<CALL:5>G3ABC<QSO_DATE:8>20220801<TIME_ON:6>150000<BAND:3>20m<MODE:2>CW<QSL_RCVD:1>N<MY_GRIDSQUARE:4>FN42<APP_LoTW_RXQSO:19>2022-08-02 01:02:03<EOR>
            <STATION_CALLSIGN:5>N1OLD<CALL:5>F5XYZ<QSO_DATE:8>20220803<TIME_ON:6>180000<BAND:3>40m<MODE:3>FT8<QSL_RCVD:1>Y<QSLRDATE:8>20220805<COUNTRY:6>France<MY_GRIDSQUARE:4>FN42<EOR>
            """;

        var client = new FakeClient { Report = report };
        var service = new LotwService(
            fixture.Repository,
            new FakeSigner(),
            client,
            defaults: () => new QsoDefaults("W1AW", "FN31", "W1AW"),
            clock: () => new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));

        var outcome = await service.DownloadAsync(new LotwDownloadRequest(
            "W1AW",
            "pass",
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ImportUnmatched: true,
            OwnCallsign: "N1OLD",
            ConfirmedOnly: false,
            Profiles: [prev]));

        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(2, outcome.RecordsReceived);
        Assert.Equal(1, outcome.Matched);
        Assert.Equal(1, outcome.Imported);
        Assert.NotNull(client.LastQueryOptions);
        Assert.Equal("N1OLD", client.LastQueryOptions!.OwnCallsign);
        Assert.False(client.LastQueryOptions.ConfirmedOnly);

        // Unconfirmed accepted QSO is marked sent, NOT confirmed, and backfills MY_GRIDSQUARE/ProfileId.
        var matched = await fixture.Repository.GetAsync(localId);
        Assert.Equal("Y", matched!.LotwQslSent);
        Assert.False(matched.IsLotwConfirmed);
        Assert.Equal("N1OLD", matched.MyCallsign);
        Assert.Equal("FN42", matched.MyGridSquare);
        Assert.Equal(prev.Id, matched.StationProfileId);
        Assert.Null(matched.QslReceived);

        // Imported historical QSO retains N1OLD (NOT current default W1AW) and is marked confirmed.
        var imported = Assert.Single(await fixture.Repository.QueryAsync(new LogbookQuery { SearchText = "F5XYZ" }));
        Assert.Equal("N1OLD", imported.MyCallsign);
        Assert.Equal("FN42", imported.MyGridSquare);
        Assert.Equal(prev.Id, imported.StationProfileId);
        Assert.True(imported.IsLotwConfirmed);
        Assert.Null(imported.QslReceived);
    }
}
