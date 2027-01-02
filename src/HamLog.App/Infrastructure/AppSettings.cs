using System.Globalization;
using HamLog.Core.Data;
using HamLog.Core.Models;

namespace HamLog.App.Infrastructure;

/// <summary>Typed application settings persisted in the SQLite settings table.</summary>
public sealed class AppSettings
{
    private readonly SettingsRepository _store;
    private readonly ISecretProtector _protector;

    private AppSettings(SettingsRepository store, ISecretProtector protector)
    {
        _store = store;
        _protector = protector;
    }

    public string StationCallsign { get; set; } = string.Empty;

    public string StationOperator { get; set; } = string.Empty;

    public string StationGrid { get; set; } = string.Empty;

    public string LotwUsername { get; set; } = string.Empty;

    public string LotwPassword { get; set; } = string.Empty;

    public string LotwCallsign { get; set; } = string.Empty;

    public bool RememberLotwPassword { get; set; } = true;

    public string LotwStationLocation { get; set; } = string.Empty;

    public string TqslPath { get; set; } = string.Empty;

    public bool LotwImportUnmatched { get; set; }

    /// <summary>When on, traffic with LoTW is appended to LOTWData.txt beside the executable.</summary>
    public bool LotwDebug { get; set; }

    public DateTime? LastLotwUploadUtc { get; set; }

    public DateTime? LastLotwDownloadUtc { get; set; }

    public int LogDisplayLimit { get; private set; }

    public async Task SaveLogDisplayLimitAsync(int limit)
    {
        await SetAsync("log.displayLimit", limit.ToString(CultureInfo.InvariantCulture), CancellationToken.None);
        LogDisplayLimit = limit;
    }

    public int WsjtxPort { get; set; } = 2237;

    public string WsjtxMulticast { get; set; } = string.Empty;

    public bool WsjtxAutoLog { get; set; } = true;

    public bool WsjtxAutoStart { get; set; } = true;

    public int LotwUploadPeriodDays { get; set; } = 30;

    public int LotwDownloadPeriodDays { get; set; } = 30;

    public string DatabasePath { get; set; } = string.Empty;

    public long? ActiveStationProfileId { get; set; }

    public void ApplyActiveProfile(StationProfile? profile)
    {
        if (profile is null)
        {
            ActiveStationProfileId = null;
            return;
        }

        ActiveStationProfileId = profile.Id > 0 ? profile.Id : null;
        StationCallsign = profile.Callsign;
        StationOperator = profile.EffectiveOperator;
        StationGrid = profile.GridSquare ?? string.Empty;
        LotwCallsign = profile.Callsign;
        LotwStationLocation = profile.TqslStationLocation ?? string.Empty;
    }

    public QsoDefaults ToQsoDefaults() => new(
        NullIfEmpty(StationCallsign)?.ToUpperInvariant(),
        NullIfEmpty(StationGrid)?.ToUpperInvariant(),
        NullIfEmpty(StationOperator)?.ToUpperInvariant(),
        ActiveStationProfileId);

    public static async Task<AppSettings> LoadAsync(
        SettingsRepository store,
        ISecretProtector protector,
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        var settings = new AppSettings(store, protector)
        {
            DatabasePath = databasePath,
        };
        await settings.ReloadAsync(cancellationToken).ConfigureAwait(false);
        return settings;
    }

    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        var values = await _store.GetAllAsync(cancellationToken).ConfigureAwait(false);
        StationCallsign = Get(values, "station.callsign");
        StationOperator = Get(values, "station.operator");
        StationGrid = Get(values, "station.grid");
        LotwUsername = Get(values, "lotw.username");
        LotwCallsign = Get(values, "lotw.callsign");
        RememberLotwPassword = GetBool(values, "lotw.remember", true);
        LotwStationLocation = Get(values, "lotw.location");
        TqslPath = Get(values, "lotw.tqslPath");
        LotwImportUnmatched = GetBool(values, "lotw.importUnmatched", false);
        LotwDebug = GetBool(values, "lotw.debug", false);
        LogDisplayLimit = GetInt(values, "log.displayLimit", 0);
        WsjtxPort = GetInt(values, "wsjtx.port", 2237);
        WsjtxMulticast = Get(values, "wsjtx.multicast");
        WsjtxAutoLog = GetBool(values, "wsjtx.autoLog", true);
        WsjtxAutoStart = GetBool(values, "wsjtx.autoStart", true);
        LotwUploadPeriodDays = GetInt(values, "lotw.uploadPeriod", 30);
        LotwDownloadPeriodDays = GetInt(values, "lotw.downloadPeriod", 30);
        LastLotwUploadUtc = GetDate(values, "lotw.lastUpload");
        LastLotwDownloadUtc = GetDate(values, "lotw.lastDownload");
        LotwPassword = RememberLotwPassword ? _protector.Unprotect(Get(values, "lotw.password")) : string.Empty;
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        StationCallsign = StationCallsign.Trim().ToUpperInvariant();
        StationOperator = StationOperator.Trim().ToUpperInvariant();
        StationGrid = StationGrid.Trim().ToUpperInvariant();
        LotwUsername = LotwUsername.Trim();
        LotwCallsign = LotwCallsign.Trim().ToUpperInvariant();
        LotwStationLocation = LotwStationLocation.Trim();
        TqslPath = TqslPath.Trim();
        WsjtxMulticast = WsjtxMulticast.Trim();

        await SetAsync("station.callsign", StationCallsign, cancellationToken).ConfigureAwait(false);
        await SetAsync("station.operator", StationOperator, cancellationToken).ConfigureAwait(false);
        await SetAsync("station.grid", StationGrid, cancellationToken).ConfigureAwait(false);
        await SetAsync("lotw.username", LotwUsername, cancellationToken).ConfigureAwait(false);
        await SetAsync("lotw.callsign", LotwCallsign, cancellationToken).ConfigureAwait(false);
        await SetAsync("lotw.remember", RememberLotwPassword ? "1" : "0", cancellationToken).ConfigureAwait(false);
        await SetAsync(
            "lotw.password",
            RememberLotwPassword && !string.IsNullOrEmpty(LotwPassword) ? _protector.Protect(LotwPassword) : null,
            cancellationToken).ConfigureAwait(false);
        await SetAsync("lotw.location", LotwStationLocation, cancellationToken).ConfigureAwait(false);
        await SetAsync("lotw.tqslPath", TqslPath, cancellationToken).ConfigureAwait(false);
        await SetAsync("lotw.importUnmatched", LotwImportUnmatched ? "1" : "0", cancellationToken).ConfigureAwait(false);
        await SetAsync("lotw.lastUpload", LastLotwUploadUtc?.ToString("O", CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        await SetAsync("lotw.lastDownload", LastLotwDownloadUtc?.ToString("O", CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        await SetAsync("wsjtx.port", WsjtxPort.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        await SetAsync("wsjtx.multicast", WsjtxMulticast, cancellationToken).ConfigureAwait(false);
        await SetAsync("wsjtx.autoLog", WsjtxAutoLog ? "1" : "0", cancellationToken).ConfigureAwait(false);
        await SetAsync("wsjtx.autoStart", WsjtxAutoStart ? "1" : "0", cancellationToken).ConfigureAwait(false);
        await SetAsync("lotw.uploadPeriod", LotwUploadPeriodDays.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        await SetAsync("lotw.downloadPeriod", LotwDownloadPeriodDays.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Saves only the LOTW Debug switch, so flipping it leaves other settings untouched.</summary>
    public Task SaveLotwDebugAsync(CancellationToken cancellationToken = default) =>
        SetAsync("lotw.debug", LotwDebug ? "1" : "0", cancellationToken);

    private Task SetAsync(string key, string? value, CancellationToken cancellationToken) =>
        _store.SetAsync(key, value, cancellationToken);

    private static string Get(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : string.Empty;

    private static bool GetBool(IReadOnlyDictionary<string, string> values, string key, bool fallback) =>
        values.TryGetValue(key, out var value) ? value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase) : fallback;

    private static int GetInt(IReadOnlyDictionary<string, string> values, string key, int fallback) =>
        values.TryGetValue(key, out var value) && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;

    private static DateTime? GetDate(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) &&
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed.ToUniversalTime()
            : null;

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
