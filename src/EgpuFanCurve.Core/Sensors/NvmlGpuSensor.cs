using System.Runtime.InteropServices;
using System.Text;

namespace EgpuFanCurve.Core.Sensors;

public sealed record GpuInfo(string Uuid, string Name);

/// <summary>Reads NVIDIA GPU temperatures through NVML (nvml.dll ships with the NVIDIA driver).</summary>
public sealed class NvmlGpuSensor : IDisposable
{
    private const int NvmlSuccess = 0;
    private const int NvmlTemperatureGpu = 0;
    private const int BufferSize = 96;

    private bool _disposed;

    public IReadOnlyList<GpuInfo> Gpus { get; private set; } = [];

    private NvmlGpuSensor() { }

    /// <summary>Initialises NVML, or returns null when no NVIDIA driver is available.</summary>
    public static NvmlGpuSensor? TryCreate()
    {
        try
        {
            if (nvmlInit_v2() != NvmlSuccess) return null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }

        var sensor = new NvmlGpuSensor();
        sensor.Gpus = sensor.Enumerate();
        return sensor;
    }

    private List<GpuInfo> Enumerate()
    {
        var gpus = new List<GpuInfo>();
        if (nvmlDeviceGetCount_v2(out uint count) != NvmlSuccess) return gpus;
        for (uint i = 0; i < count; i++)
        {
            if (nvmlDeviceGetHandleByIndex_v2(i, out var device) != NvmlSuccess) continue;
            var name = new byte[BufferSize];
            var uuid = new byte[BufferSize];
            if (nvmlDeviceGetUUID(device, uuid, BufferSize) != NvmlSuccess) continue;
            nvmlDeviceGetName(device, name, BufferSize);
            gpus.Add(new GpuInfo(CString(uuid), CString(name)));
        }
        return gpus;
    }

    /// <summary>
    /// Picks the GPU for <paramref name="selector"/> (a UUID or name fragment). An empty selector
    /// picks the first GPU that is not a laptop GPU, i.e. the one in the enclosure.
    /// </summary>
    public GpuInfo? Resolve(string? selector)
    {
        if (!string.IsNullOrWhiteSpace(selector))
        {
            return Gpus.FirstOrDefault(g => g.Uuid.Equals(selector, StringComparison.OrdinalIgnoreCase))
                ?? Gpus.FirstOrDefault(g => g.Name.Contains(selector, StringComparison.OrdinalIgnoreCase));
        }
        return Gpus.FirstOrDefault(g => !g.Name.Contains("Laptop", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Core temperature in °C, or null when the GPU is not reachable.</summary>
    public int? GetTemperature(GpuInfo gpu)
    {
        if (nvmlDeviceGetHandleByUUID(gpu.Uuid, out var device) != NvmlSuccess) return null;
        if (nvmlDeviceGetTemperature(device, NvmlTemperatureGpu, out uint temp) != NvmlSuccess) return null;
        return (int)temp;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        nvmlShutdown();
    }

    private static string CString(byte[] buffer)
    {
        int end = Array.IndexOf(buffer, (byte)0);
        return Encoding.UTF8.GetString(buffer, 0, end < 0 ? buffer.Length : end);
    }

    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlShutdown();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetCount_v2(out uint deviceCount);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll", CharSet = CharSet.Ansi, BestFitMapping = false)] private static extern int nvmlDeviceGetHandleByUUID(string uuid, out IntPtr device);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUUID(IntPtr device, byte[] uuid, uint length);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);
}
