using EgpuFanCurve.Core.Hid;

namespace EgpuFanCurve.Core;

/// <summary>Fan mode values used by the Core X V2 thermal commands.</summary>
public enum DeviceFanMode : byte
{
    /// <summary>The enclosure's firmware controls the fan.</summary>
    Auto = 0,
    /// <summary>The host sets the fan speed (what Synapse uses for fan curves).</summary>
    Manual = 1,
    ForceAuto = 2,
}

/// <summary>
/// Thermal commands of the Razer Core X V2 (USB VID 0x1532, PID 0x0F51), recovered from
/// Synapse's rzDevice25FiverV2 device class and the shared thermal command table (class 0x0D).
/// </summary>
public sealed class CoreXV2 : IDisposable
{
    public const ushort VendorId = 0x1532;
    public const ushort ProductId = 0x0F51;

    private const byte ThermalClass = 0x0D;
    private const byte FanClassId = 0;
    private const byte FanId = 6; // "Fan2" in Synapse's fan enum; the device reports a single fan with id 6.

    private readonly RazerHidDevice _hid;

    private CoreXV2(RazerHidDevice hid) => _hid = hid;

    public string DevicePath => _hid.Path;

    /// <summary>Opens the device's command interface (MI_00), or returns null when not connected.</summary>
    public static CoreXV2? TryOpen()
    {
        var hid = RazerHidDevice.Open($"vid_{VendorId:x4}&pid_{ProductId:x4}&mi_00");
        return hid is null ? null : new CoreXV2(hid);
    }

    /// <summary>Measured fan speed in RPM (command 0x0D/0x81); it ramps toward a new setpoint over a few seconds.</summary>
    public int GetFanSpeed()
    {
        var r = _hid.Transact(6, ThermalClass, 0x81, [FanClassId, FanId]);
        Require(r, 4);
        return (r.Data[2] << 8) | r.Data[3];
    }

    /// <summary>Sets the fan speed in RPM (command 0x0D/0x01, big-endian 16-bit value).</summary>
    public void SetFanSpeed(int rpm)
    {
        if (rpm is < 0 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(rpm));
        _hid.Transact(6, ThermalClass, 0x01, [FanClassId, FanId, (byte)(rpm >> 8), (byte)(rpm & 0xFF)]);
    }

    /// <summary>Current fan mode (command 0x0D/0x82).</summary>
    public DeviceFanMode GetFanMode()
    {
        var r = _hid.Transact(4, ThermalClass, 0x82, [FanClassId, FanId]);
        Require(r, 3);
        return (DeviceFanMode)r.Data[2];
    }

    /// <summary>Sets the fan mode (command 0x0D/0x02).</summary>
    public void SetFanMode(DeviceFanMode mode) =>
        _hid.Transact(6, ThermalClass, 0x02, [FanClassId, FanId, (byte)mode]);

    /// <summary>Supported fan speed range in RPM (command 0x0D/0x83, bytes 6 and 10 in units of 100 RPM).</summary>
    public (int Min, int Max) GetFanRange()
    {
        var r = _hid.Transact(12, ThermalClass, 0x83, [FanId]);
        Require(r, 11);
        return (r.Data[6] * 100, r.Data[10] * 100);
    }

    /// <summary>Chassis temperature sensor readings in °C (command 0x0D/0x85).</summary>
    public IReadOnlyList<int> GetTemperatures()
    {
        var r = _hid.Transact(80, ThermalClass, 0x85, []);
        Require(r, 1);
        int count = Math.Min(r.Data[0], r.Data.Length - 1);
        var temps = new int[count];
        for (int i = 0; i < count; i++) temps[i] = r.Data[1 + i];
        return temps;
    }

    private static void Require(RazerResponse response, int length)
    {
        if (response.Data.Length < length)
            throw new RazerCommandException($"Response to 0x{response.CommandClass:X2}/0x{response.CommandId:X2} is too short ({response.Data.Length} bytes).");
    }

    public void Dispose() => _hid.Dispose();
}
