using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using HamLog.Core.Logging;

namespace HamLog.Core.Lotw;

/// <summary>
/// Appends the traffic exchanged with LoTW to a text file while the user's "LOTW Debug" switch is on.
/// Passwords, authorization headers and cookies are replaced with [redacted] before anything is written.
/// Failures here are reported to the application log and never interrupt the transfer.
/// </summary>
public sealed partial class LotwDebugLog
{
    public const string FileName = "LOTWData.txt";
    private const string Redacted = "[redacted]";

    private readonly Func<bool> _isEnabled;
    private readonly IAppLogger _logger;
    private readonly object _gate = new();

    public LotwDebugLog(string filePath, Func<bool> isEnabled, IAppLogger? logger = null)
    {
        FilePath = filePath;
        _isEnabled = isEnabled;
        _logger = logger ?? NullAppLogger.Instance;
    }

    public string FilePath { get; }

    public bool IsEnabled => _isEnabled();

    [GeneratedRegex(@"(?<=[?&]password=)[^&\s""'<>]*", RegexOptions.IgnoreCase)]
    private static partial Regex PasswordParameterRegex();

    public async Task WriteRequestAsync(
        HttpRequestMessage request, HttpRequestHeaders defaultHeaders, string password)
    {
        try
        {
            var text = new StringBuilder();
            text.Append(request.Method).Append(' ').AppendLine(request.RequestUri?.AbsoluteUri);
            AppendHeaders(text, defaultHeaders.Where(h => !request.Headers.Contains(h.Key)));
            AppendHeaders(text, request.Headers);

            if (request.Content is MultipartContent multipart)
            {
                AppendHeaders(text, multipart.Headers);
                foreach (var part in multipart)
                {
                    text.AppendLine().AppendLine("--- part ---");
                    AppendHeaders(text, part.Headers);
                    // Buffering first leaves the content readable again when it is actually sent.
                    await part.LoadIntoBufferAsync().ConfigureAwait(false);
                    AppendBody(text, await part.ReadAsByteArrayAsync().ConfigureAwait(false));
                }
            }

            Append("SENT", text.ToString(), password);
        }
        catch (Exception ex)
        {
            Warn(ex);
        }
    }

    public async Task WriteResponseAsync(HttpResponseMessage response, string password)
    {
        try
        {
            var text = new StringBuilder();
            text.Append("HTTP ").Append((int)response.StatusCode).Append(' ').AppendLine(response.ReasonPhrase);
            AppendHeaders(text, response.Headers);
            AppendHeaders(text, response.Content.Headers);
            text.AppendLine();
            text.AppendLine(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            Append("RECEIVED", text.ToString(), password);
        }
        catch (Exception ex)
        {
            Warn(ex);
        }
    }

    public void WriteFailure(Exception exception, string password) =>
        Append("NO RESPONSE", $"{exception.GetType().Name}: {exception.Message}", password);

    private static void AppendHeaders(StringBuilder text, IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers)
    {
        foreach (var (name, values) in headers)
        {
            var secret = name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
                         name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase) ||
                         name.Equals("Cookie", StringComparison.OrdinalIgnoreCase);
            text.Append(name).Append(": ").AppendLine(secret ? Redacted : string.Join(", ", values));
        }
    }

    /// <summary>A .tq8 file is gzip-compressed text, so it is expanded to stay readable.</summary>
    private static void AppendBody(StringBuilder text, byte[] body)
    {
        text.AppendLine();
        if (body.Length > 2 && body[0] == 0x1F && body[1] == 0x8B)
        {
            try
            {
                using var gzip = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
                using var reader = new StreamReader(gzip, Encoding.UTF8);
                var expanded = reader.ReadToEnd();
                text.AppendLine($"({body.Length} bytes sent gzip-compressed; shown decompressed)");
                text.AppendLine(expanded);
                return;
            }
            catch (InvalidDataException)
            {
                text.AppendLine($"({body.Length} bytes of unreadable gzip data, shown as Base64)");
                text.AppendLine(Convert.ToBase64String(body));
                return;
            }
        }

        text.AppendLine(Encoding.UTF8.GetString(body));
    }

    private void Append(string direction, string message, string password)
    {
        try
        {
            var safe = Redact(message, password).TrimEnd();
            var entry = $"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {direction} ====={Environment.NewLine}" +
                        safe + Environment.NewLine + Environment.NewLine;
            lock (_gate)
            {
                File.AppendAllText(FilePath, entry);
            }
        }
        catch (Exception ex)
        {
            Warn(ex);
        }
    }

    private static string Redact(string message, string password)
    {
        message = PasswordParameterRegex().Replace(message, Redacted);
        if (string.IsNullOrEmpty(password)) return message;

        foreach (var form in new[] { password, Uri.EscapeDataString(password), WebUtility.HtmlEncode(password), WebUtility.UrlEncode(password) })
        {
            message = message.Replace(form, Redacted, StringComparison.OrdinalIgnoreCase);
        }

        return message;
    }

    private void Warn(Exception ex) => _logger.Warn($"LOTW Debug could not write to {FilePath}: {ex.Message}");
}
