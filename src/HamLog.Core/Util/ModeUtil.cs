namespace HamLog.Core.Util;

public static class ModeUtil
{
    public static readonly IReadOnlyList<string> CommonModes =
    [
        "FT8", "FT4", "SSB", "CW", "FM", "AM", "RTTY", "PSK31", "JT65", "Q65",
        "MSK144", "WSPR", "DIGITAL", "MFSK", "OLIVIA", "OTHER",
    ];

    private static readonly HashSet<string> PhoneModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "SSB", "USB", "LSB", "AM", "FM", "PHONE", "NFM", "WFM", "DV", "DMR", "C4FM", "DSTAR",
    };

    private static readonly HashSet<string> CwModes = new(StringComparer.OrdinalIgnoreCase) { "CW", "CW-R" };

    private static readonly HashSet<string> RttyModes = new(StringComparer.OrdinalIgnoreCase) { "RTTY", "RTTY-R", "FSK" };

    public static string Normalize(string? mode) =>
        string.IsNullOrWhiteSpace(mode) ? string.Empty : mode.Trim().ToUpperInvariant();

    public static string NormalizeSubmode(string? submode) =>
        string.IsNullOrWhiteSpace(submode) ? string.Empty : submode.Trim().ToUpperInvariant();

    /// <summary>
    /// LoTW sometimes reports a narrower mode (for example USB) than the log (SSB).
    /// Two contacts are considered the same mode family when they share a phone, CW or RTTY family.
    /// </summary>
    public static bool ModesMatch(string? leftMode, string? leftSubmode, string? rightMode, string? rightSubmode)
    {
        var left = Normalize(leftMode);
        var right = Normalize(rightMode);
        if (left.Length == 0 || right.Length == 0) return left == right;

        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)) return true;

        var normalizedRightSubmode = NormalizeSubmode(rightSubmode);
        var normalizedLeftSubmode = NormalizeSubmode(leftSubmode);
        if (normalizedRightSubmode.Length > 0 && string.Equals(left, normalizedRightSubmode, StringComparison.OrdinalIgnoreCase)) return true;
        if (normalizedLeftSubmode.Length > 0 && string.Equals(right, normalizedLeftSubmode, StringComparison.OrdinalIgnoreCase)) return true;

        var leftWithSub = string.IsNullOrEmpty(leftSubmode) ? left : $"{left}/{normalizedLeftSubmode}";
        var rightWithSub = string.IsNullOrEmpty(rightSubmode) ? right : $"{right}/{normalizedRightSubmode}";
        if (string.Equals(leftWithSub, rightWithSub, StringComparison.OrdinalIgnoreCase)) return true;

        if (PhoneModes.Contains(left) && PhoneModes.Contains(right)) return true;
        if (CwModes.Contains(left) && CwModes.Contains(right)) return true;
        if (RttyModes.Contains(left) && RttyModes.Contains(right)) return true;

        return false;
    }
}
