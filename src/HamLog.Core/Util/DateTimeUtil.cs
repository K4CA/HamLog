using System.Globalization;

namespace HamLog.Core.Util;

public static class DateTimeUtil
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static bool TryParseAdifDate(string? value, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value)) return false;

        var text = value.Trim();
        if (text.Length >= 8 && DateTime.TryParseExact(text[..8], "yyyyMMdd", Invariant, DateTimeStyles.None, out var parsed))
        {
            date = DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
            return true;
        }

        return false;
    }

    public static bool TryParseAdifTime(string? value, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(value)) return false;

        var text = value.Trim();
        var dot = text.IndexOf('.');
        if (dot >= 0) text = text[..dot];

        if (text.Length < 4 || !int.TryParse(text[..2], out var hour) || !int.TryParse(text.Substring(2, 2), out var minute))
        {
            return false;
        }

        var second = 0;
        if (text.Length >= 6 && !int.TryParse(text.Substring(4, 2), out second)) return false;

        if (hour is < 0 or > 23 || minute is < 0 or > 59 || second is < 0 or > 59) return false;

        time = new TimeSpan(hour, minute, second);
        return true;
    }

    /// <summary>Combines an ADIF date and time into a UTC <see cref="DateTime"/>.</summary>
    public static bool TryParseAdifDateTime(string? dateText, string? timeText, out DateTime utc)
    {
        if (!TryParseAdifDate(dateText, out var date))
        {
            utc = default;
            return false;
        }

        if (!TryParseAdifTime(timeText, out var time)) time = TimeSpan.Zero;

        utc = DateTime.SpecifyKind(date.Date + time, DateTimeKind.Utc);
        return true;
    }

    public static string ToAdifDate(DateTime value) =>
        value.ToUniversalTime().ToString("yyyyMMdd", Invariant);

    public static string ToAdifTime(DateTime value) =>
        value.ToUniversalTime().ToString("HHmmss", Invariant);

    public static string ToAdifTimestamp(DateTime value) =>
        value.ToUniversalTime().ToString("yyyyMMdd HHmmss", Invariant);

    public static string ToSql(DateTime value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", Invariant);

    public static string? ToSql(DateTime? value) => value.HasValue ? ToSql(value.Value) : null;

    public static DateTime FromSql(string value)
    {
        var parsed = DateTime.ParseExact(
            value,
            ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF"],
            Invariant,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

        return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
    }

    public static DateTime? FromSqlNullable(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : FromSql(value);

    /// <summary>Converts a Qt julian day + milliseconds-since-midnight into a UTC timestamp.</summary>
    public static bool TryFromJulianDay(long julianDay, uint milliseconds, out DateTime utc)
    {
        utc = default;
        if (julianDay is < 2_400_000 or > 2_600_000 || milliseconds >= 86_400_000) return false;

        var daysFromUnixEpoch = julianDay - 2_440_588; // QDate(1970, 1, 1).toJulianDay()
        utc = DateTime.SpecifyKind(
            DateTime.UnixEpoch.AddDays(daysFromUnixEpoch).AddMilliseconds(milliseconds),
            DateTimeKind.Utc);
        return true;
    }

    public static DateTime FloorToSecond(this DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerSecond, value.Kind);
}
