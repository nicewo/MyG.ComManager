using System.Diagnostics;
using System.Runtime.InteropServices;
namespace MYG.UartComManager.Core.Modbus;

public enum ModbusOutcome { Ok, Exception, CrcError, Mismatch, Timeout, Broadcast }

public sealed record ModbusTransaction(byte[] Request, byte[] Received, ModbusOutcome Outcome, ModbusResponse? Response, TimeSpan Elapsed);

/// <summary>
/// Modbus RTU master: verilen yazma işleviyle (seri port) istek gönderir, gelen baytları (<see cref="Feed"/>) cevap tamamlanana
/// ya da zaman aşımına kadar toplar. Aynı anda tek işlem; istekler arasında en az 3.5 karakter sessizlik bırakılır.
/// </summary>
public sealed class ModbusMaster
{
    private readonly object _gate = new();
    private readonly List<byte> _rx = [];
    private byte[]? _request;
    private TaskCompletionSource<ModbusResponse>? _pending;
    private bool _echoChecked;
    private long _lastActivityTicks;

    /// <summary>Bazı USB-RS485 dönüştürücüler gönderdiğini geri okur: cevabın başındaki istek kopyası atlanır.</summary>
    public bool SkipEcho { get; set; }

    /// <summary>Okuma döngüsünden gelen veri. İşlem bekleniyorsa veriyi alır ve true döner (terminale gitmez).</summary>
    public bool Feed(byte[] data)
    {
        lock (_gate)
        {
            if (_pending is null || _request is null) return false;
            _rx.AddRange(data);
            Interlocked.Exchange(ref _lastActivityTicks, Stopwatch.GetTimestamp());

            if (SkipEcho && !_echoChecked)
            {
                if (_rx.Count < _request.Length)
                {
                    // Yankı mı cevap mı henüz belli değil; ön ek isteğe uymuyorsa yankı yok demektir
                    if (!_rx.SequenceEqual(_request.Take(_rx.Count))) _echoChecked = true;
                    else return true;
                }
                else
                {
                    if (_rx.Take(_request.Length).SequenceEqual(_request)) _rx.RemoveRange(0, _request.Length);
                    _echoChecked = true;
                }
            }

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
        lock (_gate)
        {
            _rx.Clear();
            _request = request;
            _pending = tcs;
            _echoChecked = false;
        }

        var sw = Stopwatch.StartNew();
        ModbusResponse? response = null;
        var outcome = ModbusOutcome.Timeout;
        byte[] received;
        try
        {
            await write(request).ConfigureAwait(false);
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
                _rx.Clear();
                _pending = null;
                _request = null;
            }
            Interlocked.Exchange(ref _lastActivityTicks, Stopwatch.GetTimestamp());
        }
        return new ModbusTransaction(request, received, outcome, response, sw.Elapsed);
    }
}
