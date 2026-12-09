using HidSharp;

namespace MYG.UartComManager.Services;

/// <summary>Listede gösterilen bir USB HID cihazı.</summary>
public sealed record HidDeviceInfo(HidDevice Device, string Path, int Vid, int Pid, string Product, string? Manufacturer, string? Serial,
    int InputLength, int OutputLength)
{
    public string Display => $"{Vid:X4}:{Pid:X4}  ·  {Product}";

    public string Detail
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Manufacturer)) parts.Add(Manufacturer!);
            if (!string.IsNullOrWhiteSpace(Serial)) parts.Add($"S/N {Serial}");
            parts.Add($"giriş {InputLength} B · çıkış {OutputLength} B");
            return string.Join("  ·  ", parts);
        }
    }
}

public static class HidCatalog
{
    public static List<HidDeviceInfo> GetDevices()
    {
        var list = new List<HidDeviceInfo>();
        foreach (var d in DeviceList.Local.GetHidDevices())
        {
            int inLen, outLen;
            try
            {
                inLen = d.GetMaxInputReportLength();
                outLen = d.GetMaxOutputReportLength();
            }
            catch (Exception)
            {
                continue;
            }
            list.Add(new HidDeviceInfo(d, d.DevicePath, d.VendorID, d.ProductID,
                Safe(d.GetProductName) ?? "(adsız cihaz)", Safe(d.GetManufacturer), Safe(d.GetSerialNumber), inLen, outLen));
        }
        // Veri alıp verebilen cihazlar (giriş/çıkış raporu olanlar) önce
        return list
            .OrderByDescending(x => x.InputLength > 0 && x.OutputLength > 0)
            .ThenBy(x => x.Vid).ThenBy(x => x.Pid).ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string? Safe(Func<string> get)
    {
        try
        {
            var s = get();
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// Açık bir HID cihazı. Her giriş raporu ayrı bir <see cref="DataReceived"/> olarak gelir (ilk bayt rapor kimliği).
/// Klavye/fare gibi Windows'un tuttuğu cihazlar açılamaz.
/// </summary>
public sealed class HidSession : IAsyncDisposable
{
    private readonly HidStream _stream;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Task _readLoop;
    private int _faulted;
    private int _disposed;

    public event Action<byte[]>? DataReceived;
    public event Action<string>? Faulted;

    public HidDeviceInfo Info { get; }

    private HidSession(HidDeviceInfo info, HidStream stream)
    {
        Info = info;
        _stream = stream;
        _stream.ReadTimeout = 500;
        _stream.WriteTimeout = 3000;
        _readLoop = Task.Factory.StartNew(ReadLoop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public static HidSession Open(HidDeviceInfo info)
    {
        if (!info.Device.TryOpen(out var stream))
        {
            throw new IOException("Cihaz açılamadı (başka bir program kullanıyor olabilir; klavye/fare gibi sistem cihazları açılamaz).");
        }
        return new HidSession(info, stream);
    }

    private void ReadLoop()
    {
        if (Info.InputLength <= 0) return;
        var buffer = new byte[Info.InputLength];
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var n = _stream.Read(buffer, 0, buffer.Length);
                if (n > 0) DataReceived?.Invoke(buffer.AsSpan(0, n).ToArray());
            }
            catch (TimeoutException) { }
            catch (Exception ex) when (!_cts.IsCancellationRequested)
            {
                RaiseFault(ex.Message);
                return;
            }
            catch (Exception)
            {
                return;
            }
        }
    }

    private void RaiseFault(string reason)
    {
        if (Interlocked.Exchange(ref _faulted, 1) == 0) Faulted?.Invoke(reason);
    }

    /// <summary>Çıkış raporu yazar: [rapor kimliği][veri][sıfır dolgu] — uzunluk cihazın çıkış raporu boyutuna tamamlanır.</summary>
    public async Task<byte[]> WriteAsync(byte reportId, byte[] payload)
    {
        if (Info.OutputLength <= 0) throw new InvalidOperationException("Bu cihazın çıkış raporu yok (yalnız okunabilir).");
        if (payload.Length > Info.OutputLength - 1)
        {
            throw new InvalidOperationException($"Veri çok uzun: en fazla {Info.OutputLength - 1} bayt gönderilebilir.");
        }
        var report = new byte[Info.OutputLength];
        report[0] = reportId;
        payload.CopyTo(report, 1);
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(() => _stream.Write(report, 0, report.Length)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
            RaiseFault(ex.Message);
            throw;
        }
        finally
        {
            _writeGate.Release();
        }
        return report;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        await _cts.CancelAsync().ConfigureAwait(false);
        var close = Task.Run(() =>
        {
            try
            {
                _stream.Dispose();
            }
            catch (Exception) { }
        });
        await Task.WhenAny(Task.WhenAll(close, _readLoop), Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        _cts.Dispose();
    }
}
