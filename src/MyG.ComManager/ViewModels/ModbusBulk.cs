using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyG.ComManager.Core.Modbus;

namespace MyG.ComManager.ViewModels;

public enum BulkRowStatus { None, Written, Verified, Mismatch, Error }

public enum ModbusView { Live, Bulk, Scan, Template }

/// <summary>Toplu aktarım tablosunda bir adres; değer elle düzenlenebilir.</summary>
public sealed partial class BulkRow : ObservableObject
{
    private readonly Func<ValueFormat> _format;

    public BulkRow(ushort address, ushort value, bool isBit, Func<ValueFormat> format)
    {
        Address = address;
        IsBit = isBit;
        _format = format;
        DeltaName = ModbusAddress.DeltaName(address, isBit) ?? "";
        SetValue(value);
    }

    public ushort Address { get; }
    public string AddressText => Address.ToString(CultureInfo.InvariantCulture);
    public string HexAddress => "0x" + Address.ToString("X4", CultureInfo.InvariantCulture);
    public string DeltaName { get; }
    public bool IsBit { get; }
    public ushort Value { get; private set; }

    [ObservableProperty] public partial string RawHex { get; set; } = "";
    [ObservableProperty] public partial bool HasError { get; set; }
    [ObservableProperty] public partial bool Edited { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsBad), nameof(IsGood))]
    public partial BulkRowStatus Status { get; set; }

    [ObservableProperty] public partial string Detail { get; set; } = "";

    public bool IsBad => Status is BulkRowStatus.Mismatch or BulkRowStatus.Error;
    public bool IsGood => Status is BulkRowStatus.Written or BulkRowStatus.Verified;

    public string StatusText => Status switch
    {
        BulkRowStatus.Written => "yazıldı",
        BulkRowStatus.Verified => "✓ doğru",
        BulkRowStatus.Mismatch => "✗ " + Detail,
        BulkRowStatus.Error => "✗ hata",
        _ => "",
    };

    private string _valueText = "";

    /// <summary>Düzenlenebilir değer (seçili 16 bit formatta; bitte 0/1).</summary>
    public string ValueText
    {
        get => _valueText;
        set
        {
            if (_valueText == value) return;
            _valueText = value;
            OnPropertyChanged();
            try
            {
                var v = IsBit
                    ? (ushort)(RegisterFormat.ParseBits(value) is [var b] ? (b ? 1 : 0) : throw new FormatException())
                    : RegisterFormat.ParseValues(value.Replace(" ", "", StringComparison.Ordinal), FormatFor(_format(), value), false) is [var r] ? r : throw new FormatException();
                Edited |= v != Value;
                Value = v;
                RawHex = IsBit ? v.ToString(CultureInfo.InvariantCulture) : v.ToString("X4", CultureInfo.InvariantCulture);
                HasError = false;
                Status = BulkRowStatus.None;
            }
            catch (FormatException)
            {
                HasError = true;
            }
        }
    }

    private static ValueFormat FormatFor(ValueFormat f, string text) =>
        text.StartsWith('-') ? ValueFormat.Int16 : RegisterFormat.Is32Bit(f) ? ValueFormat.UInt16 : f;

    public void SetValue(ushort value)
    {
        Value = value;
        RawHex = IsBit ? value.ToString(CultureInfo.InvariantCulture) : value.ToString("X4", CultureInfo.InvariantCulture);
        _valueText = IsBit ? value.ToString(CultureInfo.InvariantCulture) : Display(value);
        OnPropertyChanged(nameof(ValueText));
        HasError = false;
    }

    public void Reformat()
    {
        if (!HasError) SetValue(Value);
    }

    private string Display(ushort v)
    {
        var f = _format();
        return RegisterFormat.Format16(v, RegisterFormat.Is32Bit(f) ? ValueFormat.UInt16 : f).Replace(" ", "", StringComparison.Ordinal);
    }
}

/// <summary>Toplu oku → düzenle / CSV → başka slave'e yaz → doğrula.</summary>
public sealed partial class ModbusViewModel
{
    private CancellationTokenSource? _bulkCts;
    private byte? _bulkSnapshotSlave;
    private ModbusFunction? _bulkSnapshotFunction;

    /// <summary>Görünüm verir: soruyu gösterir, Evet ise true.</summary>
    public Func<string, bool>? Confirm { get; set; }

    public ObservableCollection<BulkRow> BulkRows { get; } = [];

    /// <summary>Modbus sayfasının alt sekmesi.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLiveView), nameof(IsBulkView), nameof(IsScanView), nameof(IsNotScanView), nameof(IsTemplateView), nameof(IsNotTemplateView))]
    public partial ModbusView View { get; set; }

    public bool IsNotScanView => View != ModbusView.Scan;
    public bool IsTemplateView => View == ModbusView.Template;
    public bool IsNotTemplateView => View != ModbusView.Template;

    public bool IsLiveView => View == ModbusView.Live;
    public bool IsBulkView => View == ModbusView.Bulk;
    public bool IsScanView => View == ModbusView.Scan;

    [ObservableProperty] public partial string BulkSlaveText { get; set; } = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BulkCountHint))]
    public partial ModbusFunction BulkFunction { get; set; }

    [ObservableProperty] public partial string BulkAddressText { get; set; } = "0";
    [ObservableProperty] public partial string BulkCountText { get; set; } = "100";
    [ObservableProperty] public partial string TargetSlaveText { get; set; } = "2";
    [ObservableProperty] public partial bool BulkSingleWrites { get; set; }
    [ObservableProperty] public partial string BulkBlockSizeText { get; set; } = "100";
    [ObservableProperty] public partial bool BulkVerify { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BulkWriteModeLabelMulti), nameof(BulkWriteModeLabelSingle))]
    public partial bool BulkIsBits { get; set; }

    public string BulkWriteModeLabelMulti => BulkIsBits ? "15 Çoklu coil (blok)" : "16 Çoklu register (blok)";
    public string BulkWriteModeLabelSingle => BulkIsBits ? "05 Tek tek coil" : "06 Tek tek register";
    public string BulkCountHint => ModbusRtu.IsBitFunction(BulkFunction) ? "Adet (blok başına en çok 2000)" : "Adet (blok başına en çok 125)";

    [ObservableProperty] public partial string BulkInfo { get; set; } = "Henüz veri yok: kaynaktan oku ya da CSV içe aktar";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BulkReadCommand), nameof(BulkWriteCommand), nameof(BulkStopCommand))]
    [NotifyPropertyChangedFor(nameof(IsBulkIdle), nameof(CanOpenScan))]
    public partial bool IsBulkRunning { get; set; }

    public bool IsBulkIdle => !IsBulkRunning;

    [ObservableProperty] public partial double BulkProgress { get; set; }
    [ObservableProperty] public partial string BulkProgressText { get; set; } = "";

    public bool HasBulkRows => BulkRows.Count > 0;

    private void LoadBulkSettings()
    {
        View = Enum.TryParse<ModbusView>(_s.View, out var v) ? v : _s.BulkView ? ModbusView.Bulk : ModbusView.Live;
        BulkSlaveText = _s.BulkSourceSlave.ToString(CultureInfo.InvariantCulture);
        BulkFunction = ReadFunctions.Any(o => o.Value == _s.BulkFunction) ? _s.BulkFunction : ModbusFunction.ReadHoldingRegisters;
        BulkAddressText = _s.BulkAddress;
        BulkCountText = _s.BulkCount.ToString(CultureInfo.InvariantCulture);
        TargetSlaveText = _s.BulkTargetSlave.ToString(CultureInfo.InvariantCulture);
        BulkSingleWrites = _s.BulkSingleWrites;
        BulkBlockSizeText = _s.BulkBlockSize.ToString(CultureInfo.InvariantCulture);
        BulkVerify = _s.BulkVerify;
        BulkRows.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasBulkRows));
            BulkWriteCommand.NotifyCanExecuteChanged();
        };
    }

    partial void OnViewChanged(ModbusView value)
    {
        _s.View = value.ToString();
        _s.BulkView = value == ModbusView.Bulk;
        if (value != ModbusView.Live) IsPolling = false;
        if (value != ModbusView.Template) IsTemplatePolling = false;
    }

    partial void OnBulkSlaveTextChanged(string value)
    {
        if (byte.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var b) && b is >= 1 and <= 247) _s.BulkSourceSlave = b;
    }

    partial void OnBulkFunctionChanged(ModbusFunction value) => _s.BulkFunction = value;
    partial void OnBulkAddressTextChanged(string value) => _s.BulkAddress = value;

    partial void OnBulkCountTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0) _s.BulkCount = n;
    }

    partial void OnTargetSlaveTextChanged(string value)
    {
        if (byte.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var b) && b <= 247) _s.BulkTargetSlave = b;
    }

    partial void OnBulkSingleWritesChanged(bool value) => _s.BulkSingleWrites = value;

    partial void OnBulkBlockSizeTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0) _s.BulkBlockSize = n;
    }

    partial void OnBulkVerifyChanged(bool value) => _s.BulkVerify = value;

    private bool CanBulkRead() => IsConnected && !IsBulkRunning;
    private bool CanBulkWrite() => IsConnected && !IsBulkRunning && BulkRows.Count > 0;
    private bool CanBulkStop() => IsBulkRunning;

    // ================= Toplu okuma =================

    [RelayCommand(CanExecute = nameof(CanBulkRead))]
    private async Task BulkReadAsync()
    {
        if (!byte.TryParse(BulkSlaveText, NumberStyles.None, CultureInfo.InvariantCulture, out var slave) || slave is < 1 or > 247)
        {
            Fail($"Geçersiz kaynak slave: '{BulkSlaveText}' (1–247)");
            return;
        }
        if (!ModbusAddress.TryParse(BulkAddressText, out var start, out _))
        {
            Fail($"Geçersiz başlangıç adresi: '{BulkAddressText}'");
            return;
        }
        if (!int.TryParse(BulkCountText, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1 || start + count > 0x10000)
        {
            Fail($"Geçersiz adet: '{BulkCountText}' (1–{0x10000 - start})");
            return;
        }

        var fc = BulkFunction;
        var bits = ModbusRtu.IsBitFunction(fc);
        var blocks = ModbusBulk.Split(start, count, bits ? ModbusRtu.MaxReadBits : ModbusRtu.MaxReadRegisters);
        var points = new List<ModbusPoint>(count);

        await RunBulkAsync(async ct =>
        {
            for (var i = 0; i < blocks.Count; i++)
            {
                var b = blocks[i];
                BulkProgressText = $"Okunuyor: blok {i + 1}/{blocks.Count} (adres {b.Address}–{b.Address + b.Count - 1})";
                var t = await TransactWithRetryAsync(ModbusRtu.ReadRequest(slave, fc, b.Address, b.Count), ct);
                if (t?.Outcome != ModbusOutcome.Ok || t.Response is null)
                {
                    Fail($"Toplu okuma durdu: {b.Address} adresli blok okunamadı ({LastResult}). Okunan {points.Count} değer tabloya alınmadı.");
                    return;
                }
                var values = bits
                    ? ModbusRtu.Bits(t.Response.Data, b.Count).Select(x => x ? (ushort)1 : (ushort)0)
                    : ModbusRtu.Registers(t.Response.Data);
                var a = b.Address;
                foreach (var v in values) points.Add(new ModbusPoint(a++, v));
                BulkProgress = (i + 1.0) / blocks.Count;
            }

            ShowSnapshot(new ModbusSnapshot { IsBits = bits, Slave = slave, Function = fc, Points = points });
            LastOk = true;
            LastResult = $"Toplu okuma tamam: slave {slave}'den {points.Count} {(bits ? "bit" : "register")} ({blocks.Count} istek)";
            AddTrafficMessage(LineKind.Success, LastResult);
        });
    }

    // ================= Toplu yazma =================

    [RelayCommand(CanExecute = nameof(CanBulkWrite))]
    private async Task BulkWriteAsync()
    {
        if (BulkRows.FirstOrDefault(r => r.HasError) is { } bad)
        {
            Fail($"{bad.AddressText} adresindeki değer geçersiz: '{bad.ValueText}'. Düzeltip tekrar dene.");
            return;
        }
        if (!byte.TryParse(TargetSlaveText, NumberStyles.None, CultureInfo.InvariantCulture, out var target) || target > 247)
        {
            Fail($"Geçersiz hedef slave: '{TargetSlaveText}' (1–247, 0 = yayın)");
            return;
        }
        if (!int.TryParse(BulkBlockSizeText, NumberStyles.None, CultureInfo.InvariantCulture, out var block) || block < 1)
        {
            Fail($"Geçersiz blok boyutu: '{BulkBlockSizeText}'");
            return;
        }

        var bits = BulkIsBits;
        var max = BulkSingleWrites ? 1 : Math.Min(block, bits ? ModbusRtu.MaxWriteBits : ModbusRtu.MaxWriteRegisters);
        var rows = BulkRows.ToDictionary(r => r.Address);
        var runs = ModbusBulk.Runs(BulkRows.Select(r => new ModbusPoint(r.Address, r.Value)), max);
        var kind = bits ? "bit (coil)" : "register";
        var method = BulkSingleWrites ? (bits ? "05 tek tek" : "06 tek tek") : (bits ? "15 çoklu" : "16 çoklu");
        var first = BulkRows.Min(r => r.Address);
        var last = BulkRows.Max(r => r.Address);
        var question =
            $"Slave {target}{(target == 0 ? " (YAYIN: hattaki TÜM cihazlar)" : "")} cihazına {BulkRows.Count} {kind} yazılacak.\n\n" +
            $"Adresler: {first} – {last}" + (ModbusAddress.DeltaName(first, bits) is { } dn ? $"  ({dn} – {ModbusAddress.DeltaName(last, bits)})" : "") + "\n" +
            $"Yöntem: {method}, {runs.Count} istek\n" +
            (_bulkSnapshotSlave is { } src ? $"Değerlerin kaynağı: slave {src}\n" : "") +
            "\nCihazdaki mevcut değerlerin üzerine yazılır. Devam edilsin mi?";
        if (Confirm is not null && !Confirm(question)) return;

        foreach (var r in BulkRows) r.Status = BulkRowStatus.None;

        await RunBulkAsync(async ct =>
        {
            var written = 0;
            for (var i = 0; i < runs.Count; i++)
            {
                var (addr, values) = runs[i];
                BulkProgressText = $"Yazılıyor: {i + 1}/{runs.Count} (adres {addr}{(values.Length > 1 ? $"–{addr + values.Length - 1}" : "")})";
                var request = bits
                    ? values.Length == 1 && BulkSingleWrites
                        ? ModbusRtu.WriteSingleCoil(target, addr, values[0] != 0)
                        : ModbusRtu.WriteMultipleCoils(target, addr, values.Select(v => v != 0).ToArray())
                    : values.Length == 1 && BulkSingleWrites
                        ? ModbusRtu.WriteSingleRegister(target, addr, values[0])
                        : ModbusRtu.WriteMultipleRegisters(target, addr, values);
                var t = await TransactWithRetryAsync(request, ct);
                if (t?.Outcome is not (ModbusOutcome.Ok or ModbusOutcome.Broadcast))
                {
                    for (var k = 0; k < values.Length; k++) rows[(ushort)(addr + k)].Status = BulkRowStatus.Error;
                    var hint = t?.Outcome == ModbusOutcome.Exception && t.Response?.ExceptionCode == 0x01 && !BulkSingleWrites
                        ? " Cihaz çoklu yazmayı desteklemiyor olabilir: 'Tek tek' yöntemini dene."
                        : "";
                    Fail($"Toplu yazma durdu: {addr} adresine yazılamadı ({LastResult}). {written}/{BulkRows.Count} yazıldı.{hint}");
                    return;
                }
                for (var k = 0; k < values.Length; k++) rows[(ushort)(addr + k)].Status = BulkRowStatus.Written;
                written += values.Length;
                BulkProgress = (i + 1.0) / runs.Count * (BulkVerify && target != 0 ? 0.5 : 1);
            }

            if (!BulkVerify || target == 0)
            {
                LastOk = true;
                LastResult = $"Toplu yazma tamam: slave {target}'e {written} {kind} yazıldı ({runs.Count} istek)" + (target == 0 ? " — yayında doğrulama yapılamaz" : "");
                AddTrafficMessage(LineKind.Success, LastResult);
                return;
            }

            // Geri oku ve karşılaştır
            var readFc = bits ? ModbusFunction.ReadCoils : ModbusFunction.ReadHoldingRegisters;
            var readRuns = ModbusBulk.Runs(BulkRows.Select(r => new ModbusPoint(r.Address, r.Value)), bits ? ModbusRtu.MaxReadBits : ModbusRtu.MaxReadRegisters);
            var mismatches = 0;
            for (var i = 0; i < readRuns.Count; i++)
            {
                var (addr, expected) = readRuns[i];
                BulkProgressText = $"Doğrulanıyor: {i + 1}/{readRuns.Count}";
                var t = await TransactWithRetryAsync(ModbusRtu.ReadRequest(target, readFc, addr, (ushort)expected.Length), ct);
                if (t?.Outcome != ModbusOutcome.Ok || t.Response is null)
                {
                    Fail($"Yazma tamam ama doğrulama okuması başarısız ({LastResult}). Cihaz {(bits ? "01" : "03")} okumayı desteklemiyor olabilir.");
                    return;
                }
                var actual = bits
                    ? ModbusRtu.Bits(t.Response.Data, expected.Length).Select(x => x ? (ushort)1 : (ushort)0).ToArray()
                    : ModbusRtu.Registers(t.Response.Data);
                for (var k = 0; k < expected.Length; k++)
                {
                    var row = rows[(ushort)(addr + k)];
                    if (actual[k] == expected[k])
                    {
                        row.Status = BulkRowStatus.Verified;
                    }
                    else
                    {
                        row.Detail = $"cihazda {actual[k]}";
                        row.Status = BulkRowStatus.Mismatch;
                        mismatches++;
                    }
                }
                BulkProgress = 0.5 + (i + 1.0) / readRuns.Count * 0.5;
            }
            LastOk = mismatches == 0;
            LastResult = mismatches == 0
                ? $"Toplu yazma tamam ve doğrulandı: slave {target}, {written} {kind}"
                : $"Yazıldı ama {mismatches} adres farklı okundu (salt okunur / sınır dışı / cihaz kendi değiştiriyor olabilir) — tabloda ✗ işaretli";
            AddTrafficMessage(mismatches == 0 ? LineKind.Success : LineKind.Warn, LastResult);
        });
    }

    [RelayCommand(CanExecute = nameof(CanBulkStop))]
    private void BulkStop() => _bulkCts?.Cancel();

    [RelayCommand]
    private void BulkClear()
    {
        BulkRows.Clear();
        _bulkSnapshotSlave = null;
        _bulkSnapshotFunction = null;
        BulkInfo = "Henüz veri yok: kaynaktan oku ya da CSV içe aktar";
        BulkProgress = 0;
        BulkProgressText = "";
    }

    private async Task RunBulkAsync(Func<CancellationToken, Task> work)
    {
        IsPolling = false;
        _bulkCts = new CancellationTokenSource();
        IsBulkRunning = true;
        BulkProgress = 0;
        try
        {
            await work(_bulkCts.Token);
        }
        catch (OperationCanceledException)
        {
            Fail("Toplu işlem durduruldu.");
        }
        finally
        {
            IsBulkRunning = false;
            BulkProgressText = "";
            _bulkCts.Dispose();
            _bulkCts = null;
            _save();
        }
    }

    /// <summary>Zaman aşımı / CRC / uyumsuz cevapta 2 kez daha dener (hat gürültüsü). İstisna cevabında denemez.</summary>
    private async Task<ModbusTransaction?> TransactWithRetryAsync(byte[] request, CancellationToken ct)
    {
        ModbusTransaction? t = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            t = await TransactAsync(request, ct);
            if (t is null) ct.ThrowIfCancellationRequested();
            if (t?.Outcome is ModbusOutcome.Ok or ModbusOutcome.Broadcast or ModbusOutcome.Exception || t is null) return t;
        }
        return t;
    }

    // ================= Tablo / CSV =================

    private void ShowSnapshot(ModbusSnapshot snap)
    {
        BulkRows.Clear();
        BulkIsBits = snap.IsBits;
        foreach (var p in snap.Points.OrderBy(p => p.Address)) BulkRows.Add(new BulkRow(p.Address, p.Value, snap.IsBits, () => Format));
        _bulkSnapshotSlave = snap.Slave;
        _bulkSnapshotFunction = snap.Function;
        var range = BulkRows.Count == 0 ? "" : $"{BulkRows[0].AddressText}–{BulkRows[^1].AddressText}";
        BulkInfo = $"{BulkRows.Count} {(snap.IsBits ? "bit" : "register")}  ·  adres {range}" +
            (snap.Slave is { } s ? $"  ·  kaynak slave {s}" : "") +
            (snap.Function is { } f ? $"  ·  {ModbusRtu.FunctionLabel(f)}" : "") +
            $"  ·  {snap.Time:HH:mm:ss}";
    }

    private void ReformatBulkRows()
    {
        foreach (var r in BulkRows) r.Reformat();
    }

    public ModbusSnapshot CurrentSnapshot() => new()
    {
        IsBits = BulkIsBits,
        Slave = _bulkSnapshotSlave,
        Function = _bulkSnapshotFunction,
        Points = BulkRows.Select(r => new ModbusPoint(r.Address, r.Value)).ToList(),
    };

    public string SuggestedCsvName() =>
        $"modbus_slave{_bulkSnapshotSlave?.ToString(CultureInfo.InvariantCulture) ?? "x"}_{(BulkRows.Count > 0 ? BulkRows[0].AddressText : "0")}_{BulkRows.Count}_{DateTime.Now:yyyyMMdd_HHmm}.csv";

    public void ExportCsv(string path)
    {
        try
        {
            File.WriteAllText(path, CurrentSnapshot().ToCsv(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            LastOk = true;
            LastResult = $"Dışa aktarıldı: {Path.GetFileName(path)} ({BulkRows.Count} satır)";
            AddTrafficMessage(LineKind.Success, LastResult);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail($"Kaydedilemedi: {ex.Message}");
        }
    }

    public void ImportCsv(string path)
    {
        try
        {
            var snap = ModbusSnapshot.ParseCsv(File.ReadAllText(path));
            ShowSnapshot(snap);
            if (snap.Slave is { } s) BulkSlaveText = s.ToString(CultureInfo.InvariantCulture);
            LastOk = true;
            LastResult = $"İçe aktarıldı: {Path.GetFileName(path)} — {snap.Points.Count} {(snap.IsBits ? "bit" : "register")}. Hedef slave'i seçip 'Toplu yaz'a bas.";
            AddTrafficMessage(LineKind.Success, LastResult);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            Fail($"İçe aktarılamadı: {ex.Message}");
        }
    }
}
