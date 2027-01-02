namespace HamLog.Core.Models;

public sealed class LogbookQuery
{
    /// <summary>Sentinel value for <see cref="StationCallsign"/> matching contacts with no station callsign.</summary>
    public const string UnassignedStation = "__UNASSIGNED__";

    public string? SearchText { get; init; }

    public string? Band { get; init; }

    public string? Mode { get; init; }

    public string? StationCallsign { get; init; }

    public long? StationProfileId { get; init; }

    public bool ConfirmedOnly { get; init; }

    public DateTime? FromUtc { get; init; }

    public DateTime? ToUtc { get; init; }

    /// <summary>Maximum number of matching contacts, or null for all matches.</summary>
    public int? Limit { get; init; } = 2000;

    public bool Ascending { get; init; }
}

public sealed record LogbookStats(
    int TotalQsos,
    int LotwConfirmed,
    int LotwPendingUpload,
    int Bands,
    int Countries,
    DateTime? LastQsoUtc)
{
    public static readonly LogbookStats Empty = new(0, 0, 0, 0, 0, null);
}

public sealed record AdifImportResult(
    int TotalRecords,
    int Imported,
    int Skipped,
    int Invalid,
    IReadOnlyList<string> Warnings)
{
    public bool HasWarnings => Warnings.Count > 0 || Invalid > 0;
}

public sealed record DuplicateCleanupResult(
    int PairsCleaned,
    int ContactsDeleted,
    IReadOnlyList<string> Warnings);
