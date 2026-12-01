using EgpuFanCurve.Core;
using EgpuFanCurve.Core.Sensors;

namespace EgpuFanCurve;

/// <summary>Status, mode/preset selection, curve editor and options.</summary>
internal sealed class MainForm : Form
{
    private readonly AppState _state;
    private readonly Label _fanValue = ValueLabel();
    private readonly Label _chassisValue = ValueLabel();
    private readonly Label _gpuValue = ValueLabel();
    private readonly Label _deviceValue = ValueLabel();
    private readonly Label _warning;
    private readonly RadioButton _autoRadio;
    private readonly List<RadioButton> _presetRadios = [];
    private readonly GroupBox _curveGroup;
    private readonly RadioButton _sourceGpu;
    private readonly RadioButton _sourceChassis;
    private readonly CurveEditor _editor = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 6) };
    private readonly ComboBox _gpuCombo;
    private readonly CheckBox _startupCheck;
    private readonly CheckBox _restoreCheck;
    private IReadOnlyList<GpuInfo> _gpuList = [];
    private bool _updating;

    public MainForm(AppState state, Icon icon)
    {
        _state = state;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        Text = "eGPU Fan Curve — Razer Core X V2";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(700, 800);
        MinimumSize = new Size(600, 700);

        // Status
        var statusTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true };
        statusTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        statusTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddRow(statusTable, "Fan speed", _fanValue);
        AddRow(statusTable, "Chassis temperature", _chassisValue);
        AddRow(statusTable, "GPU temperature", _gpuValue);
        AddRow(statusTable, "Enclosure", _deviceValue);
        _fanValue.Font = new Font(Font.FontFamily, Font.Size * 1.35f, FontStyle.Bold);
        var statusGroup = Group("Status", statusTable);

        _warning = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(160, 60, 0),
            Padding = new Padding(4, 2, 4, 4),
            Visible = false,
        };

        // Mode / presets
        var modeFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        _autoRadio = new RadioButton { Text = "Firmware auto", AutoSize = true, Margin = new Padding(3, 3, 18, 3) };
        _autoRadio.CheckedChanged += (_, _) =>
        {
            if (!_updating && _autoRadio.Checked) _state.SelectFirmwareAuto();
        };
        modeFlow.Controls.Add(_autoRadio);
        foreach (var preset in _state.Settings.Presets)
        {
            var radio = new RadioButton { Text = preset.Name, Tag = preset.Name, AutoSize = true, Margin = new Padding(3, 3, 12, 3) };
            radio.CheckedChanged += (_, _) =>
            {
                if (!_updating && radio.Checked) _state.SelectPreset((string)radio.Tag!);
            };
            _presetRadios.Add(radio);
            modeFlow.Controls.Add(radio);
        }
        var modeGroup = Group("Fan control", modeFlow);

        // Curve
        var sourceFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        sourceFlow.Controls.Add(new Label { Text = "Curve follows:", AutoSize = true, Margin = new Padding(3, 6, 6, 3) });
        _sourceGpu = new RadioButton { Text = "GPU temperature", AutoSize = true };
        _sourceChassis = new RadioButton { Text = "Chassis temperature", AutoSize = true, Margin = new Padding(12, 3, 3, 3) };
        _sourceGpu.CheckedChanged += (_, _) => OnSourceChanged(_sourceGpu, TempSource.Gpu);
        _sourceChassis.CheckedChanged += (_, _) => OnSourceChanged(_sourceChassis, TempSource.Chassis);
        sourceFlow.Controls.Add(_sourceGpu);
        sourceFlow.Controls.Add(_sourceChassis);

        _editor.PointsCommitted += (_, _) =>
            _state.Change(s => s.GetActivePreset().SetCurve(_editor.Source, _editor.Points));

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(new Label
        {
            Text = "Drag points to edit · double-click to add · right-click to remove",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Anchor = AnchorStyles.Left,
        }, 0, 0);
        var resetButton = new Button { Text = "Reset preset", AutoSize = true, Anchor = AnchorStyles.Right };
        resetButton.Click += (_, _) => ResetPreset();
        footer.Controls.Add(resetButton, 1, 0);

        var curveTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        curveTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        curveTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        curveTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        curveTable.Controls.Add(sourceFlow, 0, 0);
        curveTable.Controls.Add(_editor, 0, 1);
        curveTable.Controls.Add(footer, 0, 2);
        _curveGroup = new GroupBox { Text = "Fan curve", Dock = DockStyle.Fill, Padding = new Padding(8) };
        _curveGroup.Controls.Add(curveTable);

        // Options
        var optionsTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true };
        optionsTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        optionsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _gpuCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        _gpuCombo.SelectionChangeCommitted += (_, _) => OnGpuSelected();
        AddRow(optionsTable, "GPU for GPU curves", _gpuCombo);
        _startupCheck = new CheckBox { Text = "Start with Windows", AutoSize = true };
        _startupCheck.CheckedChanged += (_, _) => OnStartupChanged();
        _restoreCheck = new CheckBox { Text = "Hand the fan back to firmware auto when this app exits", AutoSize = true };
        _restoreCheck.CheckedChanged += (_, _) =>
        {
            if (!_updating) _state.Change(s => s.RestoreAutoOnExit = _restoreCheck.Checked);
        };
        var checks = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        _startupCheck.Margin = new Padding(3, 3, 24, 3);
        checks.Controls.Add(_startupCheck);
        checks.Controls.Add(_restoreCheck);
        optionsTable.Controls.Add(checks, 0, optionsTable.RowCount);
        optionsTable.SetColumnSpan(checks, 2);
        optionsTable.RowCount++;
        var optionsGroup = Group("Options", optionsTable);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(10) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); // follow the window width so text wraps
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(statusGroup, 0, 0);
        root.Controls.Add(_warning, 0, 1);
        root.Controls.Add(modeGroup, 0, 2);
        root.Controls.Add(_curveGroup, 0, 3);
        root.Controls.Add(optionsGroup, 0, 4);
        Controls.Add(root);

        _state.SettingsChanged += OnSettingsChanged;
        RefreshFromSettings();
        PopulateGpus([]);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true; // keep running in the tray
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _state.SettingsChanged -= OnSettingsChanged;
        base.OnFormClosed(e);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _updating = true;
        _startupCheck.Checked = Autostart.IsEnabled();
        _updating = false;
    }

    public void ShowStatus(FanStatus status)
    {
        var settings = _state.Settings;
        var preset = settings.GetActivePreset();

        if (!status.DeviceConnected)
        {
            _fanValue.Text = "—";
            _chassisValue.Text = "—";
            _deviceValue.Text = $"Not connected — {status.DeviceError ?? "searching…"}";
        }
        else
        {
            int rpm = status.FanRpm ?? 0;
            _fanValue.Text = status.TargetRpm is int target && Math.Abs(target - rpm) > 30
                ? $"{rpm} RPM  →  {target} RPM"
                : $"{rpm} RPM";
            _chassisValue.Text = status.ChassisTemperature is int c ? $"{c} °C" : "—";
            string control = status.DeviceMode switch
            {
                DeviceFanMode.Manual when settings.Mode == FanControlMode.Manual => $"following the {preset.Name} curve",
                DeviceFanMode.Auto => "firmware auto",
                var mode => mode?.ToString() ?? "unknown",
            };
            _deviceValue.Text = $"Connected · {control} · range {status.MinRpm}–{status.MaxRpm} RPM";
        }
        _gpuValue.Text = status.GpuTemperature is int gpu
            ? $"{gpu} °C   ({status.GpuName})"
            : status.GpuName is null ? "unavailable" : $"unavailable ({status.GpuName})";

        var warnings = new List<string>();
        if (status.SynapseRunning)
            warnings.Add("⚠ Razer Synapse is running and also drives this fan. Quit it (and turn off its autostart) so the two don't fight.");
        if (status.SourceFallback)
            warnings.Add("⚠ GPU temperature unavailable — using this preset's chassis curve instead.");
        _warning.Text = string.Join(Environment.NewLine, warnings);
        _warning.Visible = warnings.Count > 0;

        _editor.SetRange(status.MinRpm, status.MaxRpm);
        double? liveTemp = preset.Source == TempSource.Gpu ? status.GpuTemperature : status.ChassisTemperature;
        bool markerActive = settings.Mode == FanControlMode.Manual && status.ActiveSource == preset.Source;
        _editor.SetLive(liveTemp, status.TargetRpm, markerActive);

        if (!status.Gpus.Select(g => g.Uuid).SequenceEqual(_gpuList.Select(g => g.Uuid)))
            PopulateGpus(status.Gpus);
    }

    private void OnSettingsChanged()
    {
        if (!IsDisposed) RefreshFromSettings();
    }

    private void RefreshFromSettings()
    {
        _updating = true;
        try
        {
            var settings = _state.Settings;
            var preset = settings.GetActivePreset();
            if (settings.Mode == FanControlMode.Auto) _autoRadio.Checked = true;
            foreach (var radio in _presetRadios)
                if (settings.Mode == FanControlMode.Manual && Equals(radio.Tag, preset.Name)) radio.Checked = true;

            _curveGroup.Text = settings.Mode == FanControlMode.Auto
                ? $"Fan curve — {preset.Name} (inactive while firmware auto is selected)"
                : $"Fan curve — {preset.Name}";
            _sourceGpu.Checked = preset.Source == TempSource.Gpu;
            _sourceChassis.Checked = preset.Source == TempSource.Chassis;
            _editor.SetCurve(preset.CurveFor(preset.Source), preset.Source);
            _restoreCheck.Checked = settings.RestoreAutoOnExit;
            _startupCheck.Checked = Autostart.IsEnabled();
        }
        finally
        {
            _updating = false;
        }
    }

    private void OnSourceChanged(RadioButton radio, TempSource source)
    {
        if (_updating || !radio.Checked) return;
        _state.Change(s => s.GetActivePreset().Source = source);
    }

    private void ResetPreset()
    {
        var preset = _state.Settings.GetActivePreset();
        var answer = MessageBox.Show(this, $"Reset the {preset.Name} preset's GPU and chassis curves to their defaults?",
            "Reset preset", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK) return;
        var defaults = AppSettings.DefaultPresets()
            .FirstOrDefault(p => p.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase));
        if (defaults is null) return;
        _state.Change(s =>
        {
            var active = s.GetActivePreset();
            active.Source = defaults.Source;
            active.Gpu = defaults.Gpu;
            active.Chassis = defaults.Chassis;
        });
    }

    private void PopulateGpus(IReadOnlyList<GpuInfo> gpus)
    {
        _gpuList = gpus;
        _updating = true;
        try
        {
            _gpuCombo.Items.Clear();
            _gpuCombo.Items.Add("Automatic (first non-laptop NVIDIA GPU)");
            foreach (var gpu in gpus) _gpuCombo.Items.Add(gpu.Name);
            string selector = _state.Settings.GpuSelector;
            int index = 0;
            for (int i = 0; i < gpus.Count; i++)
                if (gpus[i].Uuid.Equals(selector, StringComparison.OrdinalIgnoreCase)) index = i + 1;
            if (index == 0 && !string.IsNullOrEmpty(selector))
            {
                _gpuCombo.Items.Add($"{selector} (not found)");
                index = _gpuCombo.Items.Count - 1;
            }
            _gpuCombo.SelectedIndex = index;
        }
        finally
        {
            _updating = false;
        }
    }

    private void OnGpuSelected()
    {
        int index = _gpuCombo.SelectedIndex;
        string selector = index >= 1 && index <= _gpuList.Count ? _gpuList[index - 1].Uuid : index == 0 ? "" : _state.Settings.GpuSelector;
        _state.Change(s => s.GpuSelector = selector);
    }

    private void OnStartupChanged()
    {
        if (_updating) return;
        try
        {
            Autostart.Set(_startupCheck.Checked);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not change the startup setting: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static Label ValueLabel() => new() { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(8, 3, 3, 3) };

    private static void AddRow(TableLayoutPanel table, string caption, Control value)
    {
        int row = table.RowCount;
        table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label
        {
            Text = caption,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(3, 3, 3, 3),
        }, 0, row);
        table.Controls.Add(value, 1, row);
    }

    private static GroupBox Group(string title, Control content)
    {
        var group = new GroupBox
        {
            Text = title,
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8),
        };
        group.Controls.Add(content);
        return group;
    }
}
