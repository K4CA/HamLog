using HamLog.Core.Models;

namespace HamLog.Core.Lotw;

public sealed record LotwCredentials(
    string Username,
    string Password,
    string Callsign,
    string? StationLocation = null,
    string? TqslPath = null);

public sealed record LotwQueryOptions(
    string? OwnCallsign = null,
    bool ConfirmedOnly = true,
    bool IncludeOwnCall = true,
    bool IncludeQslDetail = true,
    bool IncludeMyDetail = true);

public sealed record LotwUploadRequest(
    LotwCredentials Credentials,
    DateTime FromUtc,
    DateTime ToUtc,
    IReadOnlyList<StationProfile>? Profiles = null,
    long? TargetProfileId = null,
    bool ResubmitAlreadySent = false);

public sealed record LotwDownloadRequest(
    string Username,
    string Password,
    DateTime SinceUtc,
    bool ImportUnmatched = false,
    string? SaveReportPath = null,
    string? OwnCallsign = null,
    bool ConfirmedOnly = true,
    IReadOnlyList<StationProfile>? Profiles = null);

public sealed record LotwBatchSummary(
    string Callsign,
    string StationLocation,
    int CandidateCount,
    int UploadedCount,
    bool Success,
    string Message);

public sealed record LotwUploadOutcome(
    bool Success,
    string Message,
    int PendingCount,
    int UploadedCount,
    DateTime? CompletedUtc = null,
    string? KeptFilesPath = null,
    IReadOnlyList<string>? Warnings = null,
    IReadOnlyList<LotwBatchSummary>? Batches = null);

public sealed record LotwDownloadOutcome(
    bool Success,
    string Message,
    int RecordsReceived,
    int Matched,
    int Imported,
    int Unmatched,
    DateTime? CompletedUtc = null,
    string? SavedReportPath = null,
    IReadOnlyList<string>? Warnings = null);

public sealed record LotwHttpResponse(
    bool Success,
    int StatusCode,
    string Message,
    string? Content = null);

public sealed record TqslSignRequest(
    string InputAdifPath,
    string OutputTq8Path,
    string Callsign,
    string? StationLocation,
    string? TqslPath,
    bool AllowDuplicates = false);

public sealed record TqslSignResult(
    bool Success,
    string Message,
    string? TqslPath = null,
    string? OutputPath = null,
    int? FinalStatusCode = null);

public interface ILotwClient
{
    Task<LotwHttpResponse> UploadAsync(
        string username,
        string password,
        string tq8Path,
        CancellationToken cancellationToken = default);

    Task<LotwHttpResponse> DownloadReportAsync(
        string username,
        string password,
        DateTime sinceUtc,
        CancellationToken cancellationToken = default);

    Task<LotwHttpResponse> DownloadReportAsync(
        string username,
        string password,
        DateTime sinceUtc,
        LotwQueryOptions? options,
        CancellationToken cancellationToken = default) =>
        DownloadReportAsync(username, password, sinceUtc, cancellationToken);
}

public interface ITqslSigner
{
    Task<TqslSignResult> SignAsync(TqslSignRequest request, CancellationToken cancellationToken = default);
}

public sealed class LotwException : Exception
{
    public LotwException(string message) : base(message)
    {
    }

    public LotwException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
