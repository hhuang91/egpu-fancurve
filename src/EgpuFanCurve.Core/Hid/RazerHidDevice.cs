using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EgpuFanCurve.Core.Hid;

/// <summary>
/// Request/response transport over HID feature reports (report id 0, 90-byte payload),
/// matching Synapse's "hid.sendFeatureReport" / "hid.getFeatureReport" for protocol 25.
/// </summary>
public sealed class RazerHidDevice : IDisposable
{
    private const int ReportLength = 1 + RazerPacket.Length; // report id + packet
    private const int MaxSends = 3;
    private const int MaxPolls = 15;
    private const int FirstPollDelayMs = 8;
    private const int PollDelayMs = 10;

    private readonly SafeFileHandle _handle;
    private readonly object _gate = new();
    private byte _transactionId;

    public string Path { get; }

    private RazerHidDevice(SafeFileHandle handle, string path)
    {
        _handle = handle;
        Path = path;
    }

    /// <summary>Opens the HID collection whose interface path contains <paramref name="pathFragment"/>.</summary>
    public static RazerHidDevice? Open(string pathFragment)
    {
        foreach (var path in HidNative.EnumerateHidPaths())
        {
            if (!path.Contains(pathFragment, StringComparison.OrdinalIgnoreCase)) continue;

            // Desired access 0: keyboard collections are opened exclusively by Windows,
            // but feature reports still work on a handle without read/write access.
            var handle = HidNative.CreateFile(path, 0, HidNative.FileShareRead | HidNative.FileShareWrite,
                IntPtr.Zero, HidNative.OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                continue;
            }

            if (FeatureReportLength(handle) < ReportLength)
            {
                handle.Dispose();
                continue;
            }
            return new RazerHidDevice(handle, path);
        }
        return null;
    }

    private static int FeatureReportLength(SafeFileHandle handle)
    {
        if (!HidNative.HidD_GetPreparsedData(handle, out var preparsed)) return 0;
        try
        {
            return HidNative.HidP_GetCaps(preparsed, out var caps) == HidNative.HidpStatusSuccess
                ? caps.FeatureReportByteLength
                : 0;
        }
        finally
        {
            HidNative.HidD_FreePreparsedData(preparsed);
        }
    }

    /// <summary>Sends one command and waits for its matching response.</summary>
    public RazerResponse Transact(byte dataSize, byte commandClass, byte commandId, ReadOnlySpan<byte> arguments)
    {
        var args = arguments.ToArray();
        lock (_gate)
        {
            RazerStatus? lastStatus = null;
            for (int send = 0; send < MaxSends; send++)
            {
                byte txn = NextTransactionId();
                var report = new byte[ReportLength];
                RazerPacket.Build(txn, dataSize, commandClass, commandId, args).CopyTo(report, 1);

                if (!HidNative.HidD_SetFeature(_handle, report, report.Length))
                    throw new IOException($"Sending to the device failed: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");

                for (int poll = 0; poll < MaxPolls; poll++)
                {
                    Thread.Sleep(poll == 0 ? FirstPollDelayMs : PollDelayMs);
                    var buffer = new byte[ReportLength];
                    if (!HidNative.HidD_GetFeature(_handle, buffer, buffer.Length))
                        throw new IOException($"Reading from the device failed: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");

                    var response = RazerResponse.Parse(buffer.AsSpan(1));
                    if (response.TransactionId != txn || response.CommandClass != commandClass || response.CommandId != commandId)
                        break; // stale or foreign response: resend
                    lastStatus = response.Status;
                    switch (response.Status)
                    {
                        case RazerStatus.Ok:
                            return response;
                        case RazerStatus.Busy:
                            continue;
                        case RazerStatus.NotSupported:
                            throw new RazerCommandException($"Command 0x{commandClass:X2}/0x{commandId:X2} is not supported by the device.");
                    }
                    break; // New / Failed / Timeout: resend
                }
            }
            throw new RazerCommandException(lastStatus == RazerStatus.Failed
                ? $"The device rejected command 0x{commandClass:X2}/0x{commandId:X2} (status: Failed)."
                : $"No valid response to command 0x{commandClass:X2}/0x{commandId:X2} (last status: {lastStatus?.ToString() ?? "none"}).");
        }
    }

    private byte NextTransactionId()
    {
        // Synapse cycles transaction ids 0..30.
        byte id = _transactionId;
        _transactionId = (byte)((_transactionId + 1) % 31);
        return id;
    }

    public void Dispose() => _handle.Dispose();
}
