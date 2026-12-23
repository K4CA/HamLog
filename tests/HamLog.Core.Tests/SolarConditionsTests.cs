using HamLog.Core.SpaceWeather;

namespace HamLog.Core.Tests;

public class SolarConditionsTests
{
    [Theory]
    [InlineData(60, ConditionLevel.Red)]
    [InlineData(80, ConditionLevel.Orange)]
    [InlineData(100, ConditionLevel.Yellow)]
    [InlineData(130, ConditionLevel.Green)]
    public void SolarFlux_maps_to_expected_color(double sfi, ConditionLevel expected) =>
        Assert.Equal(expected, SolarConditions.SolarFlux(sfi).Level);

    [Theory]
    [InlineData(2.0, ConditionLevel.Green)]
    [InlineData(4.0, ConditionLevel.Yellow)]
    [InlineData(5.0, ConditionLevel.Yellow)]
    [InlineData(6.0, ConditionLevel.Orange)]
    [InlineData(7.0, ConditionLevel.Red)]
    [InlineData(9.0, ConditionLevel.Purple)]
    public void Kp_maps_to_expected_color(double kp, ConditionLevel expected) =>
        Assert.Equal(expected, SolarConditions.Kp(kp).Level);

    [Theory]
    [InlineData(5e-8, "A5.0")]
    [InlineData(2.5e-6, "C2.5")]
    [InlineData(1.2e-5, "M1.2")]
    [InlineData(3e-4, "X3.0")]
    public void XrayClass_formats_goes_class(double flux, string expected) =>
        Assert.Equal(expected, SolarConditions.XrayClass(flux));

    [Theory]
    [InlineData(5e-6, 0)]
    [InlineData(1e-5, 1)]
    [InlineData(1e-4, 3)]
    [InlineData(2e-3, 5)]
    public void RadioBlackoutScale_follows_noaa_thresholds(double flux, int expected) =>
        Assert.Equal(expected, SolarConditions.RadioBlackoutScale(flux));

    [Theory]
    [InlineData(1, 0)]
    [InlineData(10, 1)]
    [InlineData(1000, 3)]
    public void SolarRadiationScale_follows_noaa_thresholds(double pfu, int expected) =>
        Assert.Equal(expected, SolarConditions.SolarRadiationScale(pfu));

    [Fact]
    public void Bz_southward_is_worse_than_northward()
    {
        Assert.Equal(ConditionLevel.Green, SolarConditions.Bz(3).Level);
        Assert.Equal(ConditionLevel.Orange, SolarConditions.Bz(-12).Level);
    }

    [Fact]
    public void KpToAp_hits_table_values_and_interpolates()
    {
        Assert.Equal(48, SolarConditions.KpToAp(5), 6);
        Assert.Equal(400, SolarConditions.KpToAp(9), 6);
        Assert.InRange(SolarConditions.KpToAp(5.17), 48, 56);
    }
}
