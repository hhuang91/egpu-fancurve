using EgpuFanCurve.Core;

namespace EgpuFanCurve;

/// <summary>Settings plus controller, shared by the tray menu and the window (UI thread only).</summary>
internal sealed class AppState(AppSettings settings, FanController controller)
{
    public AppSettings Settings { get; } = settings;
    public FanController Controller { get; } = controller;

    public event Action? SettingsChanged;

    /// <summary>Applies a change, persists it and pushes it to the controller.</summary>
    public void Change(Action<AppSettings> change)
    {
        change(Settings);
        Settings.Normalize();
        try
        {
            Settings.Save();
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not save settings: {ex.Message}");
        }
        Controller.UpdateSettings(Settings);
        SettingsChanged?.Invoke();
    }

    public void SelectFirmwareAuto() => Change(s => s.Mode = FanControlMode.Auto);

    public void SelectPreset(string name) => Change(s =>
    {
        s.Mode = FanControlMode.Manual;
        s.ActivePreset = name;
    });
}
