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

/// <summary>Razer device modes (standard commands 0x00/0x04 and 0x00/0x84).</summary>
public enum DeviceMode : byte
{
    /// <summary>
    /// Default mode, which the enclosure can fall back to (it did after the PC crashed and rebooted). The firmware
    /// runs the fan and rejects every thermal set command with status Failed, even setting the fan mode to auto.
    /// </summary>
    Normal = 0,
    /// <summary>Host software is in control; Synapse switches to it on connect. Needed for manual fan control.</summary>
    Driver = 3,
}

/// <summary>
/// Thermal commands of the Razer Core X V2 (USB VID 0x1532, PID 0x0F51), recovered from
/// Synapse's rzDevice25FiverV2 device class and the shared thermal command table (class 0x0D),
/// plus the standard device-mode commands (class 0x00) that the thermal set commands depend on.
/// </summary>
public sealed class CoreXV2 : IDisposable
{
    public const ushort VendorId = 0x1532;
    public const ushort ProductId = 0x0F51;

    private const byte StandardClass = 0x00;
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

    /// <summary>Current device mode (command 0x00/0x84; the reply carries the mode in its first byte).</summary>
    public DeviceMode GetDeviceMode()
    {
        var r = _hid.Transact(2, StandardClass, 0x84, []);
        Require(r, 1);
        return (DeviceMode)r.Data[0];
    }

    /// <summary>Sets the device mode (command 0x00/0x04, arguments [mode, 0]).</summary>
    public void SetDeviceMode(DeviceMode mode) =>
        _hid.Transact(2, StandardClass, 0x04, [(byte)mode, 0]);

    /// <summary>
    /// Switches the fan to manual so <see cref="SetFanSpeed"/> takes effect. The firmware accepts this only in
    /// driver mode, which the enclosure does not keep (see <see cref="DeviceMode.Normal"/>), so driver mode is
    /// entered first if needed.
    /// </summary>
    public void TakeManualControl()
    {
        if (GetDeviceMode() != DeviceMode.Driver) SetDeviceMode(DeviceMode.Driver);
        SetFanMode(DeviceFanMode.Manual);
    }

    /// <summary>
    /// Hands the fan back to the firmware: fan mode auto, then normal device mode (what Synapse does on exit; normal
    /// mode alone also returns the fan to auto). In normal mode the firmware already runs the fan and rejects set
    /// commands, so there is nothing to do.
    /// </summary>
    public void ReleaseToFirmware()
    {
        if (GetDeviceMode() == DeviceMode.Normal) return;
        if (GetFanMode() == DeviceFanMode.Manual) SetFanMode(DeviceFanMode.Auto);
        SetDeviceMode(DeviceMode.Normal);
    }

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
