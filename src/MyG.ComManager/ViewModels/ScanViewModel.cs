using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyG.ComManager.Core.Modbus;
using MyG.ComManager.Services;

namespace MyG.ComManager.ViewModels;

/// <summary>Algılamada bulunan bir cihaz / hat ayarı.</summary>
public sealed class ScanHit
{
    public required ScanCombo Combo { get; init; }
    public required int Slave { get; init; }
    public required string Result { get; init; }
    public double Ms { get; init; }
    public bool Echo { get; init; }
    public bool Passive { get; init; }

    public string Settings => $"{Combo.BaudRate} {Combo.Format}";
    public string ProtocolLabel => Combo.ProtocolLabel;
    public string SlaveText => Slave.ToString(CultureInfo.InvariantCulture);
    public string TimeText => Passive ? "dinleme" : $"{Ms:0} ms";
    public string EchoText => Echo ? "yankı var" : "";
}

/// <summary>
/// Modbus RTU / ASCII ve MKS protokolünde hat ayarı + slave adresi algılama.
/// Aktif tarama yalnız okuma sorgusu gönderir (03, adres 0, 1 register / MKS 3A); asla yazmaz.
/// Cevap istisna olsa bile CRC/LRC tutuyorsa ayar doğru kabul edilir.
/// </summary>
public sealed partial class ScanViewModel : ObservableObject
{
    private readonly ModbusSettings _s;
    private readonly Func<string?> _portName;
    private readonly Func<string> _preferredSlave;
    private readonly Func<Task> _releasePort;
    private readonly Func<ScanHit, Task> _apply;
    private readonly Action _save;
    private readonly TerminalFormat _fmt = new();
    private CancellationTokenSource? _cts;

    public ScanViewModel(ModbusSettings settings, Func<string?> portName, Func<string> preferredSlave, Func<Task> releasePort,
        Func<ScanHit, Task> apply, Action save)
    {
        _s = settings;
        _portName = portName;
        _preferredSlave = preferredSlave;
        _releasePort = releasePort;
        _apply = apply;
        _save = save;
        ScanRtu = settings.ScanRtu;
        ScanAscii = settings.ScanAscii;
        ScanMks = settings.ScanMks;
        FullBus = settings.ScanFullBus;
        StopOnFirst = settings.ScanStopOnFirst;
        MarginText = settings.ScanMarginMs.ToString(CultureInfo.InvariantCulture);
        ListenText = settings.ScanListenMs.ToString(CultureInfo.InvariantCulture);
        Hits.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasHits));
    }

    public ObservableCollection<ScanHit> Hits { get; } = [];
    public ObservableCollection<TerminalLine> Log { get; } = [];
    public bool HasHits => Hits.Count > 0;

    public event Action? LogAdded;

    [ObservableProperty] public partial bool ScanRtu { get; set; }
    [ObservableProperty] public partial bool ScanAscii { get; set; }
    [ObservableProperty] public partial bool ScanMks { get; set; }
    [ObservableProperty] public partial bool FullBus { get; set; }
    [ObservableProperty] public partial bool StopOnFirst { get; set; }
    [ObservableProperty] public partial string MarginText { get; set; } = "50";
    [ObservableProperty] public partial string ListenText { get; set; } = "1500";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(StartActiveCommand), nameof(StartListenCommand), nameof(StopCommand), nameof(ConnectCommand))]
    public partial bool IsScanning { get; set; }

    public bool IsIdle => !IsScanning;

    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial string ProgressText { get; set; } = "";
    [ObservableProperty] public partial string Summary { get; set; } = "Seri portu seç (bağlı olması gerekmez), sonra Tara ya da Dinle.";

    partial void OnScanRtuChanged(bool value) => _s.ScanRtu = value;
    partial void OnScanAsciiChanged(bool value) => _s.ScanAscii = value;
    partial void OnScanMksChanged(bool value) => _s.ScanMks = value;
    partial void OnFullBusChanged(bool value) => _s.ScanFullBus = value;
    partial void OnStopOnFirstChanged(bool value) => _s.ScanStopOnFirst = value;

    partial void OnMarginTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms is >= 10 and <= 2000) _s.ScanMarginMs = ms;
    }

    partial void OnListenTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms is >= 200 and <= 30000) _s.ScanListenMs = ms;
    }

    private bool CanStart() => !IsScanning;
    private bool CanStop() => IsScanning;
    private bool CanConnect(ScanHit? hit) => !IsScanning && hit is not null;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop() => _cts?.Cancel();

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private Task ConnectAsync(ScanHit? hit) => hit is null ? Task.CompletedTask : _apply(hit);

    // ================= Aktif tarama =================

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartActiveAsync()
    {
        if (!ScanRtu && !ScanAscii && !ScanMks)
        {
            Summary = "En az bir protokol seç (RTU / ASCII / MKS).";
            return Task.CompletedTask;
        }
        return RunAsync(ActiveAsync);
    }

    private async Task ActiveAsync(string port, CancellationToken ct)
    {
        var combos = ScanPlan.Build(ScanRtu, ScanAscii, ScanMks);
        byte? preferred = byte.TryParse(_preferredSlave(), NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : null;
        var groups = combos.GroupBy(c => (c.BaudRate, c.DataBits, c.Parity, c.StopBits)).ToList();
        var noisy = new List<string>();
        var margin = _s.ScanMarginMs;
        var done = 0;
        Write(LineKind.Info, $"{port}: {combos.Count} kombinasyon, {groups.Count} hat ayarı denenecek. Yalnız okuma sorgusu gönderilir.");

        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            var first = group.First();
            await using var line = await OpenLineAsync(port, first, ct);
            if (line is null)
            {
                done += group.Count();
                continue;
            }

            var stop = false;
            foreach (var combo in group)
            {
                ct.ThrowIfCancellationRequested();
                Progress = (double)done / combos.Count;
                ProgressText = $"{combo}  ({done + 1}/{combos.Count})";
                done++;

                var mks = combo.Protocol == ScanProtocol.Mks;
                var quick = ScanPlan.QuickAddresses(preferred, mks);
                var timeout = combo.ProbeTimeout(margin);
                var (hits, noise) = await ProbeAsync(line, combo, quick, timeout, ct);
                if (hits == 0)
                {
                    if (noise) noisy.Add(combo.ToString());
                    continue;
                }

                if (FullBus)
                {
                    var max = mks ? 255 : 247;
                    var rest = Enumerable.Range(1, max).Select(a => (byte)a).Where(a => !quick.Contains(a)).ToList();
                    Write(LineKind.Info, $"{combo}: hattın tamamı taranıyor (1–{max})...");
                    await ProbeAsync(line, combo, rest, timeout, ct, full: true);
                }
                if (StopOnFirst)
                {
                    stop = true;
                    break;
                }
            }
            if (stop) break;
        }

        Progress = 1;
        Finish(noisy);
    }

    /// <returns>Bulunan cihaz sayısı ve bu ayarda çözülemeyen veri gelip gelmediği.</returns>
    private async Task<(int Hits, bool Noise)> ProbeAsync(OpenLine line, ScanCombo combo, IReadOnlyList<byte> addresses, TimeSpan timeout,
        CancellationToken ct, bool full = false)
    {
        var hits = 0;
        var noise = false;
        line.Master.Ascii = combo.Protocol == ScanProtocol.Ascii;
        for (var i = 0; i < addresses.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var addr = addresses[i];
            if (full) ProgressText = $"{combo}: adres {addr}  ({i + 1}/{addresses.Count})";

            if (combo.Protocol == ScanProtocol.Mks)
            {
                var (ok, echo, ms, junk) = await ProbeMksAsync(line, addr, timeout, ct);
                if (ok)
                {
                    hits++;
                    AddHit(new ScanHit { Combo = combo, Slave = addr, Result = "MKS cevap verdi (Modbus kapalı)", Ms = ms, Echo = echo });
                }
                noise |= junk;
                continue;
            }

            ModbusTransaction t;
            try
            {
                t = await line.Master.TransactAsync(line.Session.WriteAsync, combo.BaudRate,
                    ModbusRtu.ReadRequest(addr, ModbusFunction.ReadHoldingRegisters, 0, 1), timeout, ct);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
            {
                Write(LineKind.Warn, $"{combo}: gönderilemedi ({ex.Message})");
                return (hits, noise);
            }
            switch (t.Outcome)
            {
                case ModbusOutcome.Ok:
                    hits++;
                    AddHit(new ScanHit { Combo = combo, Slave = addr, Result = "Normal cevap", Ms = t.Elapsed.TotalMilliseconds, Echo = t.Echo });
                    break;
                case ModbusOutcome.Exception:
                    hits++;
                    AddHit(new ScanHit
                    {
                        Combo = combo, Slave = addr, Ms = t.Elapsed.TotalMilliseconds, Echo = t.Echo,
                        Result = $"İstisna {t.Response!.ExceptionCode:X2} (adres 0 yok; ayar doğru)",
                    });
                    break;
                case ModbusOutcome.CrcError or ModbusOutcome.Mismatch:
                    noise = true;
                    break;
                case ModbusOutcome.Timeout when t.Received.Length > 0:
                    noise = true;
                    break;
            }
        }
        return (hits, noise);
    }

    private static async Task<(bool Ok, bool Echo, double Ms, bool Junk)> ProbeMksAsync(OpenLine line, byte addr, TimeSpan timeout, CancellationToken ct)
    {
        var req = MksProtocol.Request(addr, MksProtocol.ReadEnStatus);
        line.ClearRaw();
        var sw = Stopwatch.StartNew();
        try
        {
            await line.Session.WriteAsync(req);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            return (false, false, 0, false);
        }
        while (sw.Elapsed < timeout + TimeSpan.FromMilliseconds(20))
        {
            await Task.Delay(3, ct);
            var raw = line.RawSnapshot();
            if (MksProtocol.TryFindResponse(raw, addr, MksProtocol.ReadEnStatus, 1, out _))
            {
                var echo = raw.Length >= req.Length && raw.AsSpan(0, req.Length).SequenceEqual(req);
                return (true, echo, sw.Elapsed.TotalMilliseconds, false);
            }
        }
        var rest = line.RawSnapshot();
        var onlyEcho = rest.Length <= req.Length && rest.AsSpan().SequenceEqual(req.AsSpan(0, rest.Length));
        await Task.Delay(5, ct);
        return (false, false, 0, rest.Length > 0 && !onlyEcho);
    }

    // ================= Pasif dinleme =================

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartListenAsync() => RunAsync(ListenAsync);

    private async Task ListenAsync(string port, CancellationToken ct)
    {
        var combos = ScanPlan.BuildListen();
        var listen = TimeSpan.FromMilliseconds(_s.ScanListenMs);
        var noisy = new List<string>();
        var anyData = false;
        Write(LineKind.Info, $"{port}: {combos.Count} ayar × {listen.TotalSeconds:0.#} sn dinlenecek. Hiçbir şey gönderilmez.");

        for (var i = 0; i < combos.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var combo = combos[i];
            Progress = (double)i / combos.Count;
            ProgressText = $"{combo.BaudRate} {combo.Format} dinleniyor  ({i + 1}/{combos.Count})";
            byte[] raw;
            await using (var line = await OpenLineAsync(port, combo, ct))
            {
                if (line is null) continue;
                await Task.Delay(listen, ct);
                raw = line.RawSnapshot();
            }
            if (raw.Length == 0) continue;
            anyData = true;

            var frames = ModbusSniffer.Analyze(raw);
            var rtu = frames.Where(f => !f.Ascii).ToList();
            var ascii = frames.Where(f => f.Ascii).ToList();
            var found = false;
            if (rtu.Count >= 2)
            {
                found = true;
                AddListenHits(combo with { Protocol = ScanProtocol.Rtu }, rtu);
            }
            if (ascii.Count >= 1)
            {
                found = true;
                AddListenHits(combo with { Protocol = ScanProtocol.Ascii }, ascii);
            }
            if (!found)
            {
                noisy.Add($"{combo.BaudRate} {combo.Format}");
                continue;
            }
            if (StopOnFirst) break;
        }

        Progress = 1;
        if (!anyData)
        {
            Summary = "Hiçbir ayarda hatta veri görülmedi: hatta konuşan bir master yok ya da A/B bağlı değil. Aktif taramayı dene.";
            Write(LineKind.Warn, Summary);
            return;
        }
        Finish(noisy);
    }

    private void AddListenHits(ScanCombo combo, List<SniffedFrame> frames)
    {
        foreach (var g in frames.GroupBy(f => f.Slave).OrderBy(g => g.Key))
        {
            var fcs = string.Join(", ", g.Select(f => f.Function.ToString("X2", CultureInfo.InvariantCulture)).Distinct());
            AddHit(new ScanHit
            {
                Combo = combo, Slave = g.Key, Passive = true,
                Result = $"Dinleme: {g.Count()} çerçeve, fonksiyon {fcs}" + (g.Any(f => f.IsException) ? ", istisna var" : ""),
            });
        }
    }

    // ================= Ortak =================

    private async Task RunAsync(Func<string, CancellationToken, Task> work)
    {
        var port = _portName();
        if (string.IsNullOrEmpty(port))
        {
            Summary = "Önce soldan bir COM port seç (Seri port kipi).";
            return;
        }
        Hits.Clear();
        Log.Clear();
        _save();
        await _releasePort();
        _cts = new CancellationTokenSource();
        IsScanning = true;
        Progress = 0;
        var sw = Stopwatch.StartNew();
        try
        {
            await work(port, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            Summary = $"Durduruldu. {Hits.Count} cihaz bulundu.";
            Write(LineKind.Warn, Summary);
        }
        catch (PortBusyException ex)
        {
            Summary = ex.Message;
            Write(LineKind.Error, ex.Message);
        }
        finally
        {
            IsScanning = false;
            ProgressText = $"Süre: {sw.Elapsed.TotalSeconds:0.0} sn";
            _cts.Dispose();
            _cts = null;
        }
    }

    private void Finish(List<string> noisy)
    {
        if (Hits.Count > 0)
        {
            var settings = string.Join(", ", Hits.Select(h => $"{h.Settings} {h.ProtocolLabel}").Distinct());
            Summary = $"{Hits.Count} cihaz bulundu: {settings}. Satırdaki 'Bağlan' ile bu ayarlarla bağlan.";
            Write(LineKind.Success, Summary);
            return;
        }
        Summary = noisy.Count > 0
            ? $"Cevap çözülemedi ama şu ayarlarda hatta veri var: {string.Join(", ", noisy.Take(6))}{(noisy.Count > 6 ? "…" : "")}. A/B ters, parite/stop yanlış ya da cihaz başka protokol konuşuyor olabilir."
            : "Hiçbir ayarda cevap yok. A/B kablolarını ve cihaz beslemesini kontrol et; slave adresi 1–3 dışındaysa 'Tüm hat' seçeneğini aç ya da Slave kutusuna adresi yaz.";
        Write(LineKind.Warn, Summary);
    }

    private void AddHit(ScanHit hit)
    {
        Hits.Add(hit);
        Write(LineKind.Success, $"Bulundu: {hit.Settings} {hit.ProtocolLabel}, slave {hit.Slave} — {hit.Result}" + (hit.Echo ? " (dönüştürücü yankı yapıyor)" : ""));
    }

    private void Write(LineKind kind, string message)
    {
        Log.Add(TerminalLine.Message(DateTime.Now, kind, _fmt, message));
        while (Log.Count > 500) Log.RemoveAt(0);
        LogAdded?.Invoke();
    }

    private async Task<OpenLine?> OpenLineAsync(string port, ScanCombo combo, CancellationToken ct)
    {
        var options = new SerialOptions(port, combo.BaudRate, combo.DataBits,
            combo.Parity switch { SerialParity.Even => Parity.Even, SerialParity.Odd => Parity.Odd, _ => Parity.None },
            combo.StopBits == 2 ? StopBits.Two : StopBits.One, Handshake.None, Dtr: false, Rts: false);
        try
        {
            var session = await Task.Run(() => SerialSession.Open(options), ct);
            // Dönüştürücünün açılış çöpü geçsin
            await Task.Delay(20, ct);
            return new OpenLine(session);
        }
        catch (UnauthorizedAccessException)
        {
            throw new PortBusyException($"{port} açılamadı: başka bir program kullanıyor (ya da uygulamanın başka bir kopyası).");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            Write(LineKind.Warn, $"{combo.BaudRate} {combo.Format}: port bu ayarla açılamadı ({ex.Message}) — atlandı.");
            return null;
        }
    }

    private sealed class PortBusyException(string message) : Exception(message);

    /// <summary>Tarama için açılan port: gelen veri ya Modbus master'a ya da ham tampona gider.</summary>
    private sealed class OpenLine : IAsyncDisposable
    {
        private readonly object _gate = new();
        private readonly List<byte> _raw = [];

        public OpenLine(SerialSession session)
        {
            Session = session;
            Master = new ModbusMaster { SkipEcho = true };
            session.DataReceived += data =>
            {
                if (Master.Feed(data)) return;
                lock (_gate)
                {
                    _raw.AddRange(data);
                    if (_raw.Count > 1 << 20) _raw.RemoveRange(0, _raw.Count - (1 << 20));
                }
            };
        }

        public SerialSession Session { get; }
        public ModbusMaster Master { get; }

        public void ClearRaw()
        {
            lock (_gate) _raw.Clear();
        }

        public byte[] RawSnapshot()
        {
            lock (_gate) return [.. _raw];
        }

        public ValueTask DisposeAsync() => Session.DisposeAsync();
    }
}
