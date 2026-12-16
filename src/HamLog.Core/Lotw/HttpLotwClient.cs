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

    private readonly HttpClient _http;
    private readonly bool _ownsClient;

    public HttpLotwClient(HttpClient? httpClient = null)
    {
        if (httpClient is null)
        {
            _http = new HttpClient(new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
            })
            {
                // LoTW can take several minutes to prepare a full-history report.
                Timeout = TimeSpan.FromMinutes(5),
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

            using var uploadTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            uploadTimeout.CancelAfter(TimeSpan.FromSeconds(100));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, uploadTimeout.Token)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var (uplAccepted, uplMessage) = ParseUploadComments(body);
            var message = !string.IsNullOrWhiteSpace(uplMessage) ? uplMessage : ExtractMessage(body);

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

                return new LotwHttpResponse(
                    true,
                    (int)response.StatusCode,
                    string.IsNullOrWhiteSpace(message) ? "LoTW accepted the upload." : message,
                    body);
            }

            var explanation = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    "LoTW rejected the username or password.",
                HttpStatusCode.RequestEntityTooLarge => "The signed log was too large for LoTW.",
                HttpStatusCode.ServiceUnavailable => "LoTW is temporarily unavailable. Try again later.",
                _ => $"LoTW returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).",
            };

            if (!string.IsNullOrWhiteSpace(message) && !message.Contains('<')) explanation += $" {message}";
            return new LotwHttpResponse(false, (int)response.StatusCode, explanation, body);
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

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var explanation = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                        "LoTW rejected the username or password. Use your LoTW website login, not your TQSL certificate password.",
                    HttpStatusCode.ServiceUnavailable => "LoTW is temporarily unavailable. Try again later.",
                    _ => $"LoTW returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).",
                };
                return new LotwHttpResponse(false, (int)response.StatusCode, explanation, body);
            }

            var trimmed = body.TrimStart();
            if (trimmed.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
            {
                return new LotwHttpResponse(
                    false,
                    (int)response.StatusCode,
                    "LoTW returned a web page instead of an ADIF report. Check the username and password.",
                    body);
            }

            if (!body.Contains("<EOR>", StringComparison.OrdinalIgnoreCase) &&
                !body.Contains("<EOH>", StringComparison.OrdinalIgnoreCase) &&
                !body.Contains("<ADIF_VER", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(body))
                {
                    return new LotwHttpResponse(true, (int)response.StatusCode, "No new LoTW confirmations.", body);
                }

                return new LotwHttpResponse(
                    false,
                    (int)response.StatusCode,
                    "LoTW did not return a recognisable ADIF report.",
                    body);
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
                : "Try again later or select a shorter period.";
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

    private static string ExtractMessage(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        // The LoTW upload response is a small HTML page. Pull out text if possible, otherwise return
        // a compact single line so error messages stay readable.
        var text = html;
        var bodyStart = text.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        if (bodyStart >= 0) text = text[bodyStart..];

        var stripped = new StringBuilder(text.Length);
        var insideTag = false;
        foreach (var c in text)
        {
            if (c == '<')
            {
                insideTag = true;
                continue;
            }

            if (c == '>')
            {
                insideTag = false;
                continue;
            }

            if (!insideTag) stripped.Append(c);
        }

        var compact = string.Join(' ', stripped.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return compact.Length > 500 ? compact[..500] : compact;
    }

    public void Dispose()
    {
        if (_ownsClient) _http.Dispose();
    }
}
