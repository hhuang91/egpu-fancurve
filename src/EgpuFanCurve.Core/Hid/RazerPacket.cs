namespace EgpuFanCurve.Core.Hid;

/// <summary>Status byte at offset 0 of a Razer protocol response.</summary>
public enum RazerStatus : byte
{
    New = 0,
    Busy = 1,
    Ok = 2,
    Failed = 3,
    Timeout = 4,
    NotSupported = 5,
}

/// <summary>
/// Razer "protocol 25" 90-byte packet, as built by Synapse's rzDevice25._createDataSend:
/// [0] status, [1] transaction id, [2..3] remaining packets, [4] protocol type,
/// [5] data size, [6] command class, [7] command id, [8..87] arguments,
/// [88] XOR checksum of bytes 2..87, [89] reserved.
/// </summary>
public static class RazerPacket
{
    public const int Length = 90;
    public const int ArgumentsOffset = 8;
    public const int MaxArguments = 80;
    public const int ChecksumOffset = 88;

    public static byte[] Build(byte transactionId, byte dataSize, byte commandClass, byte commandId, ReadOnlySpan<byte> arguments)
    {
        if (dataSize > MaxArguments) throw new ArgumentOutOfRangeException(nameof(dataSize));
        if (arguments.Length > dataSize) throw new ArgumentException("More arguments than the declared data size.", nameof(arguments));

        var packet = new byte[Length];
        packet[1] = transactionId;
        packet[5] = dataSize;
        packet[6] = commandClass;
        packet[7] = commandId;
        arguments.CopyTo(packet.AsSpan(ArgumentsOffset));
        packet[ChecksumOffset] = Checksum(packet);
        return packet;
    }

    public static byte Checksum(ReadOnlySpan<byte> packet)
    {
        byte crc = 0;
        for (int i = 2; i < ChecksumOffset; i++) crc ^= packet[i];
        return crc;
    }
}

/// <summary>A parsed 90-byte response packet.</summary>
public sealed record RazerResponse(RazerStatus Status, byte TransactionId, byte DataSize, byte CommandClass, byte CommandId, byte[] Data)
{
    public static RazerResponse Parse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < RazerPacket.Length) throw new ArgumentException("Packet too short.", nameof(packet));
        byte size = Math.Min(packet[5], (byte)RazerPacket.MaxArguments);
        return new RazerResponse(
            (RazerStatus)packet[0],
            packet[1],
            packet[5],
            packet[6],
            packet[7],
            packet.Slice(RazerPacket.ArgumentsOffset, size).ToArray());
    }
}

public sealed class RazerCommandException(string message) : IOException(message);
