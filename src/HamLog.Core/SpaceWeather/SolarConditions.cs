using System.Globalization;

namespace HamLog.Core.SpaceWeather;

/// <summary>
/// How favourable a space-weather reading is for HF propagation, using the common
/// green / yellow / orange / red / dark red / purple scheme (NOAA SWPC style).
/// </summary>
public enum ConditionLevel
{
    Green = 0,
    Yellow = 1,
    Orange = 2,
    Red = 3,
    DarkRed = 4,
    Purple = 5,
    Unknown = -1
}

/// <summary>A reading's color-coded status: the level plus a short plain-language label.</summary>
public readonly record struct Condition(ConditionLevel Level, string Label);

/// <summary>Pure classification of solar and geomagnetic readings into color-coded conditions.</summary>
public static class SolarConditions
{
    public static readonly Condition Unavailable = new(ConditionLevel.Unknown, "No data");

    /// <summary>Standard color for a level. Chosen to read on both dark and light themes.</summary>
    public static string HexColor(ConditionLevel level) => level switch
    {
        ConditionLevel.Green => "#2E9E4F",
        ConditionLevel.Yellow => "#D4A90F",
        ConditionLevel.Orange => "#E8780C",
        ConditionLevel.Red => "#D93025",
        ConditionLevel.DarkRed => "#8B1A1A",
        ConditionLevel.Purple => "#8E24AA",
        _ => "#6B7280"
    };

    /// <summary>10.7 cm solar flux (sfu). Higher is better for HF, especially the upper bands.</summary>
    public static Condition SolarFlux(double sfi) => sfi switch
    {
        >= 150 => new(ConditionLevel.Green, "Excellent"),
        >= 120 => new(ConditionLevel.Green, "Good"),
        >= 90 => new(ConditionLevel.Yellow, "Fair"),
        >= 70 => new(ConditionLevel.Orange, "Poor"),
        _ => new(ConditionLevel.Red, "Very poor")
    };

    /// <summary>Sunspot number. Higher is better for HF.</summary>
    public static Condition SunspotNumber(double ssn) => ssn switch
    {
        >= 100 => new(ConditionLevel.Green, "High"),
        >= 50 => new(ConditionLevel.Yellow, "Moderate"),
        >= 25 => new(ConditionLevel.Orange, "Low"),
        _ => new(ConditionLevel.Red, "Very low")
    };

    /// <summary>Planetary Kp (0-9). High values degrade HF and cause auroral absorption.</summary>
    public static Condition Kp(double kp)
    {
        int g = GeomagneticScale(kp);
        if (g > 0) return GeomagneticScaleCondition(g);
        return kp >= 4
            ? new(ConditionLevel.Yellow, "Active")
            : kp >= 3 ? new(ConditionLevel.Green, "Unsettled") : new(ConditionLevel.Green, "Quiet");
    }

    /// <summary>Planetary ap / daily A index. Lower is better.</summary>
    public static Condition AIndex(double a) => a switch
    {
        < 8 => new(ConditionLevel.Green, "Quiet"),
        < 16 => new(ConditionLevel.Green, "Unsettled"),
        < 30 => new(ConditionLevel.Yellow, "Active"),
        < 50 => new(ConditionLevel.Orange, "Minor storm"),
        < 100 => new(ConditionLevel.Red, "Major storm"),
        _ => new(ConditionLevel.Purple, "Severe storm")
    };

    /// <summary>NOAA G scale from Kp.</summary>
    public static int GeomagneticScale(double kp) => kp switch
    {
        >= 9 => 5,
        >= 8 => 4,
        >= 7 => 3,
        >= 6 => 2,
        >= 5 => 1,
        _ => 0
    };

    public static Condition GeomagneticScaleCondition(int g) => g switch
    {
        >= 5 => new(ConditionLevel.Purple, "G5 Extreme"),
        4 => new(ConditionLevel.DarkRed, "G4 Severe"),
        3 => new(ConditionLevel.Red, "G3 Strong"),
        2 => new(ConditionLevel.Orange, "G2 Moderate"),
        1 => new(ConditionLevel.Yellow, "G1 Minor"),
        _ => new(ConditionLevel.Green, "G0 None")
    };

    /// <summary>NOAA R (radio blackout) scale from a number such as 0-5.</summary>
    public static Condition RadioBlackoutScaleCondition(int r) => r switch
    {
        >= 5 => new(ConditionLevel.Purple, "R5 Extreme"),
        4 => new(ConditionLevel.DarkRed, "R4 Severe"),
        3 => new(ConditionLevel.Red, "R3 Strong"),
        2 => new(ConditionLevel.Orange, "R2 Moderate"),
        1 => new(ConditionLevel.Yellow, "R1 Minor"),
        _ => new(ConditionLevel.Green, "R0 None")
    };

    /// <summary>NOAA S (solar radiation storm) scale.</summary>
    public static Condition SolarRadiationScaleCondition(int s) => s switch
    {
        >= 5 => new(ConditionLevel.Purple, "S5 Extreme"),
        4 => new(ConditionLevel.DarkRed, "S4 Severe"),
        3 => new(ConditionLevel.Red, "S3 Strong"),
        2 => new(ConditionLevel.Orange, "S2 Moderate"),
        1 => new(ConditionLevel.Yellow, "S1 Minor"),
        _ => new(ConditionLevel.Green, "S0 None")
    };

    /// <summary>NOAA S scale from >=10 MeV proton flux in pfu.</summary>
    public static int SolarRadiationScale(double pfu) => pfu switch
    {
        >= 100000 => 5,
        >= 10000 => 4,
        >= 1000 => 3,
        >= 100 => 2,
        >= 10 => 1,
        _ => 0
    };

    /// <summary>NOAA R scale from GOES 0.1-0.8 nm X-ray flux in W/m².</summary>
    public static int RadioBlackoutScale(double xrayFlux) => xrayFlux switch
    {
        >= 2e-3 => 5,
        >= 1e-3 => 4,
        >= 1e-4 => 3,
        >= 5e-5 => 2,
        >= 1e-5 => 1,
        _ => 0
    };

    /// <summary>GOES X-ray class text such as "C2.4", "M5.0" or "X1.2".</summary>
    public static string XrayClass(double flux)
    {
        if (!double.IsFinite(flux) || flux <= 0) return "—";
        (string letter, double floor) = flux switch
        {
            >= 1e-4 => ("X", 1e-4),
            >= 1e-5 => ("M", 1e-5),
            >= 1e-6 => ("C", 1e-6),
            >= 1e-7 => ("B", 1e-7),
            _ => ("A", 1e-8)
        };
        return string.Create(CultureInfo.InvariantCulture, $"{letter}{flux / floor:0.0}");
    }

    public static Condition XrayFlux(double flux) => flux switch
    {
        >= 1e-4 => RadioBlackoutScaleCondition(Math.Max(3, RadioBlackoutScale(flux))),
        >= 1e-5 => RadioBlackoutScaleCondition(Math.Max(1, RadioBlackoutScale(flux))),
        >= 1e-6 => new(ConditionLevel.Green, "C-class"),
        _ => new(ConditionLevel.Green, "Quiet")
    };

    /// <summary>Proton flux (>=10 MeV, pfu).</summary>
    public static Condition ProtonFlux(double pfu) =>
        SolarRadiationScaleCondition(SolarRadiationScale(pfu));

    /// <summary>Solar wind speed in km/s.</summary>
    public static Condition WindSpeed(double kmPerSec) => kmPerSec switch
    {
        < 400 => new(ConditionLevel.Green, "Calm"),
        < 500 => new(ConditionLevel.Yellow, "Elevated"),
        < 600 => new(ConditionLevel.Orange, "Fast"),
        < 800 => new(ConditionLevel.Red, "Very fast"),
        _ => new(ConditionLevel.Purple, "Extreme")
    };

    /// <summary>Proton density in particles/cm³.</summary>
    public static Condition ProtonDensity(double perCm3) => perCm3 switch
    {
        < 10 => new(ConditionLevel.Green, "Normal"),
        < 20 => new(ConditionLevel.Yellow, "Elevated"),
        < 40 => new(ConditionLevel.Orange, "High"),
        _ => new(ConditionLevel.Red, "Very high")
    };

    /// <summary>Total interplanetary magnetic field strength Bt in nT.</summary>
    public static Condition Bt(double nt) => nt switch
    {
        < 10 => new(ConditionLevel.Green, "Weak"),
        < 15 => new(ConditionLevel.Yellow, "Moderate"),
        < 20 => new(ConditionLevel.Orange, "Strong"),
        < 30 => new(ConditionLevel.Red, "Very strong"),
        _ => new(ConditionLevel.Purple, "Extreme")
    };

    /// <summary>North-south field Bz in nT. Sustained southward (negative) Bz drives storms.</summary>
    public static Condition Bz(double nt) => nt switch
    {
        > -5 => new(ConditionLevel.Green, nt >= 0 ? "Northward" : "Weak south"),
        > -10 => new(ConditionLevel.Yellow, "Southward"),
        > -15 => new(ConditionLevel.Orange, "Strong south"),
        > -20 => new(ConditionLevel.Red, "Very strong south"),
        _ => new(ConditionLevel.Purple, "Extreme south")
    };

    /// <summary>Approximate ap for a Kp value (standard Kp-to-ap table, linearly interpolated).</summary>
    public static double KpToAp(double kp)
    {
        ReadOnlySpan<double> ap =
        [
            0, 2, 3, 4, 5, 6, 7, 9, 12, 15, 18, 22, 27, 32, 39, 48, 56, 67, 80, 94, 111, 132,
            154, 179, 207, 236, 300, 400
        ];
        double pos = Math.Clamp(kp, 0, 9) * 3;
        int lo = Math.Min((int)Math.Floor(pos), ap.Length - 1);
        int hi = Math.Min(lo + 1, ap.Length - 1);
        return ap[lo] + (ap[hi] - ap[lo]) * (pos - lo);
    }
}
