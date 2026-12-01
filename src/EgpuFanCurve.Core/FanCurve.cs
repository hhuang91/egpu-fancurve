namespace EgpuFanCurve.Core;

/// <summary>Which temperature drives a fan curve.</summary>
public enum TempSource
{
    Gpu,
    Chassis,
}

public sealed record CurvePoint(double Temperature, int Rpm);

/// <summary>
/// Fan-curve evaluation ported from Synapse's Core X V2 middleware (getActiveSetting).
/// Below the first point the curve starts from an implicit point of 1000 RPM at 30 °C (GPU)
/// or 20 °C (chassis); between points it interpolates linearly; above the last point it holds.
/// </summary>
public static class FanCurve
{
    public const int ImplicitRpm = 1000;

    public static double ImplicitTemperature(TempSource source) => source == TempSource.Gpu ? 30 : 20;

    /// <summary>Returns the target RPM for <paramref name="temperature"/>, or null for an empty curve.</summary>
    public static int? Evaluate(double temperature, IReadOnlyList<CurvePoint> points, TempSource source)
    {
        if (points.Count == 0) return null;

        var first = points[0];
        if (temperature < first.Temperature)
        {
            double implicitTemp = ImplicitTemperature(source);
            if (first.Temperature <= implicitTemp) return ImplicitRpm;
            double fraction = Math.Max(0, (temperature - implicitTemp) / (first.Temperature - implicitTemp));
            double rpm = ImplicitRpm + (first.Rpm - ImplicitRpm) * fraction;
            return Math.Max(ImplicitRpm, JsRound(rpm));
        }

        if (temperature == first.Temperature) return first.Rpm;

        var last = points[^1];
        if (temperature >= last.Temperature) return last.Rpm;

        for (int i = 0; i < points.Count - 1; i++)
        {
            var lo = points[i];
            var hi = points[i + 1];
            if (temperature > lo.Temperature && temperature <= hi.Temperature)
            {
                double span = hi.Temperature - lo.Temperature;
                if (span == 0) return lo.Rpm;
                return JsRound(lo.Rpm + (hi.Rpm - lo.Rpm) * ((temperature - lo.Temperature) / span));
            }
        }
        return last.Rpm; // unsorted input; Synapse logs a warning and sends nothing
    }

    /// <summary>JavaScript Math.round semantics (halves round toward +infinity).</summary>
    private static int JsRound(double value) => (int)Math.Floor(value + 0.5);
}
