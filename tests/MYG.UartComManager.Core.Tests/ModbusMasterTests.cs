using MYG.UartComManager.Core.Modbus;

namespace MYG.UartComManager.Core.Tests;

/// <summary>Sahte slave ile master'ın istek/cevap eşleştirmesi (donanımsız).</summary>
public class ModbusMasterTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(300);

    /// <summary>İsteği alınca cevabı parça parça (okuma iş parçacığı gibi) master'a besleyen sahte hat.</summary>
    private static Func<byte[], Task> Line(ModbusMaster m, Func<byte[], byte[]?> slave, int chunk = 3, bool echo = false) => async req =>
    {
        var resp = slave(req);
        _ = Task.Run(async () =>
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            var all = echo ? [.. req, .. resp ?? []] : resp ?? [];
            for (var i = 0; i < all.Length; i += chunk)
            {
                m.Feed(all[i..Math.Min(all.Length, i + chunk)]);
                await Task.Delay(2, TestContext.Current.CancellationToken);
            }
        });
        await Task.CompletedTask;
    };

    private static byte[] Holding(byte[] req, params ushort[] values)
    {
        var body = new List<byte> { req[0], 0x03, (byte)(values.Length * 2) };
        foreach (var v in values) { body.Add((byte)(v >> 8)); body.Add((byte)v); }
        return Checksums.Append([.. body], ChecksumKind.Crc16Modbus);
    }

    [Fact]
    public async Task ReadHolding_FragmentedResponse()
    {
        var m = new ModbusMaster();
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0x1064, 3);
        var t = await m.TransactAsync(Line(m, r => Holding(r, 10, 20, 0xFFFF)), 9600, req, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.Ok, t.Outcome);
        Assert.Equal(new ushort[] { 10, 20, 0xFFFF }, ModbusRtu.Registers(t.Response!.Data));
        Assert.Equal(11, t.Received.Length);
    }

    [Fact]
    public async Task NoResponse_TimesOut_AndFeedIsReleased()
    {
        var m = new ModbusMaster();
        var req = ModbusRtu.ReadRequest(5, ModbusFunction.ReadHoldingRegisters, 0, 1);
        var t = await m.TransactAsync(Line(m, _ => null), 115200, req, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.Timeout, t.Outcome);
        Assert.Empty(t.Received);
        Assert.False(m.Feed([0x01])); // işlem bitti: veri terminale gider
    }

    [Fact]
    public async Task ExceptionResponse()
    {
        var m = new ModbusMaster();
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 9999, 1);
        var t = await m.TransactAsync(Line(m, r => Checksums.Append([r[0], 0x83, 0x02], ChecksumKind.Crc16Modbus)), 9600, req, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.Exception, t.Outcome);
        Assert.Equal(2, t.Response!.ExceptionCode);
    }

    [Fact]
    public async Task Echo_WithoutSkip_IsMismatch_WithSkip_IsOk()
    {
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 2);

        var m1 = new ModbusMaster();
        var t1 = await m1.TransactAsync(Line(m1, r => Holding(r, 1, 2), echo: true), 9600, req, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.Mismatch, t1.Outcome);

        var m2 = new ModbusMaster { SkipEcho = true };
        var t2 = await m2.TransactAsync(Line(m2, r => Holding(r, 1, 2), echo: true), 9600, req, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.Ok, t2.Outcome);
        Assert.Equal(new ushort[] { 1, 2 }, ModbusRtu.Registers(t2.Response!.Data));
    }

    [Fact]
    public async Task WriteSingleRegister_EchoResponse_WithSkipEcho()
    {
        // 06 cevabı isteğin aynısıdır: yankı + gerçek cevap → ikincisi alınmalı
        var m = new ModbusMaster { SkipEcho = true };
        var req = ModbusRtu.WriteSingleRegister(1, 0x1000, 1234);
        var t = await m.TransactAsync(Line(m, r => r, echo: true), 9600, req, Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.Ok, t.Outcome);
        Assert.Equal(8, t.Received.Length); // yankı ayıklandı, yalnız gerçek cevap kaldı
    }

    [Fact]
    public async Task Broadcast_DoesNotWait()
    {
        var m = new ModbusMaster();
        var t = await m.TransactAsync(_ => Task.CompletedTask, 9600, ModbusRtu.WriteSingleRegister(0, 1, 1), Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(ModbusOutcome.Broadcast, t.Outcome);
        Assert.True(t.Elapsed < Timeout);
    }

    [Fact]
    public async Task Cancellation_ReleasesMaster()
    {
        var m = new ModbusMaster();
        using var cts = new CancellationTokenSource(50);
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => m.TransactAsync(_ => Task.CompletedTask, 9600, req, TimeSpan.FromSeconds(5), cts.Token));
        Assert.False(m.Feed([0x00]));
    }
}
