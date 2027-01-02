using System.Net;
using System.Net.Http.Headers;
using System.Text;
using HamLog.Core.Lotw;

namespace HamLog.Core.Tests;

public class HttpLotwClientTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public HttpRequestMessage? LastRequest { get; private set; }

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (request.Content is not null)
            {
                LastBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            return _responder(request);
        }
    }

    [Fact]
    public async Task FullHistoryTimeoutSuggestsShorterPeriodWithoutReturningCredentials()
    {
        var handler = new StubHandler(request => throw new TaskCanceledException(request.RequestUri!.ToString()));
        using var http = new HttpClient(handler);
        using var client = new HttpLotwClient(http);
        var result = await client.DownloadReportAsync("user", "secret", new DateTime(1927, 1, 1),
            new LotwQueryOptions(OwnCallsign: "K4CA"));

        Assert.False(result.Success);
        Assert.Contains("qso_owncall=K4CA", handler.LastRequest!.RequestUri!.Query);
        Assert.Contains("1927-01-01", result.Message);
        Assert.Contains("Last 30 days", result.Message);
        Assert.DoesNotContain("secret", result.Message + result.Content);
    }

    [Fact]
    public async Task CallerCancellationIsNotAReportTimeout()
    {
        using var cancellation = new CancellationTokenSource();
        using var http = new HttpClient(new StubHandler(_ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        }));
        using var client = new HttpLotwClient(http);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.DownloadReportAsync("user", "secret", DateTime.UtcNow, cancellation.Token));
    }

    [Fact]
    public async Task StopCancelsInFlightUploadAndDownload()
    {
        using var cancellation = new CancellationTokenSource();
        using var http = new HttpClient(new WaitingHandler());
        using var client = new HttpLotwClient(http);
        var path = Path.GetTempFileName();
        try
        {
            var upload = client.UploadAsync("user", "pass", path, cancellation.Token);
            var download = client.DownloadReportAsync("user", "pass", DateTime.UtcNow, cancellation.Token);
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload.WaitAsync(TimeSpan.FromSeconds(2)));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class WaitingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Expected cancellation.");
        }
    }

    [Fact]
    public async Task DownloadBuildsLoTWQueryAndReturnsReport()
    {
        const string report = "<ADIF_VER:5>3.1.4\n<EOH>\n<CALL:5>K1ABC<QSO_DATE:8>20260101<TIME_ON:6>120000<BAND:3>20m<MODE:3>FT8<EOR>";
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(report, Encoding.UTF8, "text/plain"),
        });
        var client = new HttpLotwClient(new HttpClient(handler));

        var response = await client.DownloadReportAsync("test@example.com", "secret", new DateTime(2026, 1, 2));

        Assert.True(response.Success, response.Message);
        Assert.Equal(report, response.Content);
        var uri = handler.LastRequest!.RequestUri!.ToString();
        Assert.Contains("login=test%40example.com", uri);
        Assert.Contains("qso_query=1", uri);
        Assert.Contains("qso_qsl=yes", uri);
        Assert.Contains("qso_qslsince=2026-01-02", uri);
        Assert.Contains("qso_withown=yes", uri);
        Assert.Contains("qso_qsldetail=yes", uri);
        Assert.Contains("qso_mydetail=yes", uri);
        Assert.DoesNotContain("qso_owncall=", uri);
    }

    [Fact]
    public async Task DownloadSupportsOwnCallFilterAndAllAcceptedQsos()
    {
        const string report = "<ADIF_VER:5>3.1.4\n<EOH>\n<CALL:5>K1ABC<STATION_CALLSIGN:5>N1OLD<QSO_DATE:8>20220101<TIME_ON:6>120000<BAND:3>20m<MODE:3>FT8<QSL_RCVD:1>N<EOR>";
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(report, Encoding.UTF8, "text/plain"),
        });
        var client = new HttpLotwClient(new HttpClient(handler));

        var response = await client.DownloadReportAsync(
            "W1AW",
            "secret",
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new LotwQueryOptions(OwnCallsign: "n1old", ConfirmedOnly: false));

        Assert.True(response.Success, response.Message);
        var uri = handler.LastRequest!.RequestUri!.ToString();
        Assert.Contains("qso_qsl=no", uri);
        Assert.Contains("qso_qsorxsince=2020-01-01", uri);
        Assert.Contains("qso_owncall=N1OLD", uri);
        Assert.Contains("qso_withown=yes", uri);
        Assert.Contains("qso_qsldetail=yes", uri);
        Assert.Contains("qso_mydetail=yes", uri);
    }

    [Fact]
    public async Task UploadDetectsLoTWRejectedCommentOnHttp200()
    {
        var path = Path.Combine(Path.GetTempPath(), "hamlog-upload-rej-" + Guid.NewGuid().ToString("N") + ".tq8");
        await File.WriteAllTextAsync(path, "signed-tq8-content");

        try
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "<html><body><!-- .UPL. rejected --><!-- .UPLMESSAGE. Invalid signature for callsign --></body></html>",
                    Encoding.UTF8,
                    "text/html"),
            });
            var client = new HttpLotwClient(new HttpClient(handler));

            var response = await client.UploadAsync("user", "pass", path);

            Assert.False(response.Success);
            Assert.Contains("Invalid signature", response.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task DownloadShowsLoTwPageLimitInsteadOfGeneric503()
    {
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("""
                <html><head><title>Error 503</title></head><body>
                <h1>Error 503</h1><b>Page Request Limit!</b><br>Only one page request per user at a time is allowed.
                <p>Please allow sufficient time for the previous page(s) to finish loading before submitting any further requests.</p>
                <script>hidden()</script></body></html>
                """),
        }));
        using var client = new HttpLotwClient(http);
        var result = await client.DownloadReportAsync("K1ABC", "secret", DateTime.UtcNow);

        Assert.False(result.Success);
        Assert.Contains("HTTP 503", result.Message);
        Assert.Contains("Page Request Limit! Only one page request per user at a time is allowed.", result.Message);
        Assert.Contains("before submitting any further requests.", result.Message);
        Assert.DoesNotContain("<", result.Message);
        Assert.DoesNotContain("hidden", result.Message);
        Assert.DoesNotContain("temporarily unavailable", result.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body><form>login details</form></body></html>")]
    [InlineData("Request failed: ?login=K1ABC&amp;password=s%26cret")]
    public async Task DownloadFallsBackForEmptyOrSensitiveErrors(string body)
    {
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent(body),
        }));
        using var client = new HttpLotwClient(http);
        var result = await client.DownloadReportAsync("K1ABC", "s&cret", DateTime.UtcNow);

        Assert.Equal("LoTW (HTTP 503): LoTW is temporarily unavailable. Try again later.", result.Message);
        Assert.Null(result.Content);
    }

    [Fact]
    public async Task DownloadDecodesEntitiesAndRedactsReflectedCredentials()
    {
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("<body>Invalid account &amp; key: K1ABC s&amp;cret</body>"),
        }));
        using var client = new HttpLotwClient(http);
        var result = await client.DownloadReportAsync("K1ABC", "s&cret", DateTime.UtcNow);

        Assert.Equal("LoTW (HTTP 400): Invalid account & key: [redacted] [redacted]", result.Message);
    }

    [Fact]
    public async Task DownloadRejectsHtmlLoginPage()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<!DOCTYPE html><html><body>Please log in</body></html>", Encoding.UTF8, "text/html"),
        });
        var client = new HttpLotwClient(new HttpClient(handler));

        var response = await client.DownloadReportAsync("user", "wrong", new DateTime(2026, 1, 1));

        Assert.False(response.Success);
        Assert.Contains("web page", response.Message);
    }

    [Fact]
    public async Task DownloadReportsAuthenticationFailure()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var client = new HttpLotwClient(new HttpClient(handler));

        var response = await client.DownloadReportAsync("user", "wrong", new DateTime(2026, 1, 1));

        Assert.False(response.Success);
        Assert.Equal(401, response.StatusCode);
        Assert.Contains("rejected", response.Message);
    }

    [Fact]
    public async Task UploadPostsSignedFileWithBasicAuth()
    {
        var path = Path.Combine(Path.GetTempPath(), "hamlog-upload-" + Guid.NewGuid().ToString("N") + ".tq8");
        await File.WriteAllTextAsync(path, "signed-tq8-content");

        try
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body><!-- .UPL. accepted -->Your log has been uploaded.</body></html>", Encoding.UTF8, "text/html"),
            });
            var client = new HttpLotwClient(new HttpClient(handler));

            var response = await client.UploadAsync("user", "pass", path);

            Assert.True(response.Success, response.Message);
            Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
            Assert.Equal("https://lotw.arrl.org/lotw/upload", handler.LastRequest.RequestUri!.ToString());
            Assert.Equal("Basic", handler.LastRequest.Headers.Authorization!.Scheme);
            Assert.Contains("signed-tq8-content", handler.LastBody);
            Assert.Contains("upfile", handler.LastBody);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task UploadWithoutAcceptanceMarkerIsNotSuccess()
    {
        var path = Path.GetTempFileName();
        try
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body>Down for maintenance.</body></html>", Encoding.UTF8, "text/html"),
            });
            using var client = new HttpLotwClient(new HttpClient(handler));

            var response = await client.UploadAsync("user", "pass", path);

            Assert.False(response.Success);
            Assert.Contains("did not confirm", response.Message);
            Assert.Contains("Down for maintenance.", response.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task UploadReportsRejectedCredentials()
    {
        var path = Path.Combine(Path.GetTempPath(), "hamlog-upload-" + Guid.NewGuid().ToString("N") + ".tq8");
        await File.WriteAllTextAsync(path, "signed");

        try
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
            var client = new HttpLotwClient(new HttpClient(handler));

            var response = await client.UploadAsync("user", "wrong", path);

            Assert.False(response.Success);
            Assert.Equal(403, response.StatusCode);
            Assert.Contains("rejected", response.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task UploadWithoutFileFails()
    {
        var client = new HttpLotwClient(new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))));

        var response = await client.UploadAsync("user", "pass", Path.Combine(Path.GetTempPath(), "missing.tq8"));

        Assert.False(response.Success);
        Assert.Contains("not found", response.Message);
    }
}
