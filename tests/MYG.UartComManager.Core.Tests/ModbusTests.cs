using MYG.UartComManager.Core.Modbus;

namespace MYG.UartComManager.Core.Tests;

public class ModbusRtuTests
{
    [Fact]
    public void ReadHolding_RequestFrame() =>
        Assert.Equal(new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x0A, 0xC5, 0xCD },
            ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 10));

    [Fact]
    public void WriteSingleRegister_RequestFrame() =>
        // 01 06 00 01 00 03 → CRC 98 0B
        Assert.Equal(new byte[] { 0x01, 0x06, 0x00, 0x01, 0x00, 0x03, 0x98, 0x0B },
            ModbusRtu.WriteSingleRegister(1, 1, 3));

    [Fact]
    public void WriteSingleCoil_OnIsFF00()
    {
        var f = ModbusRtu.WriteSingleCoil(1, 0x0800, true);
        Assert.Equal(new byte[] { 0x01, 0x05, 0x08, 0x00, 0xFF, 0x00 }, f[..6]);
    }

    [Fact]
    public void WriteMultipleCoils_PacksLsbFirst()
    {
        var f = ModbusRtu.WriteMultipleCoils(1, 19, [true, false, true, true, false, false, true, true, true, false]);
        // Modbus spesifikasyonu örneği: 10 coil, 0xCD 0x01
        Assert.Equal(new byte[] { 0x01, 0x0F, 0x00, 0x13, 0x00, 0x0A, 0x02, 0xCD, 0x01 }, f[..9]);
    }

    [Fact]
    public void WriteMultipleRegisters_Frame()
    {
        var f = ModbusRtu.WriteMultipleRegisters(17, 1, [0x000A, 0x0102]);
        Assert.Equal(new byte[] { 0x11, 0x10, 0x00, 0x01, 0x00, 0x02, 0x04, 0x00, 0x0A, 0x01, 0x02 }, f[..11]);
        Assert.Equal(13, f.Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(126)]
    public void ReadRequest_RejectsBadQuantity(int qty) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, (ushort)qty));

    [Fact]
    public void ReadRequest_RejectsAddressOverflow() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0xFFFF, 2));

    private static byte[] WithCrc(params byte[] b) => Checksums.Append(b, ChecksumKind.Crc16Modbus);

    [Fact]
    public void Parse_ReadHoldingResponse_InPieces()
    {
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 2);
        var rx = WithCrc(0x01, 0x03, 0x04, 0x00, 0x2A, 0xFF, 0xFF);
        Assert.Equal(ModbusStatus.Incomplete, ModbusRtu.TryParse(req, rx[..1]).Status);
        Assert.Equal(ModbusStatus.Incomplete, ModbusRtu.TryParse(req, rx[..6]).Status);
        var r = ModbusRtu.TryParse(req, rx);
        Assert.Equal(ModbusStatus.Ok, r.Status);
        Assert.Equal(9, r.Length);
        Assert.Equal(new ushort[] { 42, 0xFFFF }, ModbusRtu.Registers(r.Data));
        Assert.Equal(9, ModbusRtu.ExpectedLength(req));
    }

    [Fact]
    public void Parse_CoilsResponse()
    {
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadCoils, 0, 10);
        var r = ModbusRtu.TryParse(req, WithCrc(0x01, 0x01, 0x02, 0b0000_0101, 0b0000_0010));
        Assert.Equal(ModbusStatus.Ok, r.Status);
        Assert.Equal(new[] { true, false, true, false, false, false, false, false, false, true }, ModbusRtu.Bits(r.Data, 10));
    }

    [Fact]
    public void Parse_Exception()
    {
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 2);
        var r = ModbusRtu.TryParse(req, WithCrc(0x01, 0x83, 0x02));
        Assert.Equal(ModbusStatus.Exception, r.Status);
        Assert.Equal(0x02, r.ExceptionCode);
        Assert.Contains("adres", ModbusRtu.ExceptionText(r.ExceptionCode));
    }

    [Fact]
    public void Parse_CrcError()
    {
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1);
        var rx = WithCrc(0x01, 0x03, 0x02, 0x00, 0x01);
        rx[^1] ^= 0xFF;
        Assert.Equal(ModbusStatus.CrcError, ModbusRtu.TryParse(req, rx).Status);
    }

    [Fact]
    public void Parse_WrongSlaveOrByteCount()
    {
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 2);
        Assert.Equal(ModbusStatus.Mismatch, ModbusRtu.TryParse(req, WithCrc(0x02, 0x03, 0x04, 0, 0, 0, 0)).Status);
        Assert.Equal(ModbusStatus.Mismatch, ModbusRtu.TryParse(req, WithCrc(0x01, 0x03, 0x02, 0, 0)).Status);
    }

    [Fact]
    public void Parse_WriteEcho()
    {
        var req = ModbusRtu.WriteSingleRegister(1, 1, 3);
        var r = ModbusRtu.TryParse(req, req);
        Assert.Equal(ModbusStatus.Ok, r.Status);
        Assert.Equal(new byte[] { 0x00, 0x01, 0x00, 0x03 }, r.Data);
    }

    [Fact]
    public void Reference()
    {
        Assert.Equal("40001", ModbusRtu.Reference(ModbusFunction.ReadHoldingRegisters, 0));
        Assert.Equal("30101", ModbusRtu.Reference(ModbusFunction.ReadInputRegisters, 100));
        Assert.Equal("010001", ModbusRtu.Reference(ModbusFunction.ReadCoils, 10000));
    }
}

public class ModbusAddressTests
{
    [Theory]
    [InlineData("100", 100)]
    [InlineData("0x1064", 0x1064)]
    [InlineData("1064h", 0x1064)]
    [InlineData("D0", 0x1000)]
    [InlineData("d100", 0x1064)]
    [InlineData("D4096", 0x9000)]
    [InlineData("M0", 0x0800)]
    [InlineData("M1536", 0xB000)]
    [InlineData("X17", 0x040F)]
    [InlineData("Y10", 0x0508)]
    [InlineData("T5", 0x0605)]
    [InlineData("C3", 0x0E03)]
    [InlineData("S9", 0x0009)]
    public void Parse(string text, int expected)
    {
        Assert.True(ModbusAddress.TryParse(text, out var a, out _));
        Assert.Equal(expected, a);
    }

    [Theory]
    [InlineData("")]
    [InlineData("X8")]
    [InlineData("D10000")]
    [InlineData("70000")]
    [InlineData("Q5")]
    public void ParseInvalid(string text) => Assert.False(ModbusAddress.TryParse(text, out _, out _));

    [Fact]
    public void DeltaNoteAndReverse()
    {
        Assert.True(ModbusAddress.TryParse("D100", out var a, out var note));
        Assert.Contains("0x1064", note);
        Assert.Equal("D100", ModbusAddress.DeltaName(a, bit: false));
        Assert.Equal("X17", ModbusAddress.DeltaName(0x040F, bit: true));
        Assert.Equal("M1600", ModbusAddress.DeltaName(0xB040, bit: true));
        Assert.Null(ModbusAddress.DeltaName(5, bit: false));
    }
}

public class RegisterFormatTests
{
    [Fact]
    public void Format16()
    {
        ushort[] r = [0xFFFF, 0x002A];
        Assert.Equal(["65535", "42"], RegisterFormat.Format(r, ValueFormat.UInt16, false));
        Assert.Equal(["-1", "42"], RegisterFormat.Format(r, ValueFormat.Int16, false));
        Assert.Equal(["0xFFFF", "0x002A"], RegisterFormat.Format(r, ValueFormat.Hex, false));
        Assert.Equal("0000 0000 0010 1010", RegisterFormat.Format16(0x002A, ValueFormat.Binary));
    }

    [Fact]
    public void Format32_WordOrder()
    {
        ushort[] r = [0x0001, 0x0002];
        Assert.Equal(["65538", "″"], RegisterFormat.Format(r, ValueFormat.UInt32, false));
        Assert.Equal(["131073", "″"], RegisterFormat.Format(r, ValueFormat.UInt32, true));
        ushort[] f = [0x4148, 0x0000]; // 12.5f
        Assert.Equal("12.5", RegisterFormat.Format(f, ValueFormat.Float32, false)[0]);
        Assert.Equal("(çift eksik)", RegisterFormat.Format([1, 2, 3], ValueFormat.Int32, false)[2]);
    }

    [Fact]
    public void ParseValues16()
    {
        Assert.Equal(new ushort[] { 1, 0xFFFF, 0x10 }, RegisterFormat.ParseValues("1, -1 0x10", ValueFormat.Int16, false));
        Assert.Equal(new ushort[] { 0x1A, 0xFF }, RegisterFormat.ParseValues("1A FF", ValueFormat.Hex, false));
        Assert.Equal(new ushort[] { 5 }, RegisterFormat.ParseValues("101", ValueFormat.Binary, false));
        Assert.Throws<FormatException>(() => RegisterFormat.ParseValues("70000", ValueFormat.UInt16, false));
        Assert.Throws<FormatException>(() => RegisterFormat.ParseValues("-1", ValueFormat.UInt16, false));
        Assert.Throws<FormatException>(() => RegisterFormat.ParseValues("0x1FFFF", ValueFormat.UInt16, false));
    }

    [Fact]
    public void ParseValues32()
    {
        Assert.Equal(new ushort[] { 0x4148, 0x0000 }, RegisterFormat.ParseValues("12.5", ValueFormat.Float32, false));
        Assert.Equal(new ushort[] { 0x0000, 0x4148 }, RegisterFormat.ParseValues("12.5", ValueFormat.Float32, true));
        Assert.Equal(new ushort[] { 0xFFFF, 0xFFFF }, RegisterFormat.ParseValues("-1", ValueFormat.Int32, false));
        Assert.Equal(new ushort[] { 0x0002, 0x0001 }, RegisterFormat.ParseValues("65538", ValueFormat.UInt32, true));
    }

    [Fact]
    public void ParseBits()
    {
        Assert.Equal(new[] { true, false, true }, RegisterFormat.ParseBits("1 0 on"));
        Assert.Equal(new[] { true, false, true, true }, RegisterFormat.ParseBits("1011"));
        Assert.Throws<FormatException>(() => RegisterFormat.ParseBits("2"));
    }
}
