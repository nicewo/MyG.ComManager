using System.Diagnostics;
using System.Net.Sockets;
namespace MyG.ComManager.Core.Modbus;

/// <summary>
/// Modbus TCP istemcisi (MBAP çerçeve). <see cref="ModbusMaster"/> ile aynı istek biçimini kullanır: istekler
/// <see cref="ModbusRtu"/> ile kurulmuş RTU çerçevesidir (slave + PDU + CRC); burada CRC atılır, MBAP başlığı eklenir.
/// Cevap, mevcut ayrıştırıcıyla (<see cref="ModbusRtu.TryParse"/>) çözülür, sonuç aynı <see cref="ModbusTransaction"/> olur.
/// Bağlantı kopmuşsa sonraki istekte kayıtlı adrese yeniden bağlanılır. Aynı anda tek işlem.
/// </summary>
public sealed class ModbusTcpClient : IDisposable
{
    private const int HeaderLength = 7;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TcpClient? _client;
    private NetworkStream? _stream;
    private ushort _transactionId;

    public string? Host { get; private set; }
    public int Port { get; private set; } = 502;

    /// <summary>Bağlantı kurulu (kopma ancak sonraki istekte anlaşılabilir).</summary>
    public bool IsConnected => _stream is not null;

    /// <summary>Bağlantı zaman aşımı.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Adresi kaydeder ve bağlanır. Başarısızlıkta <see cref="IOException"/> atar.</summary>
    public async Task ConnectAsync(string host, int port, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Close();
            Host = host.Trim();
            Port = port;
            await OpenAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Bağlantıyı keser ve adresi unutur (otomatik yeniden bağlanma durur).</summary>
    public void Disconnect()
    {
        Close();
        Host = null;
    }

    public void Dispose()
    {
        Disconnect();
        _gate.Dispose();
    }

    private void Close()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
    }

    private async Task OpenAsync(CancellationToken ct)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(ConnectTimeout);
            await client.ConnectAsync(Host!, Port, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            client.Dispose();
            throw new IOException($"Bağlantı zaman aşımı: {Host}:{Port}");
        }
        catch (SocketException ex)
        {
            client.Dispose();
            throw new IOException($"Bağlanılamadı ({Host}:{Port}): {ex.Message}", ex);
        }
        catch
        {
            client.Dispose();
            throw;
        }
        _client = client;
        _stream = client.GetStream();
    }

    /// <summary>İstek (RTU çerçevesi: slave, fonksiyon, veri, CRC) MBAP ile gönderilir ve cevap beklenir.</summary>
    public async Task<ModbusTransaction> TransactAsync(byte[] request, TimeSpan timeout, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Length < 4) throw new ArgumentException("Geçersiz istek.", nameof(request));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Host is null) throw new InvalidOperationException("Bağlı değil.");
            for (var attempt = 0; ; attempt++)
            {
                var reused = _stream is not null;
                if (!reused) await OpenAsync(ct).ConfigureAwait(false);
                try
                {
                    var t = await ExchangeAsync(request, timeout, ct).ConfigureAwait(false);
                    if (t is not null) return t;
                }
                catch (IOException) when (reused && attempt == 0)
                {
                    // Eski bağlantı sessizce kopmuştu: bir kez yeniden bağlanıp aynı isteği gönder
                }
                catch (IOException)
                {
                    Close();
                    throw;
                }
                Close();
                if (!reused || attempt >= 1) throw new IOException("Bağlantı karşı taraftan kapatıldı.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Null: bağlantı hiç bayt alınmadan kapandı (yeniden denenebilir).</summary>
    private async Task<ModbusTransaction?> ExchangeAsync(byte[] request, TimeSpan timeout, CancellationToken ct)
    {
        var stream = _stream!;
        var unit = request[0];
        var pdu = request[1..^2];
        var id = ++_transactionId;
        var wire = new byte[HeaderLength + pdu.Length];
        wire[0] = (byte)(id >> 8);
        wire[1] = (byte)id;
        wire[4] = (byte)((pdu.Length + 1) >> 8);
        wire[5] = (byte)(pdu.Length + 1);
        wire[6] = unit;
        pdu.CopyTo(wire, HeaderLength);

        var received = new List<byte>();
        await stream.WriteAsync(wire, ct).ConfigureAwait(false);
        var sw = Stopwatch.StartNew();

        ModbusResponse? response = null;
        var outcome = ModbusOutcome.Timeout;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var header = new byte[HeaderLength];
            if (!await ReadExactAsync(stream, header, received, cts.Token).ConfigureAwait(false))
            {
                if (received.Count == 0) return null;
                throw new IOException("Bağlantı cevap tamamlanmadan kapandı.");
            }

            var replyId = (ushort)((header[0] << 8) | header[1]);
            var protocol = (header[2] << 8) | header[3];
            var length = (header[4] << 8) | header[5];
            if (protocol != 0)
            {
                response = Bad(received.Count, $"MBAP protokol no 0 olmalı, gelen {protocol}");
            }
            else if (length < 2 || length > 254)
            {
                response = Bad(received.Count, $"MBAP uzunluk alanı geçersiz: {length} (2–254 olmalı)");
            }
            else
            {
                var body = new byte[length - 1];
                if (!await ReadExactAsync(stream, body, received, cts.Token).ConfigureAwait(false))
                    throw new IOException("Bağlantı cevap tamamlanmadan kapandı.");

                if (replyId != id)
                {
                    response = Bad(received.Count, $"İşlem no uyumsuz: beklenen {id}, gelen {replyId}");
                }
                else
                {
                    // Mevcut RTU ayrıştırıcısına ver: gelen slave + PDU + hesaplanan CRC
                    var rtu = Checksums.Append([header[6], .. body], ChecksumKind.Crc16Modbus);
                    var parsed = ModbusRtu.TryParse(request, rtu);
                    response = parsed.Status == ModbusStatus.Incomplete ? Bad(received.Count, "Eksik cevap (PDU beklenenden kısa)") : parsed;
                }
            }
            if (response.Status is ModbusStatus.Mismatch) Close(); // akış eşzamanlaması güvenilmez
            outcome = response.Status switch
            {
                ModbusStatus.Ok => ModbusOutcome.Ok,
                ModbusStatus.Exception => ModbusOutcome.Exception,
                ModbusStatus.CrcError => ModbusOutcome.CrcError,
                _ => ModbusOutcome.Mismatch,
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Zaman aşımı: geç gelecek cevap sonraki isteği bozmasın diye bağlantı yenilenir
            Close();
            outcome = unit == 0 ? ModbusOutcome.Broadcast : ModbusOutcome.Timeout;
        }
        return new ModbusTransaction(wire, [.. received], outcome, response, sw.Elapsed);
    }

    private static ModbusResponse Bad(int length, string detail) => new(ModbusStatus.Mismatch, length, 0, [], detail);

    /// <summary>Parçalı gelen veriyi toplar. false: bağlantı kapandı (okunan baytlar <paramref name="received"/>'ta).</summary>
    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, List<byte> received, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) return false;
            received.AddRange(buffer.AsSpan(read, n).ToArray());
            read += n;
        }
        return true;
    }
}
