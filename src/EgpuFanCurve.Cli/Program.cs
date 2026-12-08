using System.Diagnostics;
using EgpuFanCurve.Core;
using EgpuFanCurve.Core.Sensors;

const string Usage = """
    egpu-fancurve-cli - Razer Core X V2 fan control

    Usage:
      egpu-fancurve-cli status          Show fan mode, speed, range and temperatures
      egpu-fancurve-cli gpus            List NVIDIA GPUs and their temperatures
      egpu-fancurve-cli set-rpm <rpm>   Switch to manual mode and hold a fixed speed
      egpu-fancurve-cli auto            Hand the fan back to the enclosure firmware
      egpu-fancurve-cli run             Run the fan curve from settings.json until Ctrl+C

    Don't run these while the eGPU Fan Curve tray app is running; both would drive the fan.
    """;

Console.OutputEncoding = System.Text.Encoding.UTF8; // for "°C"
string command = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
try
{
    return command switch
    {
        "status" => Status(),
        "gpus" => Gpus(),
        "set-rpm" => SetRpm(args),
        "auto" => WithDevice(device =>
        {
            device.ReleaseToFirmware();
            Console.WriteLine($"Fan mode: {device.GetFanMode()}, device mode: {device.GetDeviceMode()}");
        }),
        "run" => RunCurve(),
        "help" or "-h" or "--help" or "/?" => PrintUsage(0),
        _ => PrintUsage(2),
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}

static int PrintUsage(int code)
{
    Console.WriteLine(Usage);
    return code;
}

static int WithDevice(Action<CoreXV2> action)
{
    using var device = CoreXV2.TryOpen();
    if (device is null)
    {
        Console.Error.WriteLine("Razer Core X V2 not found.");
        return 1;
    }
    action(device);
    return 0;
}

static int Status() => WithDevice(device =>
{
    var (min, max) = device.GetFanRange();
    Console.WriteLine($"Device       : Razer Core X V2 ({device.DevicePath})");
    Console.WriteLine($"Device mode  : {device.GetDeviceMode()}");
    Console.WriteLine($"Fan mode     : {device.GetFanMode()}");
    Console.WriteLine($"Fan speed    : {device.GetFanSpeed()} RPM (range {min}-{max})");
    Console.WriteLine($"Chassis temp : {string.Join(", ", device.GetTemperatures().Select(t => $"{t} °C"))}");
    using var nvml = NvmlGpuSensor.TryCreate();
    var gpu = nvml?.Resolve(AppSettings.Load().GpuSelector);
    Console.WriteLine(gpu is null
        ? "GPU temp     : unavailable"
        : $"GPU temp     : {nvml!.GetTemperature(gpu)} °C ({gpu.Name})");
    if (Process.GetProcessesByName("RazerAppEngine").Length > 0)
        Console.WriteLine("Note         : Razer Synapse is running and also controls this fan.");
});

static int Gpus()
{
    using var nvml = NvmlGpuSensor.TryCreate();
    if (nvml is null)
    {
        Console.Error.WriteLine("NVML not available (no NVIDIA driver?).");
        return 1;
    }
    var selected = nvml.Resolve(AppSettings.Load().GpuSelector);
    foreach (var gpu in nvml.Gpus)
    {
        string mark = gpu == selected ? "*" : " ";
        Console.WriteLine($"{mark} {gpu.Name,-40} {nvml.GetTemperature(gpu),3} °C  {gpu.Uuid}");
    }
    Console.WriteLine("* = GPU used for GPU-temperature curves");
    return 0;
}

static int SetRpm(string[] args)
{
    if (args.Length < 2 || !int.TryParse(args[1], out int rpm))
    {
        Console.Error.WriteLine("usage: egpu-fancurve-cli set-rpm <rpm>");
        return 2;
    }
    return WithDevice(device =>
    {
        var (min, max) = device.GetFanRange();
        int clamped = Math.Clamp(rpm, min, max);
        device.TakeManualControl();
        device.SetFanSpeed(clamped);
        Console.WriteLine($"Fan mode: {device.GetFanMode()}, target: {clamped} RPM" +
            (clamped != rpm ? $" (clamped to {min}-{max})" : "") +
            $", currently {device.GetFanSpeed()} RPM (the fan ramps over a few seconds).");
    });
}

static int RunCurve()
{
    var settings = AppSettings.Load();
    Log.Sink = Console.WriteLine;
    using var controller = new FanController(settings);
    using var done = new ManualResetEventSlim();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        done.Set();
    };
    controller.StatusChanged += s =>
    {
        string line = s.DeviceConnected
            ? $"fan {s.FanRpm} RPM (target {s.TargetRpm?.ToString() ?? "-"}), mode {s.DeviceMode}, chassis {s.ChassisTemperature} °C, GPU {s.GpuTemperature?.ToString() ?? "-"} °C"
            : $"device not connected: {s.DeviceError}";
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} {line}");
    };
    Console.WriteLine($"Running preset '{settings.GetActivePreset().Name}' ({settings.Mode}). Ctrl+C to stop.");
    controller.Start();
    done.Wait();
    controller.Stop();
    return 0;
}
