using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace HamLog.Core.Lotw;

/// <summary>
/// Talks to the ARRL Logbook of the World web services. Uploads use the signed .tq8 produced by TQSL;
/// downloads request QSL confirmations or accepted QSOs as an ADIF report.
/// </summary>
public sealed partial class HttpLotwClient : ILotwClient, IDisposable
{
    public const string UploadUrl = "https://lotw.arrl.org/lotw/upload";
    public const string ReportUrl = "https://lotw.arrl.org/lotwuser/lotwreport.adi";

    [GeneratedRegex(@"<!--\s*\.UPL\.\s*(?<result>[a-zA-Z]+)\s*-->", RegexOptions.IgnoreCase)]
    private static partial Regex UplResultRegex();

    [GeneratedRegex(@"<!--\s*\.UPLMESSAGE\.\s*(?<message>[\s\S]*?)\s*-->", RegexOptions.IgnoreCase)]
    private static partial Regex UplMessageRegex();

    private static readonly TimeSpan UploadTimeout = TimeSpan.FromSeconds(35);
    // LoTW may spend several minutes preparing a report, even after a client disconnects.
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);
    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly LotwDebugLog? _debugLog;

    public HttpLotwClient(HttpClient? httpClient = null, LotwDebugLog? debugLog = null)
    {
        _debugLog = debugLog;
        if (httpClient is null)
        {
            _http = new HttpClient(new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
            })
            {
                Timeout = Timeout.InfiniteTimeSpan, // Each request has its own deadline.
            };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("HamLog/1.0 (+amateur radio logbook)");
            _ownsClient = true;
        }
        else
        {
            _http = httpClient;
            _ownsClient = false;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, TimeSpan deadline, string password, CancellationToken cancellationToken)
    {
        var debugLog = _debugLog is { IsEnabled: true } ? _debugLog : null;
        if (debugLog is not null)
        {
            await debugLog.WriteRequestAsync(request, _http.DefaultRequestHeaders, password).ConfigureAwait(false);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(deadline);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            debugLog?.WriteFailure(ex, password);
            throw;
        }

        if (debugLog is not null)
        {
            await debugLog.WriteResponseAsync(response, password).ConfigureAwait(false);
        }

        return response;
    }

    public async Task<LotwHttpResponse> UploadAsync(
        string username,
        string password,
        string tq8Path,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(tq8Path))
        {
            return new LotwHttpResponse(false, 0, $"The signed file '{tq8Path}' was not found.");
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, UploadUrl);
            request.Headers.Authorization = BuildBasicAuth(username, password);

            await using var stream = File.OpenRead(tq8Path);
            using var form = new MultipartFormDataContent();
            using var fileContent = new StreamContent(stream);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(fileContent, "upfile", Path.GetFileName(tq8Path));
            request.Content = form;

            using var response = await SendAsync(request, UploadTimeout, password, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var (uplAccepted, uplMessage) = ParseUploadComments(body);
            var message = ExtractMessage(string.IsNullOrWhiteSpace(uplMessage) ? body : uplMessage, username, password);

            if (response.IsSuccessStatusCode)
            {
                if (uplAccepted == false)
                {
                    return new LotwHttpResponse(
                        false,
                        (int)response.StatusCode,
                        string.IsNullOrWhiteSpace(message) ? "LoTW rejected the upload." : $"LoTW rejected the upload: {message}",
                        body);
                }

                // LoTW documents an explicit accepted/rejected marker, so a page without one proves nothing.
                if (uplAccepted is null)
                {
                    return new LotwHttpResponse(
                        false,
                        (int)response.StatusCode,
                        $"LoTW did not confirm that it accepted the upload. Check your LoTW account before retrying. {message}".TrimEnd(),
                        body);
                }

                return new LotwHttpResponse(
                    true,
                    (int)response.StatusCode,
                    string.IsNullOrWhiteSpace(message) ? "LoTW accepted the upload." : message,
                    body);
            }

            return HttpFailure(response.StatusCode, message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            return new LotwHttpResponse(false, 0, "The LoTW upload timed out.", ex.ToString());
        }
        catch (HttpRequestException ex)
        {
            return new LotwHttpResponse(false, 0, $"Could not reach LoTW: {ex.Message}", ex.ToString());
        }
    }

    public Task<LotwHttpResponse> DownloadReportAsync(
        string username,
        string password,
        DateTime sinceUtc,
        CancellationToken cancellationToken = default) =>
        DownloadReportAsync(username, password, sinceUtc, new LotwQueryOptions(), cancellationToken);

    public async Task<LotwHttpResponse> DownloadReportAsync(
        string username,
        string password,
        DateTime sinceUtc,
        LotwQueryOptions? options,
        CancellationToken cancellationToken = default)
    {
        options ??= new LotwQueryOptions();
        var since = sinceUtc == default ? DateTime.UtcNow.AddDays(-30) : sinceUtc;

        var query = new StringBuilder(ReportUrl);
        query.Append("?login=").Append(Uri.EscapeDataString(username));
        query.Append("&password=").Append(Uri.EscapeDataString(password));
        query.Append("&qso_query=1");
        query.Append("&qso_qsl=").Append(options.ConfirmedOnly ? "yes" : "no");
        if (options.ConfirmedOnly)
        {
            query.Append("&qso_qslsince=").Append(since.ToString("yyyy-MM-dd"));
        }
        else
        {
            query.Append("&qso_qsorxsince=").Append(since.ToString("yyyy-MM-dd"));
        }

        if (!string.IsNullOrWhiteSpace(options.OwnCallsign))
        {
            query.Append("&qso_owncall=").Append(Uri.EscapeDataString(options.OwnCallsign.Trim().ToUpperInvariant()));
        }

        if (options.IncludeOwnCall) query.Append("&qso_withown=yes");
        if (options.IncludeQslDetail) query.Append("&qso_qsldetail=yes");
        if (options.IncludeMyDetail) query.Append("&qso_mydetail=yes");

        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, query.ToString());
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

            using var response = await SendAsync(request, DownloadTimeout, password, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return HttpFailure(response.StatusCode, ExtractMessage(body, username, password));
            }

            var trimmed = body.TrimStart();
            if (trimmed.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
            {
                var detail = ExtractMessage(body, username, password);
                if (detail.Length == 0) detail = "Check the username and password.";
                return new LotwHttpResponse(false, (int)response.StatusCode,
                    $"LoTW returned a web page instead of an ADIF report. {detail}");
            }

            if (!body.Contains("<EOR>", StringComparison.OrdinalIgnoreCase) &&
                !body.Contains("<EOH>", StringComparison.OrdinalIgnoreCase) &&
                !body.Contains("<ADIF_VER", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(body))
                {
                    return new LotwHttpResponse(true, (int)response.StatusCode, "No new LoTW confirmations.", body);
                }

                var detail = ExtractMessage(body, username, password);
                return new LotwHttpResponse(false, (int)response.StatusCode,
                    detail.Length == 0 ? "LoTW did not return a recognisable ADIF report." : $"LoTW: {detail}");
            }

            return new LotwHttpResponse(true, (int)response.StatusCode, "LoTW report downloaded.", body);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            var advice = since < DateTime.UtcNow.AddDays(-31)
                ? "Try Last 30 days for recent updates, or retry the full request later."
                : "Allow the previous request to finish before retrying.";
            return new LotwHttpResponse(false, 0,
                $"The LoTW download timed out after {timer.Elapsed.TotalSeconds:F0} seconds (since {since:yyyy-MM-dd}). {advice}");
        }
        catch (HttpRequestException ex)
        {
            return new LotwHttpResponse(false, 0, $"Could not reach LoTW: {ex.Message}", ex.ToString());
        }
    }

    private static AuthenticationHeaderValue BuildBasicAuth(string username, string password)
    {
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        return new AuthenticationHeaderValue("Basic", token);
    }

    private static (bool? Accepted, string? Message) ParseUploadComments(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return (null, null);

        bool? accepted = null;
        var resultMatch = UplResultRegex().Match(html);
        if (resultMatch.Success)
        {
            var token = resultMatch.Groups["result"].Value.Trim();
            if (token.Equals("accepted", StringComparison.OrdinalIgnoreCase)) accepted = true;
            else if (token.Equals("rejected", StringComparison.OrdinalIgnoreCase)) accepted = false;
        }

        string? message = null;
        var msgMatch = UplMessageRegex().Match(html);
        if (msgMatch.Success)
        {
            var raw = msgMatch.Groups["message"].Value;
            message = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        return (accepted, message);
    }

    private static LotwHttpResponse HttpFailure(HttpStatusCode status, string detail)
    {
        if (detail.Length == 0)
        {
            detail = status switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    "LoTW rejected the username or password. Check your LoTW website login.",
                HttpStatusCode.RequestEntityTooLarge => "The signed log was too large for LoTW.",
                HttpStatusCode.ServiceUnavailable => "LoTW is temporarily unavailable. Try again later.",
                _ => "LoTW did not provide an error explanation.",
            };
        }

        return new LotwHttpResponse(false, (int)status, $"LoTW (HTTP {(int)status}): {detail}");
    }

    [GeneratedRegex(@"<!--.*?-->|<script\b[^>]*>.*?</script>|<style\b[^>]*>.*?</style>|<[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.NonBacktracking)]
    private static partial Regex HtmlMarkupRegex();

    private static string ExtractMessage(string html, string username, string password)
    {
        // This text is also written to the activity log. Skip forms, reports and echoed query strings.
        if (string.IsNullOrWhiteSpace(html) || html.Length > 64 * 1024 ||
            html.Contains("<form", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("<EOR>", StringComparison.OrdinalIgnoreCase)) return string.Empty;

        var bodyStart = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        if (bodyStart >= 0) html = html[bodyStart..];
        var text = WebUtility.HtmlDecode(HtmlMarkupRegex().Replace(html, " "));
        var decoded = WebUtility.UrlDecode(text);
        if (decoded.Contains("password=", StringComparison.OrdinalIgnoreCase) ||
            decoded.Contains("login=", StringComparison.OrdinalIgnoreCase) ||
            decoded.Contains("Authorization:", StringComparison.OrdinalIgnoreCase)) return string.Empty;

        foreach (var secret in new[] { username, password })
        {
            if (string.IsNullOrEmpty(secret)) continue;
            text = text.Replace(secret, "[redacted]", StringComparison.OrdinalIgnoreCase);
            if (WebUtility.UrlDecode(text).Contains(secret, StringComparison.OrdinalIgnoreCase)) return string.Empty;
        }

        var compact = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return compact.Length > 500 ? compact[..497] + "…" : compact;
    }

    public void Dispose()
    {
        if (_ownsClient) _http.Dispose();
    }
}
