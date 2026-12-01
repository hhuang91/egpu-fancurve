using EgpuFanCurve.Core;
using Microsoft.Win32;

namespace EgpuFanCurve;

/// <summary>Tray icon, menu and lifetime of the controller and window.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly AppState _state;
    private readonly Control _marshal = new();
    private readonly NotifyIcon _tray;
    private readonly Icon _trayIcon;
    private readonly Icon _windowIcon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _autoItem;
    private readonly ToolStripMenuItem _startupItem;
    private readonly List<ToolStripMenuItem> _presetItems = [];
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _showWait;
    private readonly EventWaitHandle _exitEvent;
    private readonly RegisteredWaitHandle _exitWait;
    private MainForm? _form;
    private bool _synapseWarningShown;
    private bool _exiting;

    public TrayContext(bool showWindow)
    {
        _ = _marshal.Handle; // create the handle so background threads can BeginInvoke onto the UI thread

        var settings = AppSettings.Load();
        _state = new AppState(settings, new FanController(settings));

        _trayIcon = AppIcon.Create(SystemInformation.SmallIconSize.Width, AppIcon.Accent);
        _windowIcon = AppIcon.Create(32, AppIcon.Accent);

        var menu = new ContextMenuStrip();
        _statusItem = new ToolStripMenuItem("Starting…") { Enabled = false };
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        _autoItem = new ToolStripMenuItem("Firmware auto", null, (_, _) => _state.SelectFirmwareAuto());
        menu.Items.Add(_autoItem);
        foreach (var preset in settings.Presets)
        {
            string name = preset.Name;
            var item = new ToolStripMenuItem(name, null, (_, _) => _state.SelectPreset(name)) { Tag = name };
            _presetItems.Add(item);
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        var open = new ToolStripMenuItem("Open eGPU Fan Curve", null, (_, _) => ShowWindow());
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(open);
        _startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup());
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => Exit()));
        menu.Opening += (_, _) => UpdateMenu();

        _tray = new NotifyIcon { Icon = _trayIcon, Text = "eGPU Fan Curve", ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowWindow();
        };

        _state.SettingsChanged += UpdateMenu;
        _state.Controller.StatusChanged += status => Post(() => OnStatus(status));

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => Post(ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ExitEventName);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent, (_, _) => Post(Exit), null, Timeout.Infinite, executeOnlyOnce: true);

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionEnded += OnSessionEnded;

        try
        {
            Autostart.RefreshPath();
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not refresh autostart entry: {ex.Message}");
        }

        UpdateMenu();
        _state.Controller.Start();
        if (showWindow) ShowWindow();
    }

    private void Post(Action action)
    {
        if (_exiting || _marshal.IsDisposed) return;
        try
        {
            _marshal.BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // Handle destroyed during shutdown.
        }
    }

    private void OnStatus(FanStatus status)
    {
        if (_exiting) return;
        string summary;
        if (status.DeviceConnected)
        {
            string mode = _state.Settings.Mode == FanControlMode.Auto ? "Firmware auto" : _state.Settings.GetActivePreset().Name;
            string gpu = status.GpuTemperature is int g ? $" · GPU {g} °C" : "";
            summary = $"{status.FanRpm} RPM · {mode} · chassis {status.ChassisTemperature} °C{gpu}";
        }
        else
        {
            summary = "Core X V2 not connected";
        }
        _statusItem.Text = summary;
        string tip = $"eGPU Fan Curve\n{summary}";
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;

        if (_form is { IsDisposed: false }) _form.ShowStatus(status);

        if (status.SynapseRunning && !_synapseWarningShown)
        {
            _synapseWarningShown = true;
            _tray.ShowBalloonTip(10000, "Razer Synapse is running",
                "Synapse also controls the Core X V2 fan. Quit Synapse so eGPU Fan Curve can take over.", ToolTipIcon.Warning);
        }
    }

    private void UpdateMenu()
    {
        var settings = _state.Settings;
        _autoItem.Checked = settings.Mode == FanControlMode.Auto;
        foreach (var item in _presetItems)
            item.Checked = settings.Mode == FanControlMode.Manual &&
                string.Equals((string)item.Tag!, settings.ActivePreset, StringComparison.OrdinalIgnoreCase);
        try
        {
            _startupItem.Checked = Autostart.IsEnabled();
        }
        catch
        {
            _startupItem.Checked = false;
        }
    }

    private void ToggleStartup()
    {
        try
        {
            Autostart.Set(!Autostart.IsEnabled());
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not change autostart: {ex.Message}");
        }
        UpdateMenu();
    }

    private void ShowWindow()
    {
        if (_exiting) return;
        if (_form is null || _form.IsDisposed) _form = new MainForm(_state, _windowIcon);
        if (_state.Controller.LastStatus is { } status) _form.ShowStatus(status);
        _form.Show();
        if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
        _form.Activate();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) _state.Controller.ForceReapply();
    }

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e)
    {
        // Logoff/shutdown: hand the fan back to the firmware before the process is killed.
        _state.Controller.Stop();
    }

    private void Exit()
    {
        if (_exiting) return;
        _exiting = true;
        _state.Controller.Stop();
        _tray.Visible = false;
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _exiting = true;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionEnded -= OnSessionEnded;
            _showWait.Unregister(null);
            _showEvent.Dispose();
            _exitWait.Unregister(null);
            _exitEvent.Dispose();
            _state.Controller.Dispose();
            _form?.Dispose();
            _tray.Dispose();
            _trayIcon.Dispose();
            _windowIcon.Dispose();
            _marshal.Dispose();
        }
        base.Dispose(disposing);
    }
}
