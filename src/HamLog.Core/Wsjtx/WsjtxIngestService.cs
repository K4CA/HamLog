using System.Threading.Channels;
using HamLog.Core.Data;
using HamLog.Core.Logging;
using HamLog.Core.Models;

namespace HamLog.Core.Wsjtx;

public sealed record WsjtxPacketEvent(
    DateTime TimestampUtc,
    string TypeName,
    string Summary,
    string? Detail,
    string? RemoteEndpoint,
    string RawPreview,
    bool IsError,
    Qso? LoggedQso = null,
    bool IsNewQso = false,
    bool QsoMerged = false);

public sealed class WsjtxLoggedQsoEventArgs : EventArgs
{
    public WsjtxLoggedQsoEventArgs(Qso qso, bool isNew)
    {
        Qso = qso;
        IsNew = isNew;
    }

    public Qso Qso { get; }

    public bool IsNew { get; }
}

/// <summary>
/// Owns the UDP listener, decodes WSJT-X packets, writes logged contacts to the repository and
/// raises a stream of events for the live packet monitor.
/// </summary>
public sealed class WsjtxIngestService : IAsyncDisposable
{
    private readonly ILogbookRepository _repository;
    private readonly IAppLogger _logger;
    private readonly Func<QsoDefaults> _defaults;
    private readonly IStationProfileRepository? _profiles;
    private readonly WsjtxListener _listener;
    private Channel<WsjtxDatagram>? _queue;
    private CancellationTokenSource? _workerCts;
    private Task? _worker;
    private bool _disposed;

    public WsjtxIngestService(
        ILogbookRepository repository,
        IAppLogger? logger = null,
        Func<QsoDefaults>? defaults = null,
        WsjtxListener? listener = null,
        IStationProfileRepository? profiles = null)
    {
        _repository = repository;
        _logger = logger ?? NullAppLogger.Instance;
        _defaults = defaults ?? (() => new QsoDefaults());
        _profiles = profiles;
        _listener = listener ?? new WsjtxListener();
        _listener.DatagramReceived += OnDatagramReceived;
        _listener.Faulted += OnListenerFaulted;
    }

    public bool AutoLog { get; set; } = true;

    public bool IsListening => _listener.IsListening;

    public int LocalPort => _listener.LocalPort;

    public event EventHandler<WsjtxPacketEvent>? PacketProcessed;

    public event EventHandler<WsjtxLoggedQsoEventArgs>? QsoLogged;

    public async Task StartAsync(
        int port,
        string? multicastGroup = null,
        CancellationToken cancellationToken = default)
    {
        if (_worker is not null) await StopAsync().ConfigureAwait(false);

        _queue = Channel.CreateUnbounded<WsjtxDatagram>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });

        _workerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var reader = _queue.Reader;
        var token = _workerCts.Token;
        _worker = Task.Run(() => ProcessLoopAsync(reader, token), CancellationToken.None);

        try
        {
            await _listener.StartAsync(port, multicastGroup, cancellationToken).ConfigureAwait(false);
            _logger.Info($"WSJT-X UDP listener started on port {_listener.LocalPort}" +
                         (string.IsNullOrWhiteSpace(multicastGroup) ? "." : $" (multicast {multicastGroup})."));
        }
        catch
        {
            _queue.Writer.TryComplete();
            _workerCts.Cancel();
            try
            {
                await _worker.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            ResetWorker();
            throw;
        }
    }

    public async Task StopAsync()
    {
        await _listener.StopAsync().ConfigureAwait(false);
        _queue?.Writer.TryComplete();

        var worker = _worker;
        if (worker is not null)
        {
            try
            {
                await worker.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        ResetWorker();
        _logger.Info("WSJT-X UDP listener stopped.");
    }

    private async Task ProcessLoopAsync(ChannelReader<WsjtxDatagram> reader, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var datagram in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await ProcessDatagramAsync(datagram, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ProcessDatagramAsync(WsjtxDatagram datagram, CancellationToken cancellationToken)
    {
        var rawPreview = Convert.ToHexString(datagram.Data.AsSpan(0, Math.Min(datagram.Data.Length, 48)));

        if (!WsjtxPacketParser.TryParse(datagram.Data, out var message, out var error) || message is null)
        {
            _logger.Warn($"Ignored UDP packet from {datagram.RemoteEndpoint}: {error}");
            Publish(new WsjtxPacketEvent(
                datagram.ReceivedUtc,
                "Invalid",
                "Unrecognised UDP packet",
                error,
                datagram.RemoteEndpoint,
                rawPreview,
                true));
            return;
        }

        try
        {
            switch (message)
            {
                case WsjtxQsoLogged qsoLogged:
                    await HandleQsoLoggedAsync(qsoLogged, datagram, rawPreview, cancellationToken).ConfigureAwait(false);
                    break;

                case WsjtxLoggedAdif loggedAdif:
                    await HandleLoggedAdifAsync(loggedAdif, datagram, rawPreview, cancellationToken).ConfigureAwait(false);
                    break;

                case WsjtxStatus status:
                    Publish(new WsjtxPacketEvent(
                        datagram.ReceivedUtc,
                        "Status",
                        WsjtxSummary.Describe(status),
                        $"Instance: {status.Id} · TX mode: {status.TxMode} · report: {status.Report}",
                        datagram.RemoteEndpoint,
                        rawPreview,
                        false));
                    break;

                default:
                    Publish(new WsjtxPacketEvent(
                        datagram.ReceivedUtc,
                        message.Type.ToString(),
                        WsjtxSummary.Describe(message),
                        $"Instance: {message.Id} · schema {message.Schema}",
                        datagram.RemoteEndpoint,
                        rawPreview,
                        false));
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to process a WSJT-X UDP packet.", ex);
            Publish(new WsjtxPacketEvent(
                datagram.ReceivedUtc,
                message.Type.ToString(),
                "Could not process packet",
                ex.Message,
                datagram.RemoteEndpoint,
                rawPreview,
                true));
        }
    }

    private async Task HandleQsoLoggedAsync(
        WsjtxQsoLogged message,
        WsjtxDatagram datagram,
        string rawPreview,
        CancellationToken cancellationToken)
    {
        var qso = WsjtxQsoMapper.ToQso(message, _defaults());
        var summary = $"QSO logged · {qso.Callsign} · {DescribeQso(qso)}";

        if (!AutoLog)
        {
            Publish(new WsjtxPacketEvent(
                datagram.ReceivedUtc,
                "QSO_LOGGED",
                summary,
                "Auto-logging is switched off; the contact was not saved.",
                datagram.RemoteEndpoint,
                rawPreview,
                false,
                qso,
                false));
            return;
        }

        var save = await SaveWsjtxQsoAsync(qso, cancellationToken).ConfigureAwait(false);
        var savedQso = save.Qso ?? qso;

        var detail = save.IsNew
            ? $"Saved to the logbook · ID {savedQso.Id} · {DescribeQso(savedQso)}"
            : save.Merged
                ? "Merged with the LOGGED_ADIF message; QSO time corrected to the start time."
                : "Already in the logbook; duplicate ignored.";

        Publish(new WsjtxPacketEvent(
            datagram.ReceivedUtc,
            "QSO_LOGGED",
            summary,
            detail,
            datagram.RemoteEndpoint,
            rawPreview,
            false,
            savedQso,
            save.IsNew,
            save.Merged));

        if (save.IsNew)
        {
            _logger.Info($"WSJT-X QSO logged: {savedQso.Callsign} {savedQso.Band} {savedQso.Mode} {savedQso.QsoDateUtc:u}");
            QsoLogged?.Invoke(this, new WsjtxLoggedQsoEventArgs(savedQso, true));
        }
        else if (save.Merged)
        {
            _logger.Info($"WSJT-X duplicate message merged into QSO #{savedQso.Id} ({savedQso.Callsign}).");
        }
    }

    private async Task HandleLoggedAdifAsync(
        WsjtxLoggedAdif message,
        WsjtxDatagram datagram,
        string rawPreview,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var qsos = WsjtxQsoMapper.FromLoggedAdif(message.Adif, _defaults(), warnings);
        if (qsos.Count == 0)
        {
            Publish(new WsjtxPacketEvent(
                datagram.ReceivedUtc,
                "LOGGED_ADIF",
                "Logged ADIF record",
                warnings.Count > 0 ? string.Join(" ", warnings.Take(3)) : "No usable QSO record in the ADIF payload.",
                datagram.RemoteEndpoint,
                rawPreview,
                true));
            return;
        }

        var added = 0;
        var merged = 0;
        Qso? firstChanged = null;

        foreach (var qso in qsos)
        {
            if (!AutoLog) continue;

            var save = await SaveWsjtxQsoAsync(qso, cancellationToken).ConfigureAwait(false);
            if (save.IsNew)
            {
                added++;
                firstChanged ??= save.Qso;
                QsoLogged?.Invoke(this, new WsjtxLoggedQsoEventArgs(save.Qso!, true));
            }
            else if (save.Merged)
            {
                merged++;
                firstChanged ??= save.Qso;
            }
            else
            {
                firstChanged ??= save.Qso;
            }
        }

        var summary = qsos.Count == 1
            ? $"Logged ADIF · {qsos[0].Callsign} · {DescribeQso(qsos[0])}"
            : $"Logged ADIF · {qsos.Count} records";

        var ignored = qsos.Count - added - merged;
        var detail = AutoLog
            ? $"{added} saved · {merged} merged · {ignored} duplicate{(ignored == 1 ? string.Empty : "s")} ignored"
            : "Auto-logging is switched off; the contact was not saved.";

        if (warnings.Count > 0) detail += $" · {warnings.Count} warning{(warnings.Count == 1 ? string.Empty : "s")}";
        if (added == 0 && merged == 0 && !AutoLog) firstChanged = qsos[0];

        Publish(new WsjtxPacketEvent(
            datagram.ReceivedUtc,
            "LOGGED_ADIF",
            summary,
            detail,
            datagram.RemoteEndpoint,
            rawPreview,
            false,
            firstChanged,
            added > 0,
            merged > 0));
    }

    private async Task<WsjtxSaveOutcome> SaveWsjtxQsoAsync(Qso qso, CancellationToken cancellationToken)
    {
        if (qso.StationProfileId is null && _profiles is not null)
        {
            var profiles = await _profiles.GetAllAsync(cancellationToken).ConfigureAwait(false);
            var resolved = StationProfileResolver.Resolve(profiles, qso);
            if (resolved is not null)
            {
                qso.StationProfileId = resolved.Id;
                qso.MyGridSquare ??= resolved.GridSquare;
            }
        }

        var duplicate = await _repository.FindRecentWsjtxDuplicateAsync(
            qso,
            TimeSpan.FromMinutes(5),
            TimeSpan.FromMinutes(2),
            cancellationToken).ConfigureAwait(false);

        if (duplicate is not null)
        {
            var mergedQso = await _repository.MergeWsjtxDuplicateAsync(
                duplicate.Id,
                qso,
                cancellationToken).ConfigureAwait(false);

            if (mergedQso is not null)
            {
                return new WsjtxSaveOutcome(mergedQso, false, true);
            }
        }

        var id = await _repository.AddAsync(qso, skipDuplicates: true, cancellationToken).ConfigureAwait(false);
        if (id > 0) qso.Id = id;
        return new WsjtxSaveOutcome(qso, id > 0, false);
    }

    private sealed record WsjtxSaveOutcome(Qso? Qso, bool IsNew, bool Merged);

    private static string DescribeQso(Qso qso)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(qso.Band)) parts.Add(qso.Band);
        if (!string.IsNullOrWhiteSpace(qso.Mode)) parts.Add(qso.Mode);
        return string.Join(' ', parts);
    }

    private void Publish(WsjtxPacketEvent packetEvent)
    {
        try
        {
            PacketProcessed?.Invoke(this, packetEvent);
        }
        catch (Exception ex)
        {
            _logger.Error("A WSJT-X packet event handler failed.", ex);
        }
    }

    private void OnDatagramReceived(object? sender, WsjtxDatagram datagram) =>
        _queue?.Writer.TryWrite(datagram);

    private void OnListenerFaulted(object? sender, Exception exception)
    {
        _logger.Error("WSJT-X UDP listener faulted.", exception);
        Publish(new WsjtxPacketEvent(
            DateTime.UtcNow,
            "UDP",
            "WSJT-X listener fault",
            exception.Message,
            null,
            string.Empty,
            true));
    }

    private void ResetWorker()
    {
        _worker = null;
        _workerCts?.Dispose();
        _workerCts = null;
        _queue = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        _listener.DatagramReceived -= OnDatagramReceived;
        _listener.Faulted -= OnListenerFaulted;

        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Error while stopping the WSJT-X listener: {ex.Message}");
        }

        await _listener.DisposeAsync().ConfigureAwait(false);
    }
}
