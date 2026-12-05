using System.Net;
using System.Net.Sockets;

namespace HamLog.Core.Wsjtx;

/// <summary>Listens for WSJT-X UDP broadcasts, unicast or multicast, on a local port.</summary>
public sealed class WsjtxListener : IAsyncDisposable
{
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;
    private volatile bool _running;

    public int RequestedPort { get; private set; }

    public int LocalPort { get; private set; }

    public string? MulticastGroup { get; private set; }

    public bool IsListening => _running && _receiveTask is { IsCompleted: false };

    public event EventHandler<WsjtxDatagram>? DatagramReceived;

    public event EventHandler<Exception>? Faulted;

    public Task StartAsync(int port, string? multicastGroup = null, CancellationToken cancellationToken = default)
    {
        if (IsListening) throw new InvalidOperationException("The WSJT-X listener is already running.");
        if (port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));

        UdpClient? udp = null;
        try
        {
            udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));

            if (!string.IsNullOrWhiteSpace(multicastGroup))
            {
                if (!IPAddress.TryParse(multicastGroup.Trim(), out var group) || !IsMulticast(group))
                {
                    throw new ArgumentException($"'{multicastGroup}' is not a valid IPv4 multicast address.", nameof(multicastGroup));
                }

                udp.JoinMulticastGroup(group);
                MulticastGroup = group.ToString();
            }
            else
            {
                MulticastGroup = null;
            }

            RequestedPort = port;
            LocalPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
            _udp = udp;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _running = true;
            _receiveTask = ReceiveLoopAsync(udp, _cts.Token);
            return Task.CompletedTask;
        }
        catch
        {
            udp?.Dispose();
            throw;
        }
    }

    public async Task StopAsync()
    {
        _running = false;

        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            _udp?.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        var task = _receiveTask;
        _receiveTask = null;
        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _cts?.Dispose();
        _cts = null;
        _udp = null;
    }

    private async Task ReceiveLoopAsync(UdpClient udp, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var result = await udp.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (result.Buffer.Length == 0) continue;

                var datagram = new WsjtxDatagram(
                    DateTime.UtcNow,
                    result.RemoteEndPoint.ToString(),
                    result.Buffer);

                try
                {
                    DatagramReceived?.Invoke(this, datagram);
                }
                catch (Exception ex)
                {
                    Faulted?.Invoke(this, ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SocketException ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                _running = false;
                Faulted?.Invoke(this, ex);
            }
        }
        finally
        {
            _running = false;
        }
    }

    private static bool IsMulticast(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] is >= 224 and <= 239;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }
}
