using System.IO.Ports;

namespace MyG.ComManager.Services;

public sealed record SerialOptions(
    string PortName, int BaudRate, int DataBits, Parity Parity, StopBits StopBits, Handshake Handshake, bool Dtr, bool Rts);

/// <summary>
/// Açık bir seri port. Okuma, DataReceived olayı yerine BaseStream üzerinden ayrı bir döngüde yapılır:
/// arayüz iş parçacığı hiç beklemez, port kapanırken kilitlenme olmaz. USB çıkarılınca okuma hata verir
/// ve <see cref="Faulted"/> bir kez tetiklenir.
/// </summary>
public sealed class SerialSession : IAsyncDisposable
{
    private readonly SerialPort _port;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private Task _readLoop = Task.CompletedTask;
    private int _faulted;
    private int _disposed;

    /// <summary>Gelen veri (arka plan iş parçacığından).</summary>
    public event Action<byte[]>? DataReceived;

    /// <summary>Bağlantı kendiliğinden koptu (arka plan iş parçacığından, bir kez).</summary>
    public event Action<string>? Faulted;

    public SerialOptions Options { get; }

    private SerialSession(SerialOptions options)
    {
        Options = options;
        _port = new SerialPort(options.PortName, options.BaudRate, options.Parity, options.DataBits, options.StopBits)
        {
            Handshake = options.Handshake,
            DtrEnable = options.Dtr,
            RtsEnable = options.Rts,
            ReadTimeout = SerialPort.InfiniteTimeout,
            WriteTimeout = 3000,
            ReadBufferSize = 1 << 16,
            // Parite hatalı baytları '?' (0x3F) ile değiştirme: ham veri görünsün (Modbus/algılama için şart)
            ParityReplace = 0,
            WriteBufferSize = 1 << 14,
        };
    }

    /// <summary>Portu açar ve okumayı başlatır. Hata: UnauthorizedAccessException (port meşgul), IOException, ArgumentException.</summary>
    public static SerialSession Open(SerialOptions options)
    {
        var s = new SerialSession(options);
        try
        {
            s._port.Open();
            s._port.DiscardInBuffer();
        }
        catch
        {
            s._port.Dispose();
            throw;
        }
        s._readLoop = Task.Run(s.ReadLoopAsync);
        return s;
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[8192];
        var stream = _port.BaseStream;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var n = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false);
                if (n <= 0)
                {
                    await Task.Delay(5, _cts.Token).ConfigureAwait(false);
                    continue;
                }
                DataReceived?.Invoke(buffer.AsSpan(0, n).ToArray());
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            RaiseFault(ex.Message);
        }
        catch (Exception)
        {
            // Kapatılırken bekleyen okuma iptal edildi
        }
    }

    private void RaiseFault(string reason)
    {
        if (Interlocked.Exchange(ref _faulted, 1) == 0)
        {
            Faulted?.Invoke(reason);
        }
    }

    public async Task WriteAsync(byte[] data)
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Senkron yazma + WriteTimeout: donanım akış kontrolü karşı taraf hazır olmadığında sonsuza dek beklemez
            await Task.Run(() => _port.Write(data, 0, data.Length)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            RaiseFault(ex.Message);
            throw;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public bool IsOpen => _port.IsOpen;

    public bool Dtr
    {
        get => _port.DtrEnable;
        set => _port.DtrEnable = value;
    }

    public bool Rts
    {
        get => _port.RtsEnable;
        set => _port.RtsEnable = value;
    }

    /// <summary>CTS, DSR, DCD hat durumları. Port kapalıysa / okunamazsa null.</summary>
    public (bool Cts, bool Dsr, bool Cd)? ReadPins()
    {
        try
        {
            if (!_port.IsOpen) return null;
            return (_port.CtsHolding, _port.DsrHolding, _port.CDHolding);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        await _cts.CancelAsync().ConfigureAwait(false);
        // Bazı USB-seri sürücüleri cihaz çekilmişken Close()'da uzun süre bekleyebilir: arayüzü bekletme
        var close = Task.Run(() =>
        {
            try
            {
                _port.Close();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            _port.Dispose();
        });
        await Task.WhenAny(Task.WhenAll(close, _readLoop), Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        _cts.Dispose();
    }
}
