namespace HamLog.Core.Util;

public static class BandPlanner
{
    private sealed record BandRange(double LowMhz, double HighMhz, string Band);

    // Ordered low to high. The bands use the ADIF canonical names.
    private static readonly BandRange[] Ranges =
    [
        new(0.1357, 0.1378, "2200m"),
        new(0.472, 0.479, "630m"),
        new(1.8, 2.0, "160m"),
        new(3.5, 4.0, "80m"),
        new(5.06, 5.45, "60m"),
        new(7.0, 7.3, "40m"),
        new(10.1, 10.15, "30m"),
        new(14.0, 14.35, "20m"),
        new(18.068, 18.168, "17m"),
        new(21.0, 21.45, "15m"),
        new(24.89, 24.99, "12m"),
        new(28.0, 29.7, "10m"),
        new(50.0, 54.0, "6m"),
        new(70.0, 71.0, "4m"),
        new(144.0, 148.0, "2m"),
        new(222.0, 225.0, "1.25m"),
        new(420.0, 450.0, "70cm"),
        new(902.0, 928.0, "33cm"),
        new(1240.0, 1300.0, "23cm"),
        new(2300.0, 2450.0, "13cm"),
        new(3300.0, 3500.0, "9cm"),
        new(5650.0, 5925.0, "6cm"),
        new(10_000.0, 10_500.0, "3cm"),
        new(24_000.0, 24_250.0, "1.25cm"),
        new(47_000.0, 47_200.0, "6mm"),
        new(75_500.0, 81_000.0, "4mm"),
        new(122_250.0, 123_000.0, "2.5mm"),
        new(134_000.0, 149_000.0, "2mm"),
        new(241_000.0, 250_000.0, "1mm"),
    ];

    private static readonly Dictionary<string, string> Canonical = new(StringComparer.OrdinalIgnoreCase)
    {
        ["2200M"] = "2200m",
        ["630M"] = "630m",
        ["160M"] = "160m",
        ["80M"] = "80m",
        ["60M"] = "60m",
        ["40M"] = "40m",
        ["30M"] = "30m",
        ["20M"] = "20m",
        ["17M"] = "17m",
        ["15M"] = "15m",
        ["12M"] = "12m",
        ["10M"] = "10m",
        ["6M"] = "6m",
        ["4M"] = "4m",
        ["2M"] = "2m",
        ["1.25M"] = "1.25m",
        ["70CM"] = "70cm",
        ["33CM"] = "33cm",
        ["23CM"] = "23cm",
        ["13CM"] = "13cm",
        ["9CM"] = "9cm",
        ["6CM"] = "6cm",
        ["3CM"] = "3cm",
        ["1.25CM"] = "1.25cm",
        ["6MM"] = "6mm",
        ["4MM"] = "4mm",
        ["2.5MM"] = "2.5mm",
        ["2MM"] = "2mm",
        ["1MM"] = "1mm",
    };

    public static readonly IReadOnlyList<string> Bands =
    [
        "2200m", "630m", "160m", "80m", "60m", "40m", "30m", "20m", "17m", "15m", "12m", "10m",
        "6m", "4m", "2m", "1.25m", "70cm", "33cm", "23cm", "13cm", "9cm", "6cm",
        "3cm", "1.25cm", "6mm", "4mm", "2.5mm", "2mm", "1mm",
    ];

    /// <summary>Returns the ADIF band for a frequency in MHz, or an empty string if unknown.</summary>
    public static string FromFrequency(double frequencyMhz)
    {
        if (frequencyMhz <= 0 || double.IsNaN(frequencyMhz) || double.IsInfinity(frequencyMhz)) return string.Empty;

        foreach (var range in Ranges)
        {
            if (frequencyMhz >= range.LowMhz && frequencyMhz <= range.HighMhz) return range.Band;
        }

        return string.Empty;
    }

    public static string? Normalize(string? band)
    {
        if (string.IsNullOrWhiteSpace(band)) return null;

        var trimmed = band.Trim();
        return Canonical.TryGetValue(trimmed, out var canonical) ? canonical : trimmed.ToLowerInvariant();
    }

    /// <summary>Converts a WSJT-X transmit frequency in Hz to an ADIF band.</summary>
    public static string FromFrequencyHz(ulong frequencyHz) => FromFrequency(frequencyHz / 1_000_000d);
}
