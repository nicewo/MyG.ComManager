using System.Text;
using MyG.ComManager.Core.Modbus;

namespace MyG.ComManager.Core.Tests;

public class ModbusAsciiTests
{
    [Fact]
    public void Encode_ReadHolding_MatchesSpecExample()
    {
        // 01 03 00 00 00 01 → LRC = -(1+3+0+0+0+1) = FB
        var ascii = ModbusAscii.Encode(ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1));
        Assert.Equal(":010300000001FB\r\n", Encoding.ASCII.GetString(ascii));
    }

    [Fact]
    public void Decode_RoundTripAndPartial()
    {
        var rtu = Checksums.Append([0x01, 0x03, 0x02, 0x12, 0x34], ChecksumKind.Crc16Modbus);
        var ascii = ModbusAscii.Encode(rtu);
        Assert.Equal(AsciiDecodeStatus.Incomplete, ModbusAscii.TryDecode(ascii.AsSpan(0, ascii.Length - 1), out _));
        byte[] withJunk = [0x00, (byte)'x', .. ascii];
        Assert.Equal(AsciiDecodeStatus.Ok, ModbusAscii.TryDecode(withJunk, out var back));
        Assert.Equal(rtu, back);
    }

    [Fact]
    public void Decode_LowercaseAndErrors()
    {
        Assert.Equal(AsciiDecodeStatus.Ok, ModbusAscii.TryDecode(":010300000001fb\r\n"u8, out _));
        Assert.Equal(AsciiDecodeStatus.LrcError, ModbusAscii.TryDecode(":010300000001FA\r\n"u8, out _));
        Assert.Equal(AsciiDecodeStatus.Invalid, ModbusAscii.TryDecode(":0103ZZ\r\n"u8, out _));
        Assert.Equal(AsciiDecodeStatus.Incomplete, ModbusAscii.TryDecode("010300"u8, out _));
    }
}

public class ModbusMasterAsciiTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(300);

    private static Func<byte[], Task> Line(ModbusMaster m, Func<byte[], byte[]?> respond, bool echo = false, bool glitch = false) => wire =>
    {
        var resp = respond(wire);
        _ = Task.Run(async () =>
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            byte[] all = [.. glitch ? new byte[] { 0x00 } : [], .. echo ? wire : [], .. resp ?? []];
            for (var i = 0; i < all.Length; i += 4)
            {
                m.Feed(all[i..Math.Min(all.Length, i + 4)]);
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }
        });
        return Task.CompletedTask;
    };

    [Fact]
    public async Task Ascii_ReadHolding()
    {
        var m = new ModbusMaster { Ascii = true };
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0x1000, 1);
        var t = await m.TransactAsync(Line(m, _ => ModbusAscii.Encode(Checksums.Append([1, 3, 2, 0x00, 0x2A], ChecksumKind.Crc16Modbus))),
            9600, req, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.Ok, t.Outcome);
        Assert.Equal(new ushort[] { 42 }, ModbusRtu.Registers(t.Response!.Data));
        Assert.Equal((byte)':', t.Request[0]);
    }

    [Fact]
    public async Task Ascii_ExceptionAndLrcError()
    {
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1);
        var m = new ModbusMaster { Ascii = true };
        var t = await m.TransactAsync(Line(m, _ => ModbusAscii.Encode(Checksums.Append([1, 0x83, 2], ChecksumKind.Crc16Modbus))),
            9600, req, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.Exception, t.Outcome);

        var m2 = new ModbusMaster { Ascii = true };
        var t2 = await m2.TransactAsync(Line(m2, _ => ":0103020000F9\r\n"u8.ToArray()), 9600, req, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.CrcError, t2.Outcome);
    }

    [Fact]
    public async Task EchoIsReported()
    {
        var m = new ModbusMaster { SkipEcho = true };
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1);
        var t = await m.TransactAsync(Line(m, _ => Checksums.Append([1, 3, 2, 0, 7], ChecksumKind.Crc16Modbus), echo: true),
            9600, req, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.Ok, t.Outcome);
        Assert.True(t.Echo);
    }

    [Fact]
    public async Task LeadingGlitchByteIsIgnored()
    {
        var m = new ModbusMaster();
        var req = ModbusRtu.ReadRequest(5, ModbusFunction.ReadInputRegisters, 0x3A, 1);
        var t = await m.TransactAsync(Line(m, _ => Checksums.Append([5, 4, 2, 0, 1], ChecksumKind.Crc16Modbus), glitch: true),
            38400, req, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.Ok, t.Outcome);
    }
}

public class MksProtocolTests
{
    [Fact]
    public void Request_Checksum() =>
        Assert.Equal(new byte[] { 0xFA, 0x05, 0x3A, 0x39 }, MksProtocol.Request(5, MksProtocol.ReadEnStatus));

    [Fact]
    public void FindResponse_AfterEcho()
    {
        byte[] rx = [0xFA, 0x05, 0x3A, 0x39, 0xFB, 0x05, 0x3A, 0x01, 0x3B];
        Assert.True(MksProtocol.TryFindResponse(rx, 5, 0x3A, 1, out var data));
        Assert.Equal(new byte[] { 1 }, data);
        Assert.False(MksProtocol.TryFindResponse(rx, 6, 0x3A, 1, out _));
        Assert.False(MksProtocol.TryFindResponse([0xFB, 0x05, 0x3A, 0x01, 0x3C], 5, 0x3A, 1, out _));
    }
}

public class ModbusSnifferTests
{
    [Fact]
    public void FindsRtuRequestAndResponseInStream()
    {
        var req = ModbusRtu.ReadRequest(2, ModbusFunction.ReadHoldingRegisters, 0, 2);
        var resp = Checksums.Append([2, 3, 4, 0, 1, 0, 2], ChecksumKind.Crc16Modbus);
        var write = ModbusRtu.WriteMultipleRegisters(3, 0x10, [1, 2, 3]);
        byte[] stream = [0x55, .. req, .. resp, 0x00, .. write];
        var frames = ModbusSniffer.Analyze(stream);
        Assert.Equal(3, frames.Count(f => !f.Ascii));
        Assert.Contains(frames, f => f is { Slave: 2, Function: 0x03, Length: 9 });
        Assert.Contains(frames, f => f is { Slave: 3, Function: 0x10 });
    }

    [Fact]
    public void FindsAsciiFrames()
    {
        var stream = Encoding.ASCII.GetBytes(":010300000001FB\r\n:0103020000FA\r\nçöp");
        var frames = ModbusSniffer.Analyze(stream);
        Assert.Equal(2, frames.Count(f => f.Ascii));
    }

    [Fact]
    public void NoiseYieldsNothing()
    {
        var rnd = new Random(1234);
        var noise = new byte[4000];
        rnd.NextBytes(noise);
        Assert.True(ModbusSniffer.Analyze(noise).Count <= 1);
    }
}

public class ScanPlanTests
{
    [Fact]
    public void Build_OrderAndCounts()
    {
        var all = ScanPlan.Build(rtu: true, ascii: true, mks: true);
        Assert.Equal(7 * (4 + 4 + 1) + 2, all.Count);
        Assert.Equal("9600 8E1 Modbus RTU", all[0].ToString());
        Assert.Contains(all, c => c is { Protocol: ScanProtocol.Ascii, BaudRate: 9600, DataBits: 7, Parity: SerialParity.Even });
        Assert.Contains(all, c => c is { Protocol: ScanProtocol.Mks, BaudRate: 256000 });
        Assert.Equal(7 * 4, ScanPlan.Build(true, false, false).Count);
    }

    [Fact]
    public void ProbeTimeoutScalesWithBaud()
    {
        var slow = new ScanCombo(ScanProtocol.Rtu, 2400, 8, SerialParity.Even, 1);
        var fast = new ScanCombo(ScanProtocol.Rtu, 115200, 8, SerialParity.None, 1);
        Assert.True(slow.ProbeTimeout(50) > TimeSpan.FromMilliseconds(110));
        Assert.True(fast.ProbeTimeout(50) < TimeSpan.FromMilliseconds(60));
    }

    [Fact]
    public void QuickAddresses()
    {
        Assert.Equal(new byte[] { 5, 1, 2, 3 }, ScanPlan.QuickAddresses(5, false));
        Assert.Equal(new byte[] { 1, 2, 3 }, ScanPlan.QuickAddresses(2, false).OrderBy(x => x).ToArray());
        Assert.Equal(new byte[] { 250, 1, 2, 3 }, ScanPlan.QuickAddresses(250, mks: true));
        Assert.Equal(new byte[] { 1, 2, 3 }, ScanPlan.QuickAddresses(250, mks: false));
    }
}
