using System.Text;
using HamLog.Core.Util;

namespace HamLog.Core.Wsjtx;

/// <summary>
/// Decodes WSJT-X UDP protocol packets. WSJT-X uses big-endian QDataStream serialization
/// (magic 0xADBCCBDA) with a schema, message type, instance id and a type-specific payload.
/// </summary>
public static class WsjtxPacketParser
{
    private const uint Magic = 0xADBCCBDA;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private enum DateTimeLayout
    {
        JulianDayMsecs,
        JulianDayMsecsSpec,
        JulianDayMsecsSpecOffset,
    }

    public static bool TryParse(ReadOnlySpan<byte> data, out WsjtxMessage? message, out string? error)
    {
        message = null;
        error = null;

        try
        {
            var reader = new BigEndianReader(data);
            if (reader.ReadUInt32() != Magic)
            {
                error = "Not a WSJT-X packet (unexpected magic number).";
                return false;
            }

            var schema = reader.ReadUInt32();
            var typeValue = reader.ReadUInt32();
            if (schema > 100)
            {
                error = $"Unsupported WSJT-X packet schema {schema}.";
                return false;
            }

            var id = reader.ReadString();
            var type = (WsjtxMessageType)typeValue;
            var payload = reader.Slice(reader.Position);

            switch (type)
            {
                case WsjtxMessageType.QsoLogged:
                {
                    foreach (var layout in new[]
                             {
                                 DateTimeLayout.JulianDayMsecs,
                                 DateTimeLayout.JulianDayMsecsSpec,
                                 DateTimeLayout.JulianDayMsecsSpecOffset,
                             })
                    {
                        try
                        {
                            var qso = ParseQsoLogged(payload, schema, id, layout);
                            message = qso;
                            return true;
                        }
                        catch (FormatException)
                        {
                            // Try the next QDateTime layout.
                        }
                    }

                    error = "Could not decode the WSJT-X QSO_LOGGED payload.";
                    return false;
                }

                case WsjtxMessageType.Status:
                {
                    var status = ParseStatus(payload, schema, id);
                    message = status;
                    return true;
                }

                case WsjtxMessageType.LoggedAdif:
                {
                    var adifReader = new BigEndianReader(payload);
                    var adif = adifReader.ReadByteArrayAsText();
                    if (string.IsNullOrWhiteSpace(adif))
                    {
                        error = "WSJT-X LOGGED_ADIF packet contained no ADIF data.";
                        return false;
                    }

                    message = new WsjtxLoggedAdif(schema, id, adif.TrimEnd('\0'));
                    return true;
                }

                default:
                    message = new WsjtxOther(schema, id, type, type.ToString());
                    return true;
            }
        }
        catch (FormatException ex)
        {
            error = $"Malformed WSJT-X packet: {ex.Message}";
            return false;
        }
        catch (ArgumentOutOfRangeException ex)
        {
            error = $"Malformed WSJT-X packet: {ex.Message}";
            return false;
        }
    }

    private static WsjtxQsoLogged ParseQsoLogged(
        ReadOnlySpan<byte> payload,
        uint schema,
        string id,
        DateTimeLayout layout)
    {
        var reader = new BigEndianReader(payload);

        var timeOff = reader.ReadQDateTime(layout);
        var dxCall = reader.ReadString().Trim();
        var dxGrid = reader.ReadString().Trim();
        var txFrequency = reader.ReadUInt64();
        var mode = reader.ReadString().Trim();
        var reportSent = reader.ReadString().Trim();
        var reportReceived = reader.ReadString().Trim();
        var txPower = reader.ReadString().Trim();
        var comments = reader.ReadString();
        var name = reader.ReadString();

        var operatorCall = string.Empty;
        var myCall = string.Empty;
        var myGrid = string.Empty;
        var exchangeSent = string.Empty;
        var exchangeReceived = string.Empty;

        // Schema 2+ carries the station callsign fields; schema 3+ adds contest exchanges.
        try
        {
            operatorCall = reader.ReadString().Trim();
            myCall = reader.ReadString().Trim();
            myGrid = reader.ReadString().Trim();
        }
        catch (FormatException)
        {
        }

        try
        {
            exchangeSent = reader.ReadString().Trim();
            exchangeReceived = reader.ReadString().Trim();
        }
        catch (FormatException)
        {
        }

        if (!LooksLikeCallsign(dxCall))
        {
            throw new FormatException($"invalid DX call '{Truncate(dxCall, 20)}'");
        }

        if (mode.Length == 0 || mode.Length > 20)
        {
            throw new FormatException("missing mode");
        }

        if (timeOff.Year is < 1970 or > 2100)
        {
            throw new FormatException("implausible QSO timestamp");
        }

        if (txFrequency > 1_000_000_000_000)
        {
            throw new FormatException("implausible transmit frequency");
        }

        return new WsjtxQsoLogged(
            schema,
            id,
            timeOff,
            dxCall.ToUpperInvariant(),
            dxGrid.ToUpperInvariant(),
            txFrequency,
            mode.ToUpperInvariant(),
            reportSent,
            reportReceived,
            txPower,
            comments,
            name,
            operatorCall.ToUpperInvariant(),
            myCall.ToUpperInvariant(),
            myGrid.ToUpperInvariant(),
            exchangeSent,
            exchangeReceived);
    }

    private static WsjtxStatus ParseStatus(ReadOnlySpan<byte> payload, uint schema, string id)
    {
        var reader = new BigEndianReader(payload);
        var dialFrequency = reader.ReadUInt64();
        var mode = reader.ReadString().Trim();
        var dxCall = reader.ReadString().Trim();
        var report = reader.ReadString().Trim();
        var txMode = reader.ReadString().Trim();
        reader.ReadByte();
        var transmitting = reader.ReadByte() != 0;
        var decoding = reader.ReadByte() != 0;

        if (dialFrequency > 1_000_000_000_000) throw new FormatException("implausible dial frequency");
        if (mode.Length > 20) throw new FormatException("invalid mode");

        return new WsjtxStatus(
            schema,
            id,
            dialFrequency,
            mode.ToUpperInvariant(),
            dxCall.ToUpperInvariant(),
            report,
            txMode.ToUpperInvariant(),
            transmitting,
            decoding);
    }

    private static bool LooksLikeCallsign(string value)
    {
        if (value.Length is < 2 or > 30) return false;
        return value.All(c => char.IsLetterOrDigit(c) || c == '/' || c == '-');
    }

    private static string Truncate(string value, int length) => value.Length <= length
        ? value
        : value[..length];

    private ref struct BigEndianReader
    {
        private readonly ReadOnlySpan<byte> _data;

        public BigEndianReader(ReadOnlySpan<byte> data)
        {
            _data = data;
            Position = 0;
        }

        public int Position { get; private set; }

        public byte ReadByte()
        {
            Ensure(1);
            return _data[Position++];
        }

        public uint ReadUInt32()
        {
            Ensure(4);
            var value = ((uint)_data[Position] << 24) |
                        ((uint)_data[Position + 1] << 16) |
                        ((uint)_data[Position + 2] << 8) |
                        _data[Position + 3];
            Position += 4;
            return value;
        }

        public long ReadInt64()
        {
            Ensure(8);
            var high = ReadUInt32();
            var low = ReadUInt32();
            return (long)(((ulong)high << 32) | low);
        }

        public ulong ReadUInt64()
        {
            Ensure(8);
            var high = ReadUInt32();
            var low = ReadUInt32();
            return ((ulong)high << 32) | low;
        }

        public string ReadString()
        {
            var length = ReadUInt32();
            if (length == uint.MaxValue) return string.Empty;
            if (length > int.MaxValue) throw new FormatException("string length out of range");

            Ensure((int)length);
            var bytes = _data.Slice(Position, (int)length);
            Position += (int)length;

            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                // A few third-party WSJT-X clones use UTF-16BE instead of UTF-8.
                if (bytes.Length % 2 == 0) return Encoding.BigEndianUnicode.GetString(bytes);
                throw new FormatException("invalid UTF-8 string");
            }
        }

        public string ReadByteArrayAsText()
        {
            var length = ReadUInt32();
            if (length == uint.MaxValue) return string.Empty;
            if (length > int.MaxValue) throw new FormatException("byte array length out of range");

            Ensure((int)length);
            var bytes = _data.Slice(Position, (int)length);
            Position += (int)length;

            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }

        public DateTime ReadQDateTime(DateTimeLayout layout)
        {
            var julianDay = ReadInt64();
            var milliseconds = ReadUInt32();
            if (!DateTimeUtil.TryFromJulianDay(julianDay, milliseconds, out var dateTime))
            {
                throw new FormatException("invalid QDateTime");
            }

            if (layout != DateTimeLayout.JulianDayMsecs)
            {
                var spec = ReadByte();
                if (spec > 3) throw new FormatException("invalid QDateTime time spec");
                if (layout == DateTimeLayout.JulianDayMsecsSpecOffset && spec == 2)
                {
                    var offset = ReadUInt32();
                    if (offset > 18 * 3600) throw new FormatException("invalid QDateTime offset");
                }
            }

            return dateTime;
        }

        public ReadOnlySpan<byte> Slice(int start) => _data[start..];

        private void Ensure(int count)
        {
            if (count < 0 || Position + count > _data.Length)
            {
                throw new FormatException("unexpected end of packet");
            }
        }
    }
}
