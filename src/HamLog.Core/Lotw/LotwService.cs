using System.Globalization;
using HamLog.Core.Adif;
using HamLog.Core.Data;
using HamLog.Core.Logging;
using HamLog.Core.Models;

namespace HamLog.Core.Lotw;

/// <summary>
/// Implements the LoTW "check-in" (sign and upload QSOs, split per station callsign and TQSL
/// station location) and "check-out" (download confirmations or accepted QSOs) workflows.
/// </summary>
public sealed class LotwService
{
    private const int MaxUploadQsos = 50_000;
    private static readonly TimeSpan MatchTolerance = TimeSpan.FromMinutes(30);

    private readonly ILogbookRepository _repository;
    private readonly ITqslSigner _signer;
    private readonly ILotwClient _client;
    private readonly IAppLogger _logger;
    private readonly Func<QsoDefaults> _defaults;
    private readonly Func<DateTime> _clock;

    public LotwService(
        ILogbookRepository repository,
        ITqslSigner signer,
        ILotwClient client,
        IAppLogger? logger = null,
        Func<QsoDefaults>? defaults = null,
        Func<DateTime>? clock = null)
    {
        _repository = repository;
        _signer = signer;
        _client = client;
        _logger = logger ?? NullAppLogger.Instance;
        _defaults = defaults ?? (() => new QsoDefaults());
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public async Task<LotwUploadOutcome> UploadAsync(
        LotwUploadRequest request,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Credentials.Username) ||
            string.IsNullOrWhiteSpace(request.Credentials.Password))
        {
            return new LotwUploadOutcome(false, "Enter your LoTW username and password first.", 0, 0);
        }

        var from = ToUtc(request.FromUtc);
        var to = ToUtc(request.ToUtc);
        if (from > to) (from, to) = (to, from);

        try
        {
            var warnings = new List<string>();
            var plan = await BuildUploadBatchesAsync(request, from, to, warnings, progress, cancellationToken)
                .ConfigureAwait(false);

            if (plan.ErrorMessage is not null)
            {
                return new LotwUploadOutcome(false, plan.ErrorMessage, plan.TotalCandidates, 0, _clock(), Warnings: warnings);
            }

            if (plan.TotalCandidates == 0)
            {
                var emptyMsg = request.ResubmitAlreadySent
                    ? "No QSOs were found in that date range for the selected station profile."
                    : "No QSOs are pending a LoTW upload for that date range.";
                return new LotwUploadOutcome(true, emptyMsg, 0, 0, _clock(), Warnings: warnings);
            }

            if (plan.Batches.Count == 0)
            {
                return new LotwUploadOutcome(
                    false,
                    warnings.FirstOrDefault() ?? "No QSOs could be matched to a configured station profile and TQSL station location.",
                    plan.TotalCandidates,
                    0,
                    _clock(),
                    Warnings: warnings);
            }

            var workDirectory = CreateWorkDirectory();
            var stamp = _clock().ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var batchSummaries = new List<LotwBatchSummary>(plan.Batches.Count);
            var totalUploaded = 0;
            var anyFailed = false;
            var keepDirectory = false;

            for (var index = 0; index < plan.Batches.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = plan.Batches[index];
                var safeCall = SanitizeFileSegment(batch.Callsign);
                var suffix = plan.Batches.Count > 1 ? $"-{index + 1}-{safeCall}" : string.Empty;
                var adifPath = Path.Combine(workDirectory, $"hamlog-{stamp}{suffix}.adi");
                var tq8Path = Path.Combine(workDirectory, $"hamlog-{stamp}{suffix}.tq8");
                var batchLabel = string.IsNullOrWhiteSpace(batch.StationLocation)
                    ? batch.Callsign
                    : $"{batch.Callsign} ({batch.StationLocation})";

                progress?.Report($"Exporting {batch.Qsos.Count} QSOs for {batchLabel}…");
                var exportQsos = batch.Qsos.Select(q =>
                {
                    var clone = q.Clone();
                    clone.MyCallsign = batch.Callsign;
                    return clone;
                }).ToList();

                await AdifWriter.WriteFileAsync(adifPath, exportQsos, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                progress?.Report($"Signing {batch.Qsos.Count} QSOs for {batchLabel} with TQSL…");
                var signResult = await _signer.SignAsync(
                    new TqslSignRequest(
                        adifPath,
                        tq8Path,
                        batch.Callsign,
                        batch.StationLocation,
                        request.Credentials.TqslPath,
                        AllowDuplicates: request.ResubmitAlreadySent),
                    cancellationToken).ConfigureAwait(false);

                if (!signResult.Success)
                {
                    anyFailed = true;
                    keepDirectory = true;
                    _logger.Warn($"LoTW signing failed for {batchLabel}: {signResult.Message}");
                    batchSummaries.Add(new LotwBatchSummary(
                        batch.Callsign,
                        batch.StationLocation ?? string.Empty,
                        batch.Qsos.Count,
                        0,
                        false,
                        signResult.Message));
                    warnings.Add($"{batchLabel}: {signResult.Message}");
                    continue;
                }

                // Status 9 means TQSL left some contacts out, so find out which ones it did sign.
                IReadOnlyList<Qso> signedQsos = signResult.FinalStatusCode == 9
                    ? SignedLogReader.FindSigned(tq8Path, batch.Qsos)
                    : batch.Qsos;
                var skippedCount = batch.Qsos.Count - signedQsos.Count;

                if (!string.IsNullOrWhiteSpace(signResult.Message))
                {
                    _logger.Info($"TQSL ({batchLabel}): {signResult.Message}");
                }

                progress?.Report($"Uploading signed log for {batchLabel} to LoTW…");
                var upload = await _client.UploadAsync(
                    request.Credentials.Username,
                    request.Credentials.Password,
                    tq8Path,
                    cancellationToken).ConfigureAwait(false);

                if (!upload.Success)
                {
                    anyFailed = true;
                    keepDirectory = true;
                    _logger.Warn($"LoTW upload failed for {batchLabel}: {upload.Message}");
                    batchSummaries.Add(new LotwBatchSummary(
                        batch.Callsign,
                        batch.StationLocation ?? string.Empty,
                        batch.Qsos.Count,
                        0,
                        false,
                        upload.Message));
                    warnings.Add($"{batchLabel}: {upload.Message}");
                    continue;
                }

                if (skippedCount > 0)
                {
                    warnings.Add(
                        $"{batchLabel}: {skippedCount} of {batch.Qsos.Count} QSOs could not be confirmed as signed and stay pending. " +
                        "TQSL skips duplicates and QSOs outside the certificate date range. If LoTW already has them, " +
                        "download All accepted QSOs & QSLs to update the logbook.");
                }

                progress?.Report($"Marking {signedQsos.Count} QSOs for {batchLabel} as uploaded…");
                var marked = await _repository.MarkLotwUploadedAsync(
                    signedQsos.Select(q => q.Id).ToArray(),
                    _clock().Date,
                    // Finish recording an accepted batch even if Stop was just pressed.
                    CancellationToken.None).ConfigureAwait(false);

                totalUploaded += marked;
                TryDelete(adifPath);
                TryDelete(tq8Path);

                batchSummaries.Add(new LotwBatchSummary(
                    batch.Callsign,
                    batch.StationLocation ?? string.Empty,
                    batch.Qsos.Count,
                    marked,
                    true,
                    string.IsNullOrWhiteSpace(upload.Message) ? "Uploaded to LoTW." : upload.Message));

                _logger.Info($"LoTW upload ({batchLabel}): {marked} QSOs accepted by LoTW.");
                if (!string.IsNullOrWhiteSpace(upload.Message)) _logger.Info($"LoTW response ({batchLabel}): {upload.Message}");
            }

            if (!keepDirectory)
            {
                TryDeleteDirectoryIfEmpty(workDirectory);
            }

            var overallSuccess = !anyFailed && totalUploaded > 0;
            string summaryMessage;
            if (!anyFailed && totalUploaded == 0)
            {
                summaryMessage = "LoTW accepted the upload, but no QSOs could be confirmed as signed. They stay pending.";
            }
            else if (!anyFailed)
            {
                summaryMessage = plan.Batches.Count == 1
                    ? $"{totalUploaded} QSO{(totalUploaded == 1 ? string.Empty : "s")} signed and uploaded to LoTW."
                    : $"{totalUploaded} QSO{(totalUploaded == 1 ? string.Empty : "s")} signed and uploaded across {plan.Batches.Count} callsign batches.";
            }
            else if (totalUploaded > 0)
            {
                var failedCount = batchSummaries.Count(b => !b.Success);
                summaryMessage =
                    $"Uploaded {totalUploaded} QSO{(totalUploaded == 1 ? string.Empty : "s")}, " +
                    $"but {failedCount} callsign batch{(failedCount == 1 ? string.Empty : "es")} failed. See warnings below.";
            }
            else
            {
                summaryMessage = batchSummaries.FirstOrDefault(b => !b.Success)?.Message ?? "LoTW upload failed.";
            }

            return new LotwUploadOutcome(
                overallSuccess,
                summaryMessage,
                plan.TotalCandidates,
                totalUploaded,
                _clock(),
                keepDirectory ? workDirectory : null,
                warnings.Count > 0 ? warnings.Take(50).ToArray() : null,
                batchSummaries);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error("LoTW upload failed.", ex);
            return new LotwUploadOutcome(false, $"LoTW upload failed: {ex.Message}", 0, 0);
        }
    }

    public async Task<LotwDownloadOutcome> DownloadAsync(
        LotwDownloadRequest request,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            return new LotwDownloadOutcome(
                false,
                "Enter your LoTW username and password first.",
                0, 0, 0, 0);
        }

        var since = ToUtc(request.SinceUtc);
        if (since == default) since = _clock().AddDays(-30);
        var ownCallFilter = AdifMapper.NormalizeCallsign(request.OwnCallsign);

        try
        {
            var scopeLabel = ownCallFilter is null ? "all callsigns" : ownCallFilter;
            progress?.Report(request.ConfirmedOnly
                ? $"Requesting confirmations from LoTW ({scopeLabel})…"
                : $"Requesting accepted QSOs and confirmations from LoTW ({scopeLabel})…");

            var queryOptions = new LotwQueryOptions(
                OwnCallsign: ownCallFilter,
                ConfirmedOnly: request.ConfirmedOnly,
                IncludeOwnCall: true,
                IncludeQslDetail: true,
                IncludeMyDetail: true);

            var response = await _client
                .DownloadReportAsync(request.Username, request.Password, since, queryOptions, cancellationToken)
                .ConfigureAwait(false);

            if (!response.Success)
            {
                _logger.Warn($"LoTW download failed ({scopeLabel}, confirmedOnly={request.ConfirmedOnly}, since={since:yyyy-MM-dd}): {response.Message}");
                return new LotwDownloadOutcome(false, response.Message, 0, 0, 0, 0, _clock());
            }

            var report = response.Content ?? string.Empty;
            var savedPath = request.SaveReportPath;
            if (!string.IsNullOrWhiteSpace(savedPath) && !string.IsNullOrWhiteSpace(report))
            {
                try
                {
                    var directory = Path.GetDirectoryName(Path.GetFullPath(savedPath));
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                    await File.WriteAllTextAsync(savedPath, report, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.Warn($"Could not save the LoTW report to '{savedPath}': {ex.Message}");
                    savedPath = null;
                }
            }

            var document = AdifReader.Read(report);
            var warnings = new List<string>(document.Warnings);
            var defaults = ownCallFilter is not null
                ? new QsoDefaults(ownCallFilter)
                : _defaults();
            var profiles = request.Profiles ?? [];

            var matched = 0;
            var imported = 0;
            var unmatched = 0;

            foreach (var record in document.Records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var lotwQso = AdifMapper.ToQso(record, defaults, QsoSource.Lotw, warnings);
                if (lotwQso is null)
                {
                    unmatched++;
                    continue;
                }

                // In LoTW's lotwreport.adi output, QSL_RCVD='Y' indicates an LoTW confirmation
                // (not a paper QSL card).
                var isConfirmed = request.ConfirmedOnly ||
                                  lotwQso.IsLotwConfirmed ||
                                  string.Equals(lotwQso.QslReceived, "Y", StringComparison.OrdinalIgnoreCase);
                lotwQso.QslReceived = null;

                if (profiles.Count > 0)
                {
                    var resolvedProfile = StationProfileResolver.Resolve(profiles, lotwQso);
                    if (resolvedProfile is not null)
                    {
                        lotwQso.StationProfileId = resolvedProfile.Id;
                    }
                }

                var rxQsoDate = TryParseLotwTimestampDate(record.Get("APP_LOTW_RXQSO"));
                lotwQso.LotwQslSent = "Y";
                if (isConfirmed)
                {
                    lotwQso.LotwQslReceived = "Y";
                    lotwQso.LotwQslReceivedDate ??= TryParseLotwTimestampDate(record.Get("APP_LOTW_RXQSL")) ?? _clock().Date;
                    lotwQso.LotwQslSentDate ??= rxQsoDate ?? lotwQso.LotwQslReceivedDate;
                }
                else
                {
                    lotwQso.LotwQslReceived = null;
                    lotwQso.LotwQslReceivedDate = null;
                    lotwQso.LotwQslSentDate ??= rxQsoDate ?? _clock().Date;
                }

                var match = await _repository
                    .FindLotwMatchAsync(lotwQso, MatchTolerance, cancellationToken)
                    .ConfigureAwait(false);

                if (match is not null)
                {
                    if (isConfirmed)
                    {
                        await _repository.ApplyLotwConfirmationAsync(
                            match.Id,
                            lotwQso,
                            lotwQso.LotwQslReceivedDate ?? _clock().Date,
                            cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await _repository.ApplyLotwAcceptedAsync(
                            match.Id,
                            lotwQso,
                            lotwQso.LotwQslSentDate,
                            cancellationToken).ConfigureAwait(false);
                    }

                    matched++;
                }
                else if (request.ImportUnmatched)
                {
                    var id = await _repository.AddAsync(lotwQso, skipDuplicates: true, cancellationToken)
                        .ConfigureAwait(false);
                    if (id > 0) imported++;
                    else unmatched++;
                }
                else
                {
                    unmatched++;
                }
            }

            TryDeleteEmptyReport(savedPath);
            if (!string.IsNullOrWhiteSpace(savedPath) && !File.Exists(savedPath))
            {
                savedPath = null;
            }

            TryDeleteDirectoryIfEmpty(Path.GetDirectoryName(request.SaveReportPath) ?? string.Empty);

            var records = document.Records.Count;
            var itemNoun = request.ConfirmedOnly ? "confirmation" : "record";
            var message = records == 0
                ? request.ConfirmedOnly
                    ? $"No new LoTW confirmations since {since:yyyy-MM-dd}."
                    : $"No LoTW QSOs received since {since:yyyy-MM-dd}."
                : $"{records} {itemNoun}{(records == 1 ? string.Empty : "s")} received · " +
                  $"{matched} matched · {imported} imported · {unmatched} unmatched.";

            _logger.Info($"LoTW download ({scopeLabel}, confirmedOnly={request.ConfirmedOnly}): {records} records, {matched} matched, {imported} imported, {unmatched} unmatched.");

            return new LotwDownloadOutcome(
                true,
                message,
                records,
                matched,
                imported,
                unmatched,
                _clock(),
                savedPath,
                warnings.Take(50).ToArray());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error("LoTW download failed.", ex);
            return new LotwDownloadOutcome(false, $"LoTW download failed: {ex.Message}", 0, 0, 0, 0, _clock());
        }
    }

    private sealed record UploadBatch(string Callsign, string? StationLocation, List<Qso> Qsos);

    private sealed record UploadPlan(int TotalCandidates, List<UploadBatch> Batches, string? ErrorMessage = null);

    private async Task<UploadPlan> BuildUploadBatchesAsync(
        LotwUploadRequest request,
        DateTime fromUtc,
        DateTime toUtc,
        List<string> warnings,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var profiles = request.Profiles;
        if (profiles is null || profiles.Count == 0)
        {
            var fallbackCall = AdifMapper.NormalizeCallsign(request.Credentials.Callsign);
            if (fallbackCall is null)
            {
                return new UploadPlan(0, [], "Enter the callsign certificate to sign with.");
            }

            progress?.Report(request.ResubmitAlreadySent
                ? "Collecting QSOs to resubmit to LoTW…"
                : "Collecting QSOs that have not been uploaded…");

            var candidates = await _repository.GetLotwUploadCandidatesAsync(
                fromUtc,
                toUtc,
                stationCallsign: null,
                stationProfileId: null,
                includeAlreadySent: request.ResubmitAlreadySent,
                limit: MaxUploadQsos,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (candidates.Count == 0) return new UploadPlan(0, []);

            return new UploadPlan(
                candidates.Count,
                [new UploadBatch(fallbackCall, request.Credentials.StationLocation, candidates.ToList())]);
        }

        if (request.TargetProfileId.HasValue)
        {
            var target = profiles.FirstOrDefault(p => p.Id == request.TargetProfileId.Value);
            if (target is null)
            {
                return new UploadPlan(0, [], "The selected station profile no longer exists.");
            }

            var targetCall = AdifMapper.NormalizeCallsign(target.Callsign);
            if (targetCall is null)
            {
                return new UploadPlan(0, [], "The selected station profile does not have a valid callsign.");
            }

            if (string.IsNullOrWhiteSpace(target.TqslStationLocation))
            {
                return new UploadPlan(
                    0,
                    [],
                    $"Configure a TQSL station location for {target.DisplayLabel} in Settings before uploading.");
            }

            progress?.Report(request.ResubmitAlreadySent
                ? $"Collecting QSOs for {targetCall} to resubmit to LoTW…"
                : $"Collecting pending QSOs for {targetCall}…");

            var candidates = await _repository.GetLotwUploadCandidatesAsync(
                fromUtc,
                toUtc,
                stationCallsign: targetCall,
                stationProfileId: target.Id,
                includeAlreadySent: request.ResubmitAlreadySent,
                limit: MaxUploadQsos,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (candidates.Count == 0) return new UploadPlan(0, []);

            WarnOutOfDateRange(target, candidates, warnings);
            return new UploadPlan(
                candidates.Count,
                [new UploadBatch(targetCall, target.TqslStationLocation.Trim(), candidates.ToList())]);
        }

        progress?.Report(request.ResubmitAlreadySent
            ? "Collecting QSOs across all station profiles to resubmit…"
            : "Collecting pending QSOs across all station profiles…");

        var allCandidates = await _repository.GetLotwUploadCandidatesAsync(
            fromUtc,
            toUtc,
            stationCallsign: null,
            stationProfileId: null,
            includeAlreadySent: request.ResubmitAlreadySent,
            limit: MaxUploadQsos,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (allCandidates.Count == 0) return new UploadPlan(0, []);

        var batchesByKey = new Dictionary<(string Callsign, string Location), UploadBatch>();
        var skippedUnassigned = 0;
        var skippedByCall = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var skippedMissingLocation = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var outOfRangeByProfile = new Dictionary<long, (StationProfile Profile, int Count)>();

        foreach (var qso in allCandidates)
        {
            var resolved = StationProfileResolver.Resolve(profiles, qso);
            if (resolved is null)
            {
                if (string.IsNullOrWhiteSpace(qso.MyCallsign))
                {
                    skippedUnassigned++;
                }
                else
                {
                    var key = qso.MyCallsign.Trim().ToUpperInvariant();
                    skippedByCall[key] = skippedByCall.GetValueOrDefault(key) + 1;
                }

                continue;
            }

            if (string.IsNullOrWhiteSpace(resolved.TqslStationLocation))
            {
                var label = resolved.DisplayLabel;
                skippedMissingLocation[label] = skippedMissingLocation.GetValueOrDefault(label) + 1;
                continue;
            }

            if (!resolved.CoversDate(qso.QsoDateUtc))
            {
                var count = outOfRangeByProfile.TryGetValue(resolved.Id, out var existing) ? existing.Count : 0;
                outOfRangeByProfile[resolved.Id] = (resolved, count + 1);
            }

            var call = resolved.Callsign.Trim().ToUpperInvariant();
            var location = resolved.TqslStationLocation.Trim();
            var batchKey = (call, location.ToUpperInvariant());
            if (!batchesByKey.TryGetValue(batchKey, out var batch))
            {
                batch = new UploadBatch(call, location, []);
                batchesByKey[batchKey] = batch;
            }

            batch.Qsos.Add(qso);
        }

        if (skippedUnassigned > 0)
        {
            warnings.Add(
                $"Skipped {skippedUnassigned} QSO{(skippedUnassigned == 1 ? string.Empty : "s")} with no station callsign set. " +
                "Assign a station profile in the Logbook before uploading.");
        }

        foreach (var (call, count) in skippedByCall.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            warnings.Add(
                $"Skipped {count} QSO{(count == 1 ? string.Empty : "s")} logged under {call}: no matching station profile is configured in Settings.");
        }

        foreach (var (label, count) in skippedMissingLocation.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            warnings.Add(
                $"Skipped {count} QSO{(count == 1 ? string.Empty : "s")} for {label}: set a TQSL station location in Settings.");
        }

        foreach (var (_, (profile, count)) in outOfRangeByProfile)
        {
            warnings.Add(
                $"{count} QSO{(count == 1 ? string.Empty : "s")} for {profile.DisplayLabel} fall outside its configured active date range ({profile.DateRangeSummary}); TQSL may skip them if outside the callsign certificate range.");
        }

        var orderedBatches = batchesByKey.Values
            .OrderBy(b => b.Callsign, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.StationLocation, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new UploadPlan(allCandidates.Count, orderedBatches);
    }

    private static void WarnOutOfDateRange(StationProfile profile, IReadOnlyCollection<Qso> qsos, List<string> warnings)
    {
        if (!profile.ActiveFromUtc.HasValue && !profile.ActiveToUtc.HasValue) return;
        var outOfRange = qsos.Count(q => !profile.CoversDate(q.QsoDateUtc));
        if (outOfRange > 0)
        {
            warnings.Add(
                $"{outOfRange} QSO{(outOfRange == 1 ? string.Empty : "s")} fall outside {profile.DisplayLabel}'s active date range ({profile.DateRangeSummary}); TQSL may skip them if outside the callsign certificate range.");
        }
    }

    private static DateTime? TryParseLotwTimestampDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTime.TryParseExact(
            value.Trim(),
            ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed.Date
            : null;
    }

    private static string SanitizeFileSegment(string value) =>
        new(value.Where(char.IsLetterOrDigit).ToArray());

    private static string CreateWorkDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "HamLog", "lotw");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteEmptyReport(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) && new FileInfo(path).Length == 0)
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
    }

    private static void TryDeleteDirectoryIfEmpty(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
