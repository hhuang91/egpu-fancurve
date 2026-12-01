using EgpuFanCurve.Core;

namespace EgpuFanCurve.Tests;

public class FanCurveTests
{
    private static readonly List<CurvePoint> QuietChassis =
        AppSettings.DefaultPresets().Single(p => p.Name == "Quiet").Chassis;

    private static readonly List<CurvePoint> BalancedGpu =
        AppSettings.DefaultPresets().Single(p => p.Name == "Balanced").Gpu;

    [Fact]
    public void QuietChassisAt40MatchesWhatSynapseWasSending()
    {
        // Observed on the device: 40 °C chassis with the Quiet preset -> 1444 RPM.
        Assert.Equal(1444, FanCurve.Evaluate(40, QuietChassis, TempSource.Chassis));
        Assert.Equal(1444, FanCurve.Evaluate(39, QuietChassis, TempSource.Chassis));
    }

    [Theory]
    [InlineData(45, 1050)]   // exactly the first point
    [InlineData(47, 1100)]   // 1050 + 250 * 0.2
    [InlineData(62.5, 1750)] // midway 1600..1900
    [InlineData(85, 2800)]   // last point
    [InlineData(95, 2800)]   // held above the last point
    public void InterpolatesBetweenPoints(double temperature, int expected) =>
        Assert.Equal(expected, FanCurve.Evaluate(temperature, BalancedGpu, TempSource.Gpu));

    [Fact]
    public void BelowFirstPointRampsFromImplicitStart()
    {
        // GPU implicit start is (30 °C, 1000 RPM); first point (45, 1050): 1000 + 50 * 10/15 = 1033.3.
        Assert.Equal(1033, FanCurve.Evaluate(40, BalancedGpu, TempSource.Gpu));
        // Below the implicit start the fraction clamps at zero.
        Assert.Equal(1000, FanCurve.Evaluate(10, BalancedGpu, TempSource.Gpu));
    }

    [Fact]
    public void FirstPointAtOrBelowImplicitStartUsesDefaultSpeed()
    {
        var curve = new List<CurvePoint> { new(20, 1500), new(40, 2000) };
        Assert.Equal(1000, FanCurve.Evaluate(15, curve, TempSource.Chassis));
        Assert.Equal(1500, FanCurve.Evaluate(20, curve, TempSource.Chassis));
    }

    [Fact]
    public void RoundsHalvesUpLikeJavaScript()
    {
        var curve = new List<CurvePoint> { new(40, 1000), new(50, 1001) };
        Assert.Equal(1001, FanCurve.Evaluate(45, curve, TempSource.Gpu)); // 1000.5 -> 1001
    }

    [Fact]
    public void EmptyCurveYieldsNothing() =>
        Assert.Null(FanCurve.Evaluate(50, [], TempSource.Gpu));

    [Fact]
    public void NormalizeSortsAndDeduplicates()
    {
        var settings = new AppSettings();
        settings.Presets[0].Gpu = [new(70, 2000), new(50, 1200), new(50, 1300)];
        settings.Normalize();
        Assert.Equal([new(50, 1300), new(70, 2000)], settings.Presets[0].Gpu);
    }
}
