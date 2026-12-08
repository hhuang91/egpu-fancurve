using EgpuFanCurve.Core.Hid;

namespace EgpuFanCurve.Tests;

public class RazerPacketTests
{
    [Fact]
    public void BuildsGetFanSpeedPacket()
    {
        var packet = RazerPacket.Build(transactionId: 3, dataSize: 6, commandClass: 0x0D, commandId: 0x81, [0x00, 0x06]);

        Assert.Equal(90, packet.Length);
        Assert.Equal(0x00, packet[0]); // status: new command
        Assert.Equal(3, packet[1]);    // transaction id
        Assert.Equal(6, packet[5]);    // data size
        Assert.Equal(0x0D, packet[6]); // command class
        Assert.Equal(0x81, packet[7]); // command id
        Assert.Equal(0x00, packet[8]);
        Assert.Equal(0x06, packet[9]);
        // XOR of bytes 2..87 = 0x06 ^ 0x0D ^ 0x81 ^ 0x06
        Assert.Equal(0x06 ^ 0x0D ^ 0x81 ^ 0x06, packet[88]);
        Assert.Equal(0, packet[89]);
    }

    [Fact]
    public void SetFanSpeedEncodesRpmBigEndian()
    {
        int rpm = 1444;
        var packet = RazerPacket.Build(0, 6, 0x0D, 0x01, [0, 6, (byte)(rpm >> 8), (byte)(rpm & 0xFF)]);
        Assert.Equal(0x05, packet[10]);
        Assert.Equal(0xA4, packet[11]);
    }

    [Fact]
    public void BuildsSetDriverModePacket()
    {
        // Device mode 3 (driver) must be set before the enclosure accepts thermal set commands.
        var packet = RazerPacket.Build(transactionId: 7, dataSize: 2, commandClass: 0x00, commandId: 0x04, [0x03, 0x00]);

        Assert.Equal(7, packet[1]);
        Assert.Equal(2, packet[5]);
        Assert.Equal(0x00, packet[6]);
        Assert.Equal(0x04, packet[7]);
        Assert.Equal(0x03, packet[8]);
        Assert.Equal(0x00, packet[9]);
        Assert.Equal(0x02 ^ 0x04 ^ 0x03, packet[88]);
    }

    [Fact]
    public void RejectsMoreArgumentsThanDataSize() =>
        Assert.Throws<ArgumentException>(() => RazerPacket.Build(0, 2, 0x0D, 0x01, [1, 2, 3]));

    [Fact]
    public void ParsesResponseCapturedFromDevice()
    {
        // GetThermalFanSpeed response observed on the Core X V2: status OK, data 00 06 05 A4 (1444 RPM).
        var raw = new byte[90];
        raw[0] = 2;
        raw[1] = 7;
        raw[5] = 4;
        raw[6] = 0x0D;
        raw[7] = 0x81;
        raw[8] = 0x00;
        raw[9] = 0x06;
        raw[10] = 0x05;
        raw[11] = 0xA4;

        var response = RazerResponse.Parse(raw);

        Assert.Equal(RazerStatus.Ok, response.Status);
        Assert.Equal(7, response.TransactionId);
        Assert.Equal(0x0D, response.CommandClass);
        Assert.Equal(0x81, response.CommandId);
        Assert.Equal(new byte[] { 0x00, 0x06, 0x05, 0xA4 }, response.Data);
        Assert.Equal(1444, (response.Data[2] << 8) | response.Data[3]);
    }
}
