using System.Diagnostics;
using System.Runtime.InteropServices;
namespace MyG.ComManager.Core.Modbus;

public enum ModbusOutcome { Ok, Exception, CrcError, Mismatch, Timeout, Broadcast }

/// <param name="Request">Hatta giden baytlar (ASCII kipinde ASCII çerçeve).</param>
/// <param name="Received">Hattan gelen ham baytlar (yankı ayıklanmış).</param>
/// <param name="Echo">Cevabın başında isteğin kopyası (dönüştürücü yankısı) görüldü.</param>
public sealed record ModbusTransaction(byte[] Request, byte[] Received, ModbusOutcome Outcome, ModbusResponse? Response, TimeSpan Elapsed, bool Echo = false);

/// <summary>
/// Modbus RTU / ASCII master: verilen yazma işleviyle (seri port) istek gönderir, gelen baytları (<see cref="Feed"/>) cevap tamamlanana
/// ya da zaman aşımına kadar toplar. Aynı anda tek işlem; istekler arasında en az 3.5 karakter sessizlik bırakılır.
/// </summary>
public sealed class ModbusMaster
{
    private readonly object _gate = new();
    private readonly List<byte> _rx = [];
    private byte[]? _request;
    private byte[]? _wire;
    private TaskCompletionSource<ModbusResponse>? _pending;
    private bool _echoChecked;
    private bool _echoSeen;
    private long _lastActivityTicks;

    /// <summary>Bazı USB-RS485 dönüştürücüler gönderdiğini geri okur: cevabın başındaki istek kopyası atlanır.</summary>
    public bool SkipEcho { get; set; }

    /// <summary>Modbus ASCII kipi (':' + HEX + LRC + CR LF). İstekler RTU olarak verilir, burada çevrilir.</summary>
    public bool Ascii { get; set; }

    /// <summary>Okuma döngüsünden gelen veri. İşlem bekleniyorsa veriyi alır ve true döner (terminale gitmez).</summary>
    public bool Feed(byte[] data)
    {
        lock (_gate)
        {
            if (_pending is null || _request is null || _wire is null) return false;
            _rx.AddRange(data);
            Interlocked.Exchange(ref _lastActivityTicks, Stopwatch.GetTimestamp());

            if (SkipEcho && !_echoChecked)
            {
                if (_rx.Count < _wire.Length)
                {
                    // Yankı mı cevap mı henüz belli değil; ön ek isteğe uymuyorsa yankı yok demektir
                    if (!_rx.SequenceEqual(_wire.Take(_rx.Count))) _echoChecked = true;
                    else return true;
                }
                else
                {
                    if (_rx.Take(_wire.Length).SequenceEqual(_wire))
                    {
                        _rx.RemoveRange(0, _wire.Length);
                        _echoSeen = true;
                    }
                    _echoChecked = true;
                }
            }

            if (Ascii)
            {
                var a = ModbusAscii.TryDecode(CollectionsMarshal.AsSpan(_rx), out var rtu);
                switch (a)
                {
                    case AsciiDecodeStatus.Incomplete:
                        return true;
                    case AsciiDecodeStatus.LrcError:
                        _pending.TrySetResult(new ModbusResponse(ModbusStatus.CrcError, _rx.Count, 0, [], "LRC hatası"));
                        return true;
                    case AsciiDecodeStatus.Invalid:
                        _pending.TrySetResult(new ModbusResponse(ModbusStatus.Mismatch, _rx.Count, 0, [], "Geçersiz ASCII çerçeve"));
                        return true;
                }
                var ar = ModbusRtu.TryParse(_request, rtu);
                _pending.TrySetResult(ar.Status == ModbusStatus.Incomplete
                    ? new ModbusResponse(ModbusStatus.Mismatch, _rx.Count, 0, [], "Eksik ASCII çerçeve")
                    : ar);
                return true;
            }

            // RS485 yön değişiminde başa düşen 00 / FF baytlarını at
            while (_rx.Count > 0 && _rx[0] is 0x00 or 0xFF && _rx[0] != _request[0]) _rx.RemoveAt(0);

            var r = ModbusRtu.TryParse(_request, CollectionsMarshal.AsSpan(_rx));
            if (r.Status != ModbusStatus.Incomplete) _pending.TrySetResult(r);
            return true;
        }
    }

    public async Task<ModbusTransaction> TransactAsync(Func<byte[], Task> write, int baudRate, byte[] request, TimeSpan timeout, CancellationToken ct = default)
    {
        // Çerçeveler arası en az 3.5 karakter (11 bit/karakter) sessizlik
        var gap = TimeSpan.FromMilliseconds(Math.Max(2, Math.Ceiling(3.5 * 11 * 1000.0 / Math.Max(1, baudRate))));
        var since = Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastActivityTicks));
        if (since < gap) await Task.Delay(gap - since, ct).ConfigureAwait(false);

        var tcs = new TaskCompletionSource<ModbusResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wire = Ascii ? ModbusAscii.Encode(request) : request;
        lock (_gate)
        {
            _rx.Clear();
            _request = request;
            _wire = wire;
            _pending = tcs;
            _echoChecked = false;
            _echoSeen = false;
        }

        var sw = Stopwatch.StartNew();
        ModbusResponse? response = null;
        var outcome = ModbusOutcome.Timeout;
        byte[] received;
        bool echo;
        try
        {
            await write(wire).ConfigureAwait(false);
            if (request[0] == 0)
            {
                // Yayın (slave 0): cevap gelmez
                await Task.Delay(gap, ct).ConfigureAwait(false);
                outcome = ModbusOutcome.Broadcast;
            }
            else
            {
                // Zaman aşımı, gönderme süresinden sonra başlar (düşük baud'da uzun çerçeveler)
                var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout, ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (done == tcs.Task)
                {
                    response = tcs.Task.Result;
                    outcome = response.Status switch
                    {
                        ModbusStatus.Ok => ModbusOutcome.Ok,
                        ModbusStatus.Exception => ModbusOutcome.Exception,
                        ModbusStatus.CrcError => ModbusOutcome.CrcError,
                        _ => ModbusOutcome.Mismatch,
                    };
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                received = [.. _rx];
                echo = _echoSeen;
                _rx.Clear();
                _pending = null;
                _request = null;
                _wire = null;
            }
            Interlocked.Exchange(ref _lastActivityTicks, Stopwatch.GetTimestamp());
        }
        return new ModbusTransaction(wire, received, outcome, response, sw.Elapsed, echo);
    }
}
