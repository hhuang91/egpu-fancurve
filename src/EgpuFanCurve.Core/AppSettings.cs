using System.Text.Json;
using System.Text.Json.Serialization;

namespace EgpuFanCurve.Core;

/// <summary>Who controls the fan.</summary>
public enum FanControlMode
{
    /// <summary>The enclosure's firmware (Synapse's "Auto").</summary>
    Auto,
    /// <summary>This app runs the active preset's fan curve (Synapse's "Manual").</summary>
    Manual,
}

public sealed class Preset
{
    public string Name { get; set; } = "";
    public TempSource Source { get; set; } = TempSource.Gpu;
    public List<CurvePoint> Gpu { get; set; } = [];
    public List<CurvePoint> Chassis { get; set; } = [];

    public List<CurvePoint> CurveFor(TempSource source) => source == TempSource.Gpu ? Gpu : Chassis;

    public void SetCurve(TempSource source, IEnumerable<CurvePoint> points)
    {
        if (source == TempSource.Gpu) Gpu = points.ToList();
        else Chassis = points.ToList();
    }
}

public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public FanControlMode Mode { get; set; } = FanControlMode.Manual;
    public string ActivePreset { get; set; } = "Quiet";
    public List<Preset> Presets { get; set; } = DefaultPresets();

    /// <summary>GPU UUID or name fragment; empty = the first non-laptop NVIDIA GPU.</summary>
    public string GpuSelector { get; set; } = "";
    public int PollIntervalMs { get; set; } = 2000;

    /// <summary>Hand the fan back to the enclosure's firmware when the app exits.</summary>
    public bool RestoreAutoOnExit { get; set; } = true;

    public static string DirectoryPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "egpu-fancurve");

    public static string FilePath { get; } = Path.Combine(DirectoryPath, "settings.json");

    public Preset GetActivePreset() =>
        Presets.FirstOrDefault(p => string.Equals(p.Name, ActivePreset, StringComparison.OrdinalIgnoreCase)) ?? Presets[0];

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (loaded is not null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read {FilePath}, using defaults: {ex.Message}");
        }
        var defaults = new AppSettings();
        defaults.Normalize();
        return defaults;
    }

    public void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(temp, FilePath, overwrite: true);
    }

    public AppSettings Clone()
    {
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;
        copy.Normalize();
        return copy;
    }

    /// <summary>Sorts curves, drops duplicate temperatures and repairs missing presets.</summary>
    public void Normalize()
    {
        Presets ??= [];
        if (Presets.Count == 0) Presets = DefaultPresets();
        foreach (var preset in Presets)
        {
            var defaults = DefaultPresets().FirstOrDefault(p => p.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase))
                ?? DefaultPresets()[1];
            preset.Gpu = Clean(preset.Gpu, defaults.Gpu);
            preset.Chassis = Clean(preset.Chassis, defaults.Chassis);
        }
        if (!Presets.Any(p => string.Equals(p.Name, ActivePreset, StringComparison.OrdinalIgnoreCase)))
            ActivePreset = Presets[0].Name;
        PollIntervalMs = Math.Clamp(PollIntervalMs, 500, 10000);
        GpuSelector ??= "";
    }

    private static List<CurvePoint> Clean(List<CurvePoint>? points, List<CurvePoint> fallback)
    {
        var cleaned = (points ?? [])
            .Where(p => double.IsFinite(p.Temperature) && p.Rpm >= 0)
            .GroupBy(p => p.Temperature)
            .Select(g => g.Last())
            .OrderBy(p => p.Temperature)
            .ToList();
        return cleaned.Count >= 2 ? cleaned : fallback.ToList();
    }

    /// <summary>Default presets: the curves Synapse had configured on this PC.</summary>
    public static List<Preset> DefaultPresets() =>
    [
        new Preset
        {
            Name = "Quiet",
            Source = TempSource.Chassis,
            Gpu = [new(50, 1000), new(60, 1200), new(65, 1400), new(70, 1650), new(75, 1900), new(80, 2200), new(85, 2500)],
            Chassis = [new(30, 1000), new(35, 1444), new(40, 1444), new(44.9, 1906), new(50, 1906), new(55, 2800), new(60, 2800)],
        },
        new Preset
        {
            Name = "Balanced",
            Source = TempSource.Gpu,
            Gpu = [new(45, 1050), new(55, 1300), new(60, 1600), new(65, 1900), new(70, 2200), new(75, 2450), new(80, 2650), new(85, 2800)],
            Chassis = [new(25, 1000), new(30, 1150), new(35, 1300), new(40, 1550), new(45, 1800), new(50, 2050), new(55, 2300), new(60, 2550)],
        },
        new Preset
        {
            Name = "Performance",
            Source = TempSource.Chassis,
            Gpu = [new(40, 1200), new(50, 1600), new(60, 2000), new(65, 2800), new(70, 2800), new(75, 2800), new(80, 2800), new(85, 2800)],
            Chassis = [new(20, 1000), new(25, 1278), new(30, 1550), new(35, 1550), new(40, 1800), new(45, 2800), new(50, 2800), new(55, 2800), new(60, 2800)],
        },
    ];
}
