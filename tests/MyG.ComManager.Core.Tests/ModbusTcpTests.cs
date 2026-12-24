using System.Net;
using System.Net.Sockets;
using MyG.ComManager.Core.Modbus;

namespace MyG.ComManager.Core.Tests;

/// <summary>Yerel TcpListener ile sahte Modbus TCP sunucusu (donanımsız).</summary>
public class ModbusTcpTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(500);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public int Accepted;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <param name="handler">Her bağlantı için: akış ve bağlantı sırası (1'den).</param>
        public FakeServer(Func<NetworkStream, int, Task> handler)
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var c = await _listener.AcceptTcpClientAsync();
                        var n = Interlocked.Increment(ref Accepted);
                        _ = Task.Run(async () =>
                        {
                            using (c)
                            {
                                try { await handler(c.GetStream(), n); } catch (Exception) { }
                            }
                        });
                    }
                }
                catch (Exception) { }
            });
        }

        public void Dispose() => _listener.Stop();
    }

    /// <summary>İstek MBAP çerçevesini okur: (işlem no, birim, PDU).</summary>
    private static async Task<(ushort Id, byte Unit, byte[] Pdu)?> ReadRequest(NetworkStream s)
    {
        var h = new byte[7];
        if (!await Fill(s, h)) return null;
        var len = (h[4] << 8) | h[5];
        var pdu = new byte[len - 1];
        if (!await Fill(s, pdu)) return null;
        return ((ushort)((h[0] << 8) | h[1]), h[6], pdu);
    }

    private static async Task<bool> Fill(NetworkStream s, byte[] buf)
    {
        var r = 0;
        while (r < buf.Length)
        {
            var n = await s.ReadAsync(buf.AsMemory(r));
            if (n == 0) return false;
            r += n;
        }
        return true;
    }

    private static byte[] Mbap(ushort id, byte unit, byte[] pdu, int? lengthField = null) =>
        [(byte)(id >> 8), (byte)id, 0, 0, (byte)((lengthField ?? pdu.Length + 1) >> 8), (byte)(lengthField ?? pdu.Length + 1), unit, .. pdu];

    private static byte[] ReadReply(byte[] pdu, params ushort[] values)
    {
        var body = new List<byte> { pdu[0], (byte)(values.Length * 2) };
        foreach (var v in values) { body.Add((byte)(v >> 8)); body.Add((byte)v); }
        return [.. body];
    }

    private static async Task<ModbusTcpClient> Connect(FakeServer srv)
    {
        var c = new ModbusTcpClient();
        await c.ConnectAsync("127.0.0.1", srv.Port, Ct);
        return c;
    }

    [Fact]
    public async Task Read_Ok()
    {
        byte[]? seenPdu = null;
        using var srv = new FakeServer(async (s, _) =>
        {
            while (await ReadRequest(s) is { } r)
            {
                seenPdu = r.Pdu;
                await s.WriteAsync(Mbap(r.Id, r.Unit, ReadReply(r.Pdu, 10, 20, 0xFFFF)));
            }
        });
        using var c = await Connect(srv);
        var t = await c.TransactAsync(ModbusRtu.ReadRequest(7, ModbusFunction.ReadHoldingRegisters, 0x1064, 3), Timeout, Ct);
        Assert.Equal(ModbusOutcome.Ok, t.Outcome);
        Assert.Equal<ushort>([10, 20, 0xFFFF], ModbusRtu.Registers(t.Response!.Data));
        Assert.Equal<byte>([0x03, 0x10, 0x64, 0x00, 0x03], seenPdu!);
        Assert.Equal(7, t.Request[6]); // birim no
        Assert.Equal(0, t.Request[2]); // protokol no
        Assert.Equal(6, t.Request[5]); // uzunluk = birim + 5 bayt PDU
    }

    [Fact]
    public async Task Write_SingleAndMultiple()
    {
        using var srv = new FakeServer(async (s, _) =>
        {
            while (await ReadRequest(s) is { } r)
            {
                // 06 ve 16: cevap adres + değer/adet yankısı (ilk 5 PDU baytı)
                await s.WriteAsync(Mbap(r.Id, r.Unit, r.Pdu[..5]));
            }
        });
        using var c = await Connect(srv);
        var t1 = await c.TransactAsync(ModbusRtu.WriteSingleRegister(1, 5, 1234), Timeout, Ct);
        Assert.Equal(ModbusOutcome.Ok, t1.Outcome);
        var t2 = await c.TransactAsync(ModbusRtu.WriteMultipleRegisters(1, 10, [1, 2, 3]), Timeout, Ct);
        Assert.Equal(ModbusOutcome.Ok, t2.Outcome);
        Assert.Equal<byte>([0x00, 0x0A, 0x00, 0x03], t2.Response!.Data);
    }

    [Fact]
    public async Task Fragmented_Response()
    {
        using var srv = new FakeServer(async (s, _) =>
        {
            var r = await ReadRequest(s);
            var frame = Mbap(r!.Value.Id, r.Value.Unit, ReadReply(r.Value.Pdu, 1, 2, 3, 4));
            for (var i = 0; i < frame.Length; i += 2)
            {
                await s.WriteAsync(frame.AsMemory(i, Math.Min(2, frame.Length - i)));
                await s.FlushAsync();
                await Task.Delay(5);
            }
        });
        using var c = await Connect(srv);
        var t = await c.TransactAsync(ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 4), Timeout, Ct);
        Assert.Equal(ModbusOutcome.Ok, t.Outcome);
        Assert.Equal<ushort>([1, 2, 3, 4], ModbusRtu.Registers(t.Response!.Data));
    }

    [Fact]
    public async Task WrongTransactionId_IsMismatch()
    {
        using var srv = new FakeServer(async (s, _) =>
        {
            var r = await ReadRequest(s);
            await s.WriteAsync(Mbap((ushort)(r!.Value.Id + 5), r.Value.Unit, ReadReply(r.Value.Pdu, 1)));
            await Task.Delay(300);
        });
        using var c = await Connect(srv);
        var t = await c.TransactAsync(ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1), Timeout, Ct);
        Assert.Equal(ModbusOutcome.Mismatch, t.Outcome);
        Assert.Contains("İşlem no", t.Response!.Detail);
    }

    [Fact]
    public async Task BadLengthField_IsMismatch()
    {
        using var srv = new FakeServer(async (s, _) =>
        {
            var r = await ReadRequest(s);
            await s.WriteAsync(Mbap(r!.Value.Id, r.Value.Unit, ReadReply(r.Value.Pdu, 1), lengthField: 400));
            await Task.Delay(300);
        });
        using var c = await Connect(srv);
        var t = await c.TransactAsync(ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1), Timeout, Ct);
        Assert.Equal(ModbusOutcome.Mismatch, t.Outcome);
    }

    [Fact]
    public async Task WrongUnit_IsMismatch()
    {
        using var srv = new FakeServer(async (s, _) =>
        {
            var r = await ReadRequest(s);
            await s.WriteAsync(Mbap(r!.Value.Id, 9, ReadReply(r.Value.Pdu, 1)));
            await Task.Delay(300);
        });
        using var c = await Connect(srv);
        var t = await c.TransactAsync(ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1), Timeout, Ct);
        Assert.Equal(ModbusOutcome.Mismatch, t.Outcome);
    }

    [Fact]
    public async Task ExceptionResponse()
    {
        using var srv = new FakeServer(async (s, _) =>
        {
            var r = await ReadRequest(s);
            await s.WriteAsync(Mbap(r!.Value.Id, r.Value.Unit, [(byte)(r.Value.Pdu[0] | 0x80), 0x02]));
            await Task.Delay(300);
        });
        using var c = await Connect(srv);
        var t = await c.TransactAsync(ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 60000, 1), Timeout, Ct);
        Assert.Equal(ModbusOutcome.Exception, t.Outcome);
        Assert.Equal(0x02, t.Response!.ExceptionCode);
    }

    [Fact]
    public async Task Timeout_NoReply()
    {
        using var srv = new FakeServer(async (s, _) =>
        {
            await ReadRequest(s);
            await Task.Delay(2000);
        });
        using var c = await Connect(srv);
        var t = await c.TransactAsync(ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1), TimeSpan.FromMilliseconds(150), Ct);
        Assert.Equal(ModbusOutcome.Timeout, t.Outcome);
        Assert.Empty(t.Received);
    }

    [Fact]
    public async Task Timeout_PartialReply_KeepsReceivedBytes()
    {
        using var srv = new FakeServer(async (s, _) =>
        {
            var r = await ReadRequest(s);
            var frame = Mbap(r!.Value.Id, r.Value.Unit, ReadReply(r.Value.Pdu, 1, 2));
            await s.WriteAsync(frame.AsMemory(0, 9));
            await Task.Delay(2000);
        });
        using var c = await Connect(srv);
        var t = await c.TransactAsync(ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 2), TimeSpan.FromMilliseconds(200), Ct);
        Assert.Equal(ModbusOutcome.Timeout, t.Outcome);
        Assert.Equal(9, t.Received.Length);
    }

    [Fact]
    public async Task Reconnects_AfterServerDropsConnection()
    {
        // 1. bağlantı: tek cevap verip kapanır; 2. bağlantı normal çalışır
        using var srv = new FakeServer(async (s, n) =>
        {
            while (await ReadRequest(s) is { } r)
            {
                await s.WriteAsync(Mbap(r.Id, r.Unit, ReadReply(r.Pdu, (ushort)n)));
                if (n == 1) return;
            }
        });
        using var c = await Connect(srv);
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1);
        var t1 = await c.TransactAsync(req, Timeout, Ct);
        Assert.Equal(ModbusOutcome.Ok, t1.Outcome);
        await Task.Delay(100, Ct); // sunucu kapanışı ulaşsın
        var t2 = await c.TransactAsync(req, Timeout, Ct);
        Assert.Equal(ModbusOutcome.Ok, t2.Outcome);
        Assert.Equal<ushort>([2], ModbusRtu.Registers(t2.Response!.Data));
        Assert.Equal(2, srv.Accepted);
    }

    [Fact]
    public async Task Reconnects_AfterTimeout()
    {
        using var srv = new FakeServer(async (s, n) =>
        {
            while (await ReadRequest(s) is { } r)
            {
                if (n == 1) { await Task.Delay(1000); return; }
                await s.WriteAsync(Mbap(r.Id, r.Unit, ReadReply(r.Pdu, 42)));
            }
        });
        using var c = await Connect(srv);
        var req = ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1);
        Assert.Equal(ModbusOutcome.Timeout, (await c.TransactAsync(req, TimeSpan.FromMilliseconds(100), Ct)).Outcome);
        var t = await c.TransactAsync(req, Timeout, Ct);
        Assert.Equal(ModbusOutcome.Ok, t.Outcome);
        Assert.Equal(2, srv.Accepted);
    }

    [Fact]
    public async Task Connect_Refused_ThrowsIOException()
    {
        int port;
        using (var l = new TcpListener(IPAddress.Loopback, 0))
        {
            l.Start();
            port = ((IPEndPoint)l.LocalEndpoint).Port;
        }
        using var c = new ModbusTcpClient();
        await Assert.ThrowsAsync<IOException>(() => c.ConnectAsync("127.0.0.1", port, Ct));
        Assert.False(c.IsConnected);
    }

    [Fact]
    public async Task Transact_WithoutConnect_Throws()
    {
        using var c = new ModbusTcpClient();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.TransactAsync(ModbusRtu.ReadRequest(1, ModbusFunction.ReadHoldingRegisters, 0, 1), Timeout, Ct));
    }
}
