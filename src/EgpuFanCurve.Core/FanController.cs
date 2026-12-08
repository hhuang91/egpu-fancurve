using System.Diagnostics;
using EgpuFanCurve.Core.Sensors;

namespace EgpuFanCurve.Core;

/// <summary>Snapshot published after every control-loop tick.</summary>
public sealed record FanStatus
{
    public bool DeviceConnected { get; init; }
    public string? DeviceError { get; init; }
    public DeviceFanMode? DeviceMode { get; init; }
    /// <summary>Measured fan speed (it ramps toward the setpoint over a few seconds).</summary>
    public int? FanRpm { get; init; }
    /// <summary>Setpoint from the active curve; null in firmware auto mode.</summary>
    public int? TargetRpm { get; init; }
    public int? ChassisTemperature { get; init; }
    public int? GpuTemperature { get; init; }
    public string? GpuName { get; init; }
    public IReadOnlyList<GpuInfo> Gpus { get; init; } = [];
    public TempSource? ActiveSource { get; init; }
    /// <summary>The preset follows the GPU, but no GPU temperature was available, so the chassis curve is used.</summary>
    public bool SourceFallback { get; init; }
    public int MinRpm { get; init; } = 1000;
    public int MaxRpm { get; init; } = 2800;
    public bool SynapseRunning { get; init; }
}

/// <summary>
/// Background loop that does what Synapse's Core X V2 middleware does: read the chassis and GPU
/// temperatures, evaluate the active preset's curve, and send the RPM when it changes.
/// </summary>
public sealed class FanController : IDisposable
{
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan NvmlRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SynapseCheckDelay = TimeSpan.FromSeconds(10);

    private readonly AutoResetEvent _wake = new(false);
    private volatile AppSettings _settings;
    private volatile bool _stopRequested;
    private volatile bool _forceReapply;
    private Thread? _thread;

    // Owned by the controller thread.
    private CoreXV2? _device;
    private NvmlGpuSensor? _nvml;
    private DateTime _nextConnectAttempt = DateTime.MinValue;
    private DateTime _nextNvmlAttempt = DateTime.MinValue;
    private DateTime _nextSynapseCheck = DateTime.MinValue;
    private bool _synapseRunning;
    private string? _deviceError;
    private int? _lastSetRpm;
    private int _minRpm = 1000;
    private int _maxRpm = 2800;

    public FanController(AppSettings settings) => _settings = settings.Clone();

    public event Action<FanStatus>? StatusChanged;

    public FanStatus? LastStatus { get; private set; }

    public void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "egpu-fancurve controller" };
        _thread.Start();
    }

    /// <summary>Applies new settings on the next tick (which happens immediately).</summary>
    public void UpdateSettings(AppSettings settings)
    {
        _settings = settings.Clone();
        _wake.Set();
    }

    /// <summary>Re-sends mode and speed on the next tick, e.g. after resume from sleep.</summary>
    public void ForceReapply()
    {
        _forceReapply = true;
        _wake.Set();
    }

    /// <summary>Stops the loop; hands the fan back to the firmware if the settings say so.</summary>
    public void Stop()
    {
        var thread = _thread;
        if (thread is null) return;
        _stopRequested = true;
        _wake.Set();
        thread.Join(TimeSpan.FromSeconds(5));
        _thread = null;
    }

    public void Dispose()
    {
        Stop();
        _wake.Dispose();
    }

    private void Run()
    {
        Log.Info("Controller started.");
        try
        {
            while (!_stopRequested)
            {
                Tick();
                _wake.WaitOne(_settings.PollIntervalMs);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Controller loop crashed", ex);
        }
        finally
        {
            Shutdown();
        }
    }

    private void Shutdown()
    {
        if (_device is not null && _settings.RestoreAutoOnExit)
        {
            try
            {
                _device.ReleaseToFirmware();
                Log.Info("Fan handed back to firmware auto.");
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not restore firmware auto: {ex.Message}");
            }
        }
        DisposeDevice();
        _nvml?.Dispose();
        _nvml = null;
        Log.Info("Controller stopped.");
    }

    private void Tick()
    {
        var settings = _settings;
        var now = DateTime.UtcNow;

        if (now >= _nextSynapseCheck)
        {
            _synapseRunning = IsSynapseRunning();
            _nextSynapseCheck = now + SynapseCheckDelay;
        }

        var (gpuTemp, gpuName) = ReadGpu(settings, now);
        var status = new FanStatus
        {
            GpuTemperature = gpuTemp,
            GpuName = gpuName,
            Gpus = _nvml?.Gpus ?? [],
            SynapseRunning = _synapseRunning,
            MinRpm = _minRpm,
            MaxRpm = _maxRpm,
        };

        if (_device is null && now >= _nextConnectAttempt) Connect(now);
        if (_device is null)
        {
            Publish(status with { DeviceConnected = false, DeviceError = _deviceError });
            return;
        }

        try
        {
            var temps = _device.GetTemperatures();
            int? chassis = temps.Count > 0 ? temps[0] : null;
            var deviceMode = _device.GetDeviceMode();
            var mode = _device.GetFanMode();
            int rpm = _device.GetFanSpeed();
            int? target = null;
            TempSource? source = null;
            bool fallback = false;

            if (_forceReapply)
            {
                _forceReapply = false;
                _lastSetRpm = null;
            }

            if (settings.Mode == FanControlMode.Auto)
            {
                // Manual fan control exists only in driver mode, so releasing driver mode hands the fan back.
                if (deviceMode != DeviceMode.Normal)
                {
                    _device.ReleaseToFirmware();
                    mode = _device.GetFanMode();
                    Log.Info("Fan mode -> firmware auto.");
                }
                _lastSetRpm = null;
            }
            else
            {
                var preset = settings.GetActivePreset();
                source = preset.Source;
                double? temperature = source == TempSource.Gpu ? gpuTemp : chassis;
                if (temperature is null && source == TempSource.Gpu && chassis is not null)
                {
                    source = TempSource.Chassis;
                    temperature = chassis;
                    fallback = true;
                }

                // The enclosure can fall back to normal device mode (fan in firmware auto), e.g. after the PC
                // reboots; TakeManualControl re-enters driver mode before switching the fan to manual.
                if (deviceMode != DeviceMode.Driver || mode != DeviceFanMode.Manual)
                {
                    _device.TakeManualControl();
                    mode = DeviceFanMode.Manual;
                    _lastSetRpm = null;
                    Log.Info($"Fan mode -> manual (preset {preset.Name}).");
                }

                if (temperature is not null)
                {
                    int? curveRpm = FanCurve.Evaluate(temperature.Value, preset.CurveFor(source.Value), source.Value);
                    if (curveRpm is not null)
                    {
                        target = Math.Clamp(curveRpm.Value, _minRpm, _maxRpm);
                        // The speed read back is the measured RPM, which ramps toward the setpoint,
                        // so (like Synapse) only send when the target changes. A device reset shows
                        // up as a mode change above, which clears _lastSetRpm.
                        if (_lastSetRpm != target)
                        {
                            _device.SetFanSpeed(target.Value);
                            Log.Info($"{preset.Name}/{source}: {temperature:0.#} °C -> {target} RPM");
                            _lastSetRpm = target;
                        }
                    }
                }
            }

            _deviceError = null;
            Publish(status with
            {
                DeviceConnected = true,
                DeviceMode = mode,
                FanRpm = rpm,
                TargetRpm = target,
                ChassisTemperature = chassis,
                ActiveSource = source,
                SourceFallback = fallback,
            });
        }
        catch (Exception ex)
        {
            Log.Warn($"Device communication failed: {ex.Message}");
            _deviceError = ex.Message;
            DisposeDevice();
            _nextConnectAttempt = now + ReconnectDelay;
            Publish(status with { DeviceConnected = false, DeviceError = _deviceError });
        }
    }

    private void Connect(DateTime now)
    {
        _nextConnectAttempt = now + ReconnectDelay;
        try
        {
            _device = CoreXV2.TryOpen();
            if (_device is null)
            {
                _deviceError = "Razer Core X V2 not found.";
                return;
            }
            var (min, max) = _device.GetFanRange();
            if (min > 0 && max > min)
            {
                _minRpm = min;
                _maxRpm = max;
            }
            _lastSetRpm = null;
            _deviceError = null;
            Log.Info($"Connected to Razer Core X V2 (fan range {_minRpm}-{_maxRpm} RPM).");
        }
        catch (Exception ex)
        {
            _deviceError = ex.Message;
            Log.Warn($"Could not open Razer Core X V2: {ex.Message}");
            DisposeDevice();
        }
    }

    private (int? Temperature, string? Name) ReadGpu(AppSettings settings, DateTime now)
    {
        if (_nvml is null && now >= _nextNvmlAttempt)
        {
            _nextNvmlAttempt = now + NvmlRetryDelay;
            _nvml = NvmlGpuSensor.TryCreate();
        }
        if (_nvml is null) return (null, null);

        var gpu = _nvml.Resolve(settings.GpuSelector);
        int? temp = gpu is null ? null : _nvml.GetTemperature(gpu);
        if (temp is null && now >= _nextNvmlAttempt)
        {
            // The eGPU may have been (re)connected since NVML enumerated devices; re-initialise later.
            _nvml.Dispose();
            _nvml = null;
        }
        return (temp, gpu?.Name);
    }

    private void Publish(FanStatus status)
    {
        LastStatus = status;
        try
        {
            StatusChanged?.Invoke(status);
        }
        catch (Exception ex)
        {
            Log.Warn($"Status handler failed: {ex.Message}");
        }
    }

    private void DisposeDevice()
    {
        _device?.Dispose();
        _device = null;
    }

    private static bool IsSynapseRunning()
    {
        var processes = Process.GetProcessesByName("RazerAppEngine");
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }
}
