using MYG.UartComManager.Core;

namespace MYG.UartComManager.Core.Tests;

public class ChecksumTests
{
    [Fact]
    public void Crc16Modbus_KnownFrame()
    {
        // Modbus RTU: slave 1, read holding registers 0..9 → CRC C5 CD (düşük bayt önce)
        var frame = Checksums.Append([0x01, 0x03, 0x00, 0x00, 0x00, 0x0A], ChecksumKind.Crc16Modbus);
        Assert.Equal(new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x0A, 0xC5, 0xCD }, frame);
    }

    [Fact]
    public void Crc16Modbus_StandardCheckValue() =>
        Assert.Equal(0x4B37, Checksums.Crc16Modbus("123456789"u8));

    [Fact]
    public void Xor8AndSum8()
    {
        byte[] data = [0x01, 0x02, 0xFF];
        Assert.Equal(new byte[] { 0x01, 0x02, 0xFF, 0xFC }, Checksums.Append(data, ChecksumKind.Xor8));
        Assert.Equal(new byte[] { 0x01, 0x02, 0xFF, 0x02 }, Checksums.Append(data, ChecksumKind.Sum8));
        Assert.Same(data, Checksums.Append(data, ChecksumKind.None));
    }
}
