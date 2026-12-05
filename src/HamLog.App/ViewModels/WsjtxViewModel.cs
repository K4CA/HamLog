using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Windows;
using HamLog.App.Infrastructure;
using HamLog.Core.Data;
using HamLog.Core.Logging;
using HamLog.Core.Models;
using HamLog.Core.Wsjtx;

namespace HamLog.App.ViewModels;

public sealed record WsjtxLogRow(
    DateTime TimestampUtc,
    string TypeName,
    string Summary,
    string? Detail,
    string? RemoteEndpoint,
    string RawPreview,
    bool IsError)
{
    public string TimeText => TimestampUtc.ToLocalTime().ToString("HH:mm:ss");

    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Detail)) parts.Add(Detail);
            if (!string.IsNullOrWhiteSpace(RemoteEndpoint)) parts.Add($"from {RemoteEndpoint}");
            return string.Join(" · ", parts);
        }
    }

    public string ToolTipText => string.IsNullOrWhiteSpace(RawPreview)
        ? $"{TimestampUtc:yyyy-MM-dd HH:mm:ss} UTC"
        : $"{TimestampUtc:yyyy-MM-dd HH:mm:ss} UTC\nHex: {RawPreview}";
}

public sealed class WsjtxViewModel : ObservableObject
{
    private readonly WsjtxIngestService _service;
    private readonly AppSettings _settings;
    private readonly IAppLogger _logger;
    private readonly AsyncRelayCommand _toggleCommand;
    private readonly AsyncRelayCommand _applyCommand;
    private readonly RelayCommand _clearLogCommand;

    private string _portText = "2237";
    private string _multicast = string.Empty;
    private bool _autoLog = true;
    private bool _autoStart = true;
    private bool _isListening;
    private bool _busy;
    private bool _initializing;
    private string _statusMessage = "WSJT-X listener is stopped.";
    private ActivityLevel _statusLevel = ActivityLevel.Info;
    private long _packetsReceived;
    private string _lastPacketText = "No packets yet";
    private string _currentStatusText = "No WSJT-X status received yet";
    private string _lastQsoText = "No WSJT-X contacts logged yet";

    public WsjtxViewModel(
        WsjtxIngestService service,
        AppSettings settings,
        IAppLogger? logger = null)
    {
        _service = service;
        _settings = settings;
        _logger = logger ?? NullAppLogger.Instance;

        _toggleCommand = new AsyncRelayCommand(ToggleAsync, () => !Busy);
        _applyCommand = new AsyncRelayCommand(ApplyAsync, () => !Busy);
        _clearLogCommand = new RelayCommand(() => Logs.Clear());

        _service.PacketProcessed += OnPacketProcessed;
    }

    public ObservableCollection<WsjtxLogRow> Logs { get; } = [];

    public AsyncRelayCommand ToggleListeningCommand => _toggleCommand;

    public AsyncRelayCommand ApplyCommand => _applyCommand;

    public RelayCommand ClearLogCommand => _clearLogCommand;

    public string PortText
    {
        get => _portText;
        set => SetProperty(ref _portText, value);
    }

    public string Multicast
    {
        get => _multicast;
        set => SetProperty(ref _multicast, value);
    }

    public bool AutoLog
    {
        get => _autoLog;
        set
        {
            if (!SetProperty(ref _autoLog, value)) return;
            _service.AutoLog = value;
            _settings.WsjtxAutoLog = value;
            if (!_initializing) _ = SaveQuietlyAsync();
            OnPropertyChanged(nameof(AutoLogCaption));
        }
    }

    public string AutoLogCaption => AutoLog
        ? "Contacts from WSJT-X are saved automatically."
        : "Contacts are shown but not written to the logbook.";

    public bool AutoStart
    {
        get => _autoStart;
        set
        {
            if (!SetProperty(ref _autoStart, value)) return;
            _settings.WsjtxAutoStart = value;
            if (!_initializing) _ = SaveQuietlyAsync();
        }
    }

    public bool IsListening
    {
        get => _isListening;
        private set
        {
            if (!SetProperty(ref _isListening, value)) return;
            OnPropertyChanged(nameof(ListeningButtonText));
            OnPropertyChanged(nameof(ListenerStateText));
            _toggleCommand.RaiseCanExecuteChanged();
        }
    }

    public string ListeningButtonText => IsListening ? "Stop listening" : "Start listening";

    public string ListenerStateText => IsListening ? "LISTENING" : "STOPPED";

    public bool Busy
    {
        get => _busy;
        private set
        {
            if (!SetProperty(ref _busy, value)) return;
            _toggleCommand.RaiseCanExecuteChanged();
            _applyCommand.RaiseCanExecuteChanged();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public ActivityLevel StatusLevel
    {
        get => _statusLevel;
        private set => SetProperty(ref _statusLevel, value);
    }

    public long PacketsReceived
    {
        get => _packetsReceived;
        private set => SetProperty(ref _packetsReceived, value);
    }

    public string LastPacketText
    {
        get => _lastPacketText;
        private set => SetProperty(ref _lastPacketText, value);
    }

    public string CurrentStatusText
    {
        get => _currentStatusText;
        private set => SetProperty(ref _currentStatusText, value);
    }

    public string LastQsoText
    {
        get => _lastQsoText;
        private set => SetProperty(ref _lastQsoText, value);
    }

    public int Port => int.TryParse(PortText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ? port : 0;

    public event EventHandler<WsjtxLoggedQsoEventArgs>? QsoLogged;

    public Task InitializeAsync()
    {
        _initializing = true;
        try
        {
            PortText = _settings.WsjtxPort.ToString(CultureInfo.InvariantCulture);
            Multicast = _settings.WsjtxMulticast;
            AutoLog = _settings.WsjtxAutoLog;
            AutoStart = _settings.WsjtxAutoStart;
            _service.AutoLog = AutoLog;
            IsListening = _service.IsListening;
        }
        finally
        {
            _initializing = false;
        }

        return Task.CompletedTask;
    }

    public async Task AutoStartAsync()
    {
        if (!AutoStart || IsListening) return;
        await StartAsync().ConfigureAwait(true);
    }

    private async Task ToggleAsync()
    {
        if (IsListening) await StopAsync().ConfigureAwait(true);
        else await StartAsync().ConfigureAwait(true);
    }

    private async Task StartAsync()
    {
        if (IsListening || Busy) return;

        if (!TryValidateSettings(out var port, out var multicast, out var error))
        {
            StatusLevel = ActivityLevel.Error;
            StatusMessage = error;
            return;
        }

        Busy = true;
        StatusLevel = ActivityLevel.Info;
        StatusMessage = "Starting the WSJT-X UDP listener…";

        try
        {
            await _service.StartAsync(port, multicast).ConfigureAwait(true);
            IsListening = true;
            _settings.WsjtxPort = port;
            _settings.WsjtxMulticast = multicast;
            await _settings.SaveAsync().ConfigureAwait(true);
            StatusLevel = ActivityLevel.Success;
            StatusMessage = $"Listening on UDP {_service.LocalPort} · waiting for WSJT-X packets.";
        }
        catch (Exception ex)
        {
            _logger.Error("Could not start the WSJT-X listener.", ex);
            IsListening = false;
            StatusLevel = ActivityLevel.Error;
            StatusMessage = $"Could not listen on UDP {port}: {ex.Message}";
            AddSystemLog("UDP", "Listener failed to start", ex.Message);
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task StopAsync()
    {
        if (Busy) return;

        Busy = true;
        try
        {
            await _service.StopAsync().ConfigureAwait(true);
            IsListening = false;
            StatusLevel = ActivityLevel.Info;
            StatusMessage = "WSJT-X listener stopped.";
        }
        catch (Exception ex)
        {
            _logger.Error("Could not stop the WSJT-X listener.", ex);
            StatusLevel = ActivityLevel.Error;
            StatusMessage = $"Could not stop the listener: {ex.Message}";
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task ApplyAsync()
    {
        if (Busy) return;

        if (!TryValidateSettings(out var port, out var multicast, out var error))
        {
            StatusLevel = ActivityLevel.Error;
            StatusMessage = error;
            return;
        }

        var restart = IsListening;
        Busy = true;
        try
        {
            _settings.WsjtxPort = port;
            _settings.WsjtxMulticast = multicast;
            await _settings.SaveAsync().ConfigureAwait(true);

            if (restart)
            {
                await _service.StopAsync().ConfigureAwait(true);
                IsListening = false;
                await _service.StartAsync(port, multicast).ConfigureAwait(true);
                IsListening = true;
                StatusLevel = ActivityLevel.Success;
                StatusMessage = $"Listener restarted on UDP {_service.LocalPort}.";
            }
            else
            {
                StatusLevel = ActivityLevel.Success;
                StatusMessage = "WSJT-X settings saved.";
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Could not apply WSJT-X settings.", ex);
            IsListening = _service.IsListening;
            StatusLevel = ActivityLevel.Error;
            StatusMessage = $"Could not apply the settings: {ex.Message}";
        }
        finally
        {
            Busy = false;
        }
    }

    private bool TryValidateSettings(out int port, out string multicast, out string error)
    {
        multicast = Multicast.Trim();
        error = string.Empty;

        if (!int.TryParse(PortText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out port) ||
            port is < 1 or > 65535)
        {
            error = "UDP port must be a number between 1 and 65535.";
            return false;
        }

        if (multicast.Length > 0)
        {
            if (!IPAddress.TryParse(multicast, out var address))
            {
                error = "Multicast group must be a valid IPv4 multicast address such as 224.0.0.1.";
                return false;
            }

            var first = address.GetAddressBytes()[0];
            if (first is < 224 or > 239)
            {
                error = "Multicast group must be in the 224.0.0.0 – 239.255.255.255 range.";
                return false;
            }

            multicast = address.ToString();
        }

        return true;
    }

    private void OnPacketProcessed(object? sender, WsjtxPacketEvent packetEvent)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => HandlePacket(packetEvent)));
            return;
        }

        HandlePacket(packetEvent);
    }

    private void HandlePacket(WsjtxPacketEvent packetEvent)
    {
        PacketsReceived++;
        LastPacketText = $"{packetEvent.TypeName} · {packetEvent.TimestampUtc.ToLocalTime():HH:mm:ss}";

        if (packetEvent.TypeName == "Status")
        {
            CurrentStatusText = packetEvent.Summary.Replace("Status · ", string.Empty, StringComparison.Ordinal);
        }

        if (packetEvent.IsError)
        {
            StatusLevel = ActivityLevel.Warning;
            StatusMessage = packetEvent.Detail ?? packetEvent.Summary;
        }

        Logs.Insert(0, new WsjtxLogRow(
            packetEvent.TimestampUtc,
            packetEvent.TypeName,
            packetEvent.Summary,
            packetEvent.Detail,
            packetEvent.RemoteEndpoint,
            packetEvent.RawPreview,
            packetEvent.IsError));

        while (Logs.Count > 400) Logs.RemoveAt(Logs.Count - 1);

        if (packetEvent.LoggedQso is { } qso)
        {
            LastQsoText = $"{qso.Callsign} · {qso.Band} {qso.Mode} · {qso.QsoDateUtc:HH:mm:ss} UTC";
            if (packetEvent.IsNewQso)
            {
                StatusLevel = ActivityLevel.Success;
                StatusMessage = $"Logged {qso.Callsign} · {qso.Band} {qso.Mode} from WSJT-X.";
                QsoLogged?.Invoke(this, new WsjtxLoggedQsoEventArgs(qso, true));
            }
            else if (packetEvent.QsoMerged)
            {
                StatusLevel = ActivityLevel.Success;
                StatusMessage = $"Merged the duplicate WSJT-X message for {qso.Callsign}; QSO time corrected.";
                QsoLogged?.Invoke(this, new WsjtxLoggedQsoEventArgs(qso, false));
            }
        }
    }

    private void AddSystemLog(string type, string summary, string detail)
    {
        Logs.Insert(0, new WsjtxLogRow(DateTime.UtcNow, type, summary, detail, null, string.Empty, true));
        while (Logs.Count > 400) Logs.RemoveAt(Logs.Count - 1);
    }

    private async Task SaveQuietlyAsync()
    {
        try
        {
            _settings.WsjtxAutoLog = AutoLog;
            _settings.WsjtxAutoStart = AutoStart;
            await _settings.SaveAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Could not save WSJT-X settings: {ex.Message}");
        }
    }
}
