using HamLog.Core.Util;

namespace HamLog.Core.Wsjtx;

public enum WsjtxMessageType : uint
{
    Heartbeat = 0,
    Status = 1,
    Decode = 2,
    Clear = 3,
    Reply = 4,
    QsoLogged = 5,
    Close = 6,
    Replay = 7,
    HaltTx = 8,
    FreeText = 9,
    WsprDecode = 10,
    Location = 11,
    LoggedAdif = 12,
}

public sealed record WsjtxDatagram(DateTime ReceivedUtc, string RemoteEndpoint, byte[] Data);

public abstract record WsjtxMessage(uint Schema, string Id, WsjtxMessageType Type);

public sealed record WsjtxQsoLogged(
    uint Schema,
    string Id,
    DateTime TimeOffUtc,
    string DxCall,
    string DxGrid,
    ulong TxFrequencyHz,
    string Mode,
    string ReportSent,
    string ReportReceived,
    string TxPower,
    string Comments,
    string Name,
    string OperatorCall,
    string MyCall,
    string MyGrid,
    string ExchangeSent,
    string ExchangeReceived)
    : WsjtxMessage(Schema, Id, WsjtxMessageType.QsoLogged);

public sealed record WsjtxStatus(
    uint Schema,
    string Id,
    ulong DialFrequencyHz,
    string Mode,
    string DxCall,
    string Report,
    string TxMode,
    bool Transmitting,
    bool Decoding)
    : WsjtxMessage(Schema, Id, WsjtxMessageType.Status);

public sealed record WsjtxLoggedAdif(uint Schema, string Id, string Adif)
    : WsjtxMessage(Schema, Id, WsjtxMessageType.LoggedAdif);

public sealed record WsjtxOther(uint Schema, string Id, WsjtxMessageType Type, string Detail)
    : WsjtxMessage(Schema, Id, Type);

public static class WsjtxSummary
{
    public static string Describe(WsjtxMessage message) => message switch
    {
        WsjtxQsoLogged qso =>
            $"QSO logged · {qso.DxCall} · {DescribeFrequency(qso.TxFrequencyHz)} {qso.Mode}".TrimEnd(),
        WsjtxStatus status =>
            $"Status · {status.DialFrequencyHz / 1_000_000d:0.000} MHz {status.Mode}" +
            (string.IsNullOrWhiteSpace(status.DxCall) ? string.Empty : $" · DX {status.DxCall}") +
            (status.Transmitting ? " · transmitting" : string.Empty),
        WsjtxLoggedAdif => "Logged ADIF record",
        WsjtxOther other => other.Type switch
        {
            WsjtxMessageType.Heartbeat => "Heartbeat",
            WsjtxMessageType.Decode => "Decode",
            WsjtxMessageType.Clear => "Clear",
            WsjtxMessageType.Reply => "Reply",
            WsjtxMessageType.Close => "Close",
            WsjtxMessageType.Replay => "Replay",
            WsjtxMessageType.HaltTx => "Halt TX",
            WsjtxMessageType.FreeText => "Free text",
            WsjtxMessageType.WsprDecode => "WSPR decode",
            WsjtxMessageType.Location => "Location",
            _ => other.Type.ToString(),
        },
        _ => message.Type.ToString(),
    };

    private static string DescribeFrequency(ulong frequencyHz)
    {
        var band = BandPlanner.FromFrequencyHz(frequencyHz);
        return band.Length > 0 ? band : $"{frequencyHz / 1_000_000d:0.000} MHz";
    }
}
