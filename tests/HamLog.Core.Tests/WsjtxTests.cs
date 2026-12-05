using System.Net;
using System.Net.Sockets;
using System.Text;
using HamLog.Core.Models;
using HamLog.Core.Wsjtx;

namespace HamLog.Core.Tests;

internal static class WsjtxPacketBuilder
{
    public static byte[] QsoLogged(
        DateTime timeOffUtc,
        string dxCall = "K1ABC",
        string dxGrid = "FN42",
        ulong txFrequency = 14_074_000,
        string mode = "FT8",
        bool includeTimeSpec = false)
    {
        using var stream = new MemoryStream();
        WriteUInt32(stream, 0xADBCCBDA);
        WriteUInt32(stream, 2);
        WriteUInt32(stream, (uint)WsjtxMessageType.QsoLogged);
        WriteString(stream, "WSJT-X");

        var julianDay = 2_440_588L + (long)(timeOffUtc.Date - DateTime.UnixEpoch.Date).TotalDays;
        var milliseconds = (uint)timeOffUtc.TimeOfDay.TotalMilliseconds;
        WriteInt64(stream, julianDay);
        WriteUInt32(stream, milliseconds);
        if (includeTimeSpec) stream.WriteByte(1); // Qt::UTC

        WriteString(stream, dxCall);
        WriteString(stream, dxGrid);
        WriteUInt64(stream, txFrequency);
        WriteString(stream, mode);
        WriteString(stream, "-10");
        WriteString(stream, "-08");
        WriteString(stream, "50");
        WriteString(stream, "Test comment");
        WriteString(stream, "JÃ¶rg");
        WriteString(stream, "W1AW");
        WriteString(stream, "W1AW");
        WriteString(stream, "FN31");
        WriteString(stream, string.Empty);
        WriteString(stream, string.Empty);

        return stream.ToArray();
    }

    public static byte[] LoggedAdif(string adif)
    {
        using var stream = new MemoryStream();
        WriteUInt32(stream, 0xADBCCBDA);
        WriteUInt32(stream, 3);
        WriteUInt32(stream, (uint)WsjtxMessageType.LoggedAdif);
        WriteString(stream, "WSJT-X");
        var bytes = Encoding.UTF8.GetBytes(adif);
        WriteUInt32(stream, (uint)bytes.Length);
        stream.Write(bytes);
        return stream.ToArray();
    }

    public static byte[] Status(ulong dialFrequency, string mode, string dxCall)
    {
        using var stream = new MemoryStream();
        WriteUInt32(stream, 0xADBCCBDA);
        WriteUInt32(stream, 2);
        WriteUInt32(stream, (uint)WsjtxMessageType.Status);
        WriteString(stream, "WSJT-X");
        WriteUInt64(stream, dialFrequency);
        WriteString(stream, mode);
        WriteString(stream, dxCall);
        WriteString(stream, "-12");
        WriteString(stream, mode);
        stream.WriteByte(0);
        stream.WriteByte(1);
        stream.WriteByte(0);
        return stream.ToArray();
    }

    private static void WriteString(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteUInt32(stream, (uint)bytes.Length);
        stream.Write(bytes);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static void WriteUInt64(Stream stream, ulong value)
    {
        WriteUInt32(stream, (uint)(value >> 32));
        WriteUInt32(stream, (uint)value);
    }

    private static void WriteInt64(Stream stream, long value) => WriteUInt64(stream, (ulong)value);
}

public class WsjtxTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParsesQsoLoggedPacketWithBothQtDateTimeLayouts(bool includeTimeSpec)
    {
        var time = new DateTime(2026, 6, 1, 18, 30, 15, DateTimeKind.Utc);
        var packet = WsjtxPacketBuilder.QsoLogged(time, includeTimeSpec: includeTimeSpec);

        var ok = WsjtxPacketParser.TryParse(packet, out var message, out var error);

        Assert.True(ok, error);
        var qso = Assert.IsType<WsjtxQsoLogged>(message);
        Assert.Equal("WSJT-X", qso.Id);
        Assert.Equal("K1ABC", qso.DxCall);
        Assert.Equal("FN42", qso.DxGrid);
        Assert.Equal("FT8", qso.Mode);
        Assert.Equal(14_074_000UL, qso.TxFrequencyHz);
        Assert.Equal("-10", qso.ReportSent);
        Assert.Equal("-08", qso.ReportReceived);
        Assert.Equal("50", qso.TxPower);
        Assert.Equal("W1AW", qso.MyCall);
        Assert.Equal("FN31", qso.MyGrid);
        Assert.Equal(time, qso.TimeOffUtc);
    }

    [Fact]
    public void ParsesLoggedAdifPacket()
    {
        const string adif = "<CALL:5>K1ABC<QSO_DATE:8>20260601<TIME_ON:6>183015<BAND:3>20m<MODE:3>FT8<EOR>";
        var packet = WsjtxPacketBuilder.LoggedAdif(adif);

        var ok = WsjtxPacketParser.TryParse(packet, out var message, out var error);

        Assert.True(ok, error);
        var logged = Assert.IsType<WsjtxLoggedAdif>(message);
        Assert.Equal(adif, logged.Adif);

        var qsos = WsjtxQsoMapper.FromLoggedAdif(logged.Adif, new QsoDefaults("W1AW", "FN31", "W1AW"), []);
        var qso = Assert.Single(qsos);
        Assert.Equal("K1ABC", qso.Callsign);
        Assert.Equal("20m", qso.Band);
        Assert.Equal("FT8", qso.Mode);
        Assert.Equal(QsoSource.Wsjtx, qso.Source);
    }

    [Fact]
    public void ParsesStatusPacket()
    {
        var packet = WsjtxPacketBuilder.Status(14_074_000, "FT8", "K1ABC");

        var ok = WsjtxPacketParser.TryParse(packet, out var message, out var error);

        Assert.True(ok, error);
        var status = Assert.IsType<WsjtxStatus>(message);
        Assert.Equal(14_074_000UL, status.DialFrequencyHz);
        Assert.Equal("FT8", status.Mode);
        Assert.Equal("K1ABC", status.DxCall);
        Assert.True(status.Transmitting);
    }

    [Fact]
    public void RejectsNonWsjtxPacket()
    {
        var ok = WsjtxPacketParser.TryParse(Encoding.ASCII.GetBytes("hello"), out var message, out var error);

        Assert.False(ok);
        Assert.Null(message);
        Assert.NotNull(error);
    }

    [Fact]
    public async Task ListenerReceivesUdpDatagram()
    {
        await using var listener = new WsjtxListener();
        var received = new TaskCompletionSource<WsjtxDatagram>(TaskCreationOptions.RunContinuationsAsynchronously);
        listener.DatagramReceived += (_, datagram) => received.TrySetResult(datagram);

        await listener.StartAsync(0);
        Assert.True(listener.IsListening);
        Assert.True(listener.LocalPort > 0);

        var packet = WsjtxPacketBuilder.Status(7_074_000, "FT8", "DL1ABC");
        using var sender = new UdpClient();
        await sender.SendAsync(packet, new IPEndPoint(IPAddress.Loopback, listener.LocalPort));

        var datagram = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(packet, datagram.Data);

        await listener.StopAsync();
        Assert.False(listener.IsListening);
    }

    [Fact]
    public async Task IngestServiceLogsQsoFromUdp()
    {
        using var fixture = new TestDatabase();
        await using var service = new WsjtxIngestService(fixture.Repository);

        var logged = new TaskCompletionSource<Qso>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.QsoLogged += (_, args) => logged.TrySetResult(args.Qso);

        await service.StartAsync(0);
        Assert.True(service.IsListening);

        var packet = WsjtxPacketBuilder.QsoLogged(new DateTime(2026, 7, 4, 20, 15, 0, DateTimeKind.Utc), "DL1ABC");
        using var sender = new UdpClient();
        await sender.SendAsync(packet, new IPEndPoint(IPAddress.Loopback, service.LocalPort));

        var qso = await logged.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("DL1ABC", qso.Callsign);
        Assert.True(qso.Id > 0);

        var stored = await fixture.Repository.GetAsync(qso.Id);
        Assert.NotNull(stored);
        Assert.Equal(QsoSource.Wsjtx, stored.Source);

        await service.StopAsync();
    }

    [Fact]
    public async Task IngestServiceMergesQsoLoggedEndTimeWithLoggedAdifStartTime()
    {
        using var fixture = new TestDatabase();
        await using var service = new WsjtxIngestService(fixture.Repository);
        await service.StartAsync(0);

        var endTime = new DateTime(2026, 11, 17, 20, 0, 45, DateTimeKind.Utc);
        var startTime = endTime.AddSeconds(-60);
        const string adif =
            "<CALL:5>K1ABC<QSO_DATE:8>20261117<TIME_ON:6>195945<BAND:3>20m<MODE:3>FT8<GRIDSQUARE:4>FN42<EOR>";

        using var sender = new UdpClient();
        var endpoint = new IPEndPoint(IPAddress.Loopback, service.LocalPort);
        await sender.SendAsync(WsjtxPacketBuilder.QsoLogged(endTime, "K1ABC"), endpoint);
        await WaitUntilAsync(async () => await fixture.Repository.CountAsync() == 1);

        await sender.SendAsync(WsjtxPacketBuilder.LoggedAdif(adif), endpoint);
        await WaitUntilAsync(async () =>
        {
            var qso = await GetSingleAsync(fixture);
            return qso is not null && qso.QsoDateUtc == startTime;
        });

        await service.StopAsync();

        var stored = await GetSingleAsync(fixture);
        Assert.NotNull(stored);
        Assert.Equal(startTime, stored.QsoDateUtc);
        Assert.Equal(endTime, stored.QsoDateOffUtc);
        Assert.Equal("FN42", stored.GridSquare);
        Assert.Equal(1, await fixture.Repository.CountAsync());
    }

    [Fact]
    public async Task IngestServiceMergesLoggedAdifStartTimeWithLaterQsoLoggedPacket()
    {
        using var fixture = new TestDatabase();
        await using var service = new WsjtxIngestService(fixture.Repository);
        await service.StartAsync(0);

        var endTime = new DateTime(2026, 11, 17, 21, 15, 30, DateTimeKind.Utc);
        var startTime = endTime.AddSeconds(-75);
        const string adif =
            "<CALL:5>K1ABC<QSO_DATE:8>20261117<TIME_ON:6>211415<BAND:3>20m<MODE:3>FT8<EOR>";

        using var sender = new UdpClient();
        var endpoint = new IPEndPoint(IPAddress.Loopback, service.LocalPort);
        await sender.SendAsync(WsjtxPacketBuilder.LoggedAdif(adif), endpoint);
        await WaitUntilAsync(async () => await fixture.Repository.CountAsync() == 1);

        await sender.SendAsync(WsjtxPacketBuilder.QsoLogged(endTime, "K1ABC"), endpoint);
        await WaitUntilAsync(async () =>
        {
            var qso = await GetSingleAsync(fixture);
            return qso?.QsoDateOffUtc == endTime;
        });

        await service.StopAsync();

        var stored = await GetSingleAsync(fixture);
        Assert.NotNull(stored);
        Assert.Equal(startTime, stored.QsoDateUtc);
        Assert.Equal(endTime, stored.QsoDateOffUtc);
        Assert.Equal(1, await fixture.Repository.CountAsync());
    }

    private static async Task<Qso?> GetSingleAsync(TestDatabase fixture)
    {
        var rows = await fixture.Repository.QueryAsync(new LogbookQuery { Limit = 10 });
        return rows.Count == 1 ? rows[0] : null;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(50);
        }

        Assert.Fail("Timed out waiting for the WSJT-X ingest service.");
    }
}

