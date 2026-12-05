using HamLog.Core.Data;
using HamLog.Core.Logging;
using HamLog.Core.Models;

namespace HamLog.Core.Adif;

public sealed class AdifImportService
{
    private readonly ILogbookRepository _repository;
    private readonly IAppLogger _logger;
    private readonly IStationProfileRepository? _profiles;

    public AdifImportService(
        ILogbookRepository repository,
        IAppLogger? logger = null,
        IStationProfileRepository? profiles = null)
    {
        _repository = repository;
        _logger = logger ?? NullAppLogger.Instance;
        _profiles = profiles;
    }

    public async Task<AdifImportResult> ImportFileAsync(
        string path,
        QsoDefaults defaults,
        bool skipDuplicates = true,
        CancellationToken cancellationToken = default)
    {
        var document = AdifReader.ReadFile(path);
        var warnings = new List<string>(document.Warnings);
        var qsos = new List<Qso>(document.Records.Count);
        var configuredProfiles = _profiles is not null
            ? await _profiles.GetAllAsync(cancellationToken).ConfigureAwait(false)
            : [];

        foreach (var record in document.Records)
        {
            var qso = AdifMapper.ToQso(record, defaults, QsoSource.Adif, warnings);
            if (qso is not null)
            {
                if (qso.StationProfileId is null && configuredProfiles.Count > 0)
                {
                    var resolved = StationProfileResolver.Resolve(configuredProfiles, qso);
                    if (resolved is not null)
                    {
                        qso.StationProfileId = resolved.Id;
                        qso.MyGridSquare ??= resolved.GridSquare;
                    }
                }

                qsos.Add(qso);
            }
        }

        var imported = await _repository.AddRangeAsync(qsos, skipDuplicates, cancellationToken).ConfigureAwait(false);
        var result = new AdifImportResult(
            document.Records.Count,
            imported,
            Math.Max(0, qsos.Count - imported),
            document.Records.Count - qsos.Count,
            warnings.Take(50).ToArray());

        _logger.Info(
            $"ADIF import '{path}': {result.TotalRecords} records, {result.Imported} imported, " +
            $"{result.Skipped} duplicates, {result.Invalid} invalid.");

        return result;
    }

    /// <summary>Exports contacts to an ADIF file and returns the number written.</summary>
    public static async Task<int> ExportFileAsync(
        string path,
        IReadOnlyCollection<Qso> qsos,
        CancellationToken cancellationToken = default)
    {
        await AdifWriter.WriteFileAsync(path, qsos, cancellationToken: cancellationToken).ConfigureAwait(false);
        return qsos.Count;
    }
}
