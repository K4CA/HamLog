using HamLog.Core.Models;

namespace HamLog.Core.Data;

public interface ILogbookRepository
{
    /// <summary>Adds one contact. Returns the new id, or 0 when the contact is a duplicate.</summary>
    Task<long> AddAsync(Qso qso, bool skipDuplicates = true, CancellationToken cancellationToken = default);

    Task<int> AddRangeAsync(IEnumerable<Qso> qsos, bool skipDuplicates = true, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves changes to a contact. Throws <see cref="InvalidOperationException"/> when the edit would
    /// make it a duplicate of another contact.
    /// </summary>
    Task UpdateAsync(Qso qso, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);

    Task<Qso?> GetAsync(long id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Qso>> QueryAsync(LogbookQuery query, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Qso>> GetForExportAsync(LogbookQuery query, CancellationToken cancellationToken = default);

    Task<LogbookStats> GetStatsAsync(CancellationToken cancellationToken = default);

    Task<LogbookStats> GetStatsAsync(string? stationCallsign, CancellationToken cancellationToken = default);

    Task<int> CountAsync(CancellationToken cancellationToken = default);

    Task<int> CountPendingLotwAsync(CancellationToken cancellationToken = default);

    Task<int> CountPendingLotwAsync(string? stationCallsign, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Qso>> GetPendingLotwAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int limit = 100_000,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Qso>> GetLotwUploadCandidatesAsync(
        DateTime fromUtc,
        DateTime toUtc,
        string? stationCallsign = null,
        long? stationProfileId = null,
        bool includeAlreadySent = false,
        int limit = 100_000,
        CancellationToken cancellationToken = default);

    Task<int> MarkLotwUploadedAsync(
        IReadOnlyCollection<long> ids,
        DateTime sentOnUtc,
        CancellationToken cancellationToken = default);

    Task<int> MarkLotwPendingAsync(
        IReadOnlyCollection<long> ids,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> GetDistinctStationCallsignsAsync(CancellationToken cancellationToken = default);

    Task<int> AssignStationProfileAsync(
        IReadOnlyCollection<long> ids,
        StationProfile profile,
        bool resetLotwSent = false,
        CancellationToken cancellationToken = default);

    /// <summary>Finds the local QSO that corresponds to a LoTW confirmation record.</summary>
    Task<Qso?> FindLotwMatchAsync(Qso confirmation, TimeSpan tolerance, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds a recently saved WSJT-X contact whose time is close but whose origin differs
    /// (QSO_LOGGED vs LOGGED_ADIF). Used to merge the two messages into one contact.
    /// </summary>
    Task<Qso?> FindRecentWsjtxDuplicateAsync(
        Qso candidate,
        TimeSpan timeTolerance,
        TimeSpan recency,
        CancellationToken cancellationToken = default);

    /// <summary>Merges a second WSJT-X message into an existing contact and returns the updated contact.</summary>
    Task<Qso?> MergeWsjtxDuplicateAsync(long existingId, Qso incoming, CancellationToken cancellationToken = default);

    Task<int> CountWsjtxDuplicatePairsAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes the obvious QSO_LOGGED/LOGGED_ADIF pairs created before duplicate merging existed.</summary>
    Task<DuplicateCleanupResult> RemoveWsjtxDuplicatePairsAsync(CancellationToken cancellationToken = default);

    /// <summary>Marks a QSO confirmed and fills in any missing details supplied by LoTW.</summary>
    Task<bool> ApplyLotwConfirmationAsync(
        long id,
        Qso confirmation,
        DateTime confirmationDateUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Marks a QSO accepted/uploaded by LoTW and fills in any missing station details without marking it confirmed.</summary>
    Task<bool> ApplyLotwAcceptedAsync(
        long id,
        Qso lotwRecord,
        DateTime? uploadedDateUtc = null,
        CancellationToken cancellationToken = default);
}
