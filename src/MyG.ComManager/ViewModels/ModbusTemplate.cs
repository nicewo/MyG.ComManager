using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyG.ComManager.Core;
using MyG.ComManager.Core.Modbus;
using MyG.ComManager.Services;

namespace MyG.ComManager.ViewModels;

/// <summary>Şablon seçici listesindeki öğe (ad değişince listede güncellenir).</summary>
public sealed class TemplateEntry(DeviceTemplate template) : ObservableObject
{
    public DeviceTemplate Template { get; } = template;
    public string Name => Template.Name;
    public void Refresh() => OnPropertyChanged(nameof(Name));
    public override string ToString() => Name;
}

/// <summary>Trend panelindeki seri satırı: renk, ad, son değer ve CSV'ye dahil işareti.</summary>
public sealed partial class TrendLegendItem(TemplateRowVm row) : ObservableObject
{
    public TemplateRowVm Row { get; } = row;
    public TrendSeries Series { get; } = row.Series!;
    public System.Windows.Media.Brush Brush { get; } = MyG.ComManager.Controls.TrendPalette.BrushFor(row.Series!.Slot);
    [ObservableProperty] public partial bool InCsv { get; set; } = true;
}

/// <summary>Şablon tablosunda bir satır: düzenlenebilir tanım + son okuma sonucu.</summary>
public sealed partial class TemplateRowVm : ObservableObject
{
    private readonly Action _changed;
    private readonly ModbusViewModel _owner;
    private string _multiplierText;

    public TemplateRowVm(TemplateRow model, Action changed, ModbusViewModel owner)
    {
        Model = model;
        _changed = changed;
        _owner = owner;
        _multiplierText = model.Multiplier.ToString("G", CultureInfo.InvariantCulture);
        AddressError = DeviceTemplateLogic.Validate(model);
    }

    public TemplateRow Model { get; }

    public string Name
    {
        get => Model.Name;
        set
        {
            if (Model.Name == value) return;
            Model.Name = value ?? "";
            if (Series is { } s) s.Name = Model.Name;
            OnPropertyChanged();
            _changed();
        }
    }

    /// <summary>Trend serisi; yalnız grafikte izlenen satırda dolu.</summary>
    public TrendSeries? Series { get; set; }

    /// <summary>"Grafik" kutusu. 6 seri doluysa istek reddedilir ve kutu geri döner.</summary>
    public bool Chart
    {
        get => Series is not null;
        set
        {
            if (value != Chart) _owner.SetRowChart(this, value);
            OnPropertyChanged();
        }
    }

    public void RaiseChartChanged() => OnPropertyChanged(nameof(Chart));

    public TemplateKind Kind
    {
        get => Model.Kind;
        set
        {
            if (Model.Kind == value) return;
            Model.Kind = value;
            OnPropertyChanged();
            Edited();
        }
    }

    public string Address
    {
        get => Model.Address;
        set
        {
            value = (value ?? "").Trim();
            if (Model.Address == value) return;
            Model.Address = value;
            OnPropertyChanged();
            Edited();
        }
    }

    public ValueFormat Format
    {
        get => Model.Format;
        set
        {
            if (Model.Format == value) return;
            Model.Format = value;
            OnPropertyChanged();
            Edited();
        }
    }

    public string MultiplierText
    {
        get => _multiplierText;
        set
        {
            if (_multiplierText == value) return;
            _multiplierText = value ?? "";
            OnPropertyChanged();
            if (DeviceTemplateLogic.TryParseMultiplier(_multiplierText, out var m))
            {
                Model.Multiplier = m;
                MultiplierInvalid = false;
                Edited();
            }
            else
            {
                MultiplierInvalid = true;
            }
        }
    }

    public string Unit
    {
        get => Model.Unit;
        set
        {
            value = (value ?? "").Trim();
            if (Model.Unit == value) return;
            Model.Unit = value;
            if (Series is { } s) s.Unit = value;
            OnPropertyChanged();
            _changed();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAddressError))]
    public partial string? AddressError { get; set; }

    public bool HasAddressError => AddressError is not null;
    [ObservableProperty] public partial bool MultiplierInvalid { get; set; }

    [ObservableProperty] public partial string Value { get; set; } = "";
    [ObservableProperty] public partial string Raw { get; set; } = "";
    [ObservableProperty] public partial string TimeText { get; set; } = "";
    [ObservableProperty] public partial bool Failed { get; set; }
    [ObservableProperty] public partial string Detail { get; set; } = "";

    private void Edited()
    {
        AddressError = DeviceTemplateLogic.Validate(Model);
        ClearResult();
        Series?.Clear(); // adres/tür/biçim/çarpan değişti: eski örnekler artık aynı değer değil
        _changed();
    }

    public void ClearResult()
    {
        Value = "";
        Raw = "";
        Failed = false;
        Detail = "";
    }

    public void SetValue(TemplateValue v, DateTime time)
    {
        Value = v.Display;
        Raw = v.Raw;
        TimeText = time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        Failed = false;
        Detail = "";
    }

    public void SetFailed(string reason)
    {
        Value = "okunamadı";
        Raw = "";
        Failed = true;
        Detail = reason;
    }
}

/// <summary>Cihaz şablonu sekmesi: şablon seç, oku / sürekli oku, satırları düzenle, dışa/içe aktar.</summary>
public sealed partial class ModbusViewModel
{
    private readonly DeviceTemplateStore _templateStore = new(Path.Combine(AppPaths.DataFolder, "sablonlar"));
    private CancellationTokenSource? _templatePollCts;
    private bool _loadingTemplate;

    public ObservableCollection<TemplateEntry> Templates { get; } = [];
    public ObservableCollection<TemplateRowVm> TemplateRows { get; } = [];

    public IReadOnlyList<Option<TemplateKind>> TemplateKinds { get; } =
        Enum.GetValues<TemplateKind>().Select(k => new Option<TemplateKind>(k, DeviceTemplateLogic.Label(k))).ToList();

    public IReadOnlyList<Option<ValueFormat>> TemplateFormats { get; } =
        Enum.GetValues<ValueFormat>().Select(f => new Option<ValueFormat>(f, f.ToString())).ToList();

    public string TemplateFolder => _templateStore.Folder;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReadTemplateCommand), nameof(DuplicateTemplateCommand), nameof(DeleteTemplateCommand), nameof(AddTemplateRowCommand))]
    [NotifyPropertyChangedFor(nameof(HasTemplate))]
    public partial TemplateEntry? SelectedTemplate { get; set; }

    public bool HasTemplate => SelectedTemplate is not null;
    public bool NoTemplates => Templates.Count == 0;

    [ObservableProperty] public partial string TemplateName { get; set; } = "";
    [ObservableProperty] public partial string TemplateNote { get; set; } = "";
    [ObservableProperty] public partial bool IsTemplatePolling { get; set; }

    private bool CanReadTemplate() => IsConnected && SelectedTemplate is not null && TemplateRows.Count > 0;
    private bool HasSelectedTemplate() => SelectedTemplate is not null;

    private void UpdateTemplateCommands() => ReadTemplateCommand.NotifyCanExecuteChanged();

    private void LoadTemplates()
    {
        TemplateRows.CollectionChanged += (_, _) => UpdateTemplateCommands();
        Templates.CollectionChanged += (_, _) => OnPropertyChanged(nameof(NoTemplates));
        try
        {
            var loaded = _templateStore.LoadAll(out var errors);
            foreach (var t in loaded) Templates.Add(new TemplateEntry(t));
            if (errors.Count > 0) Fail("Okunamayan şablon dosyası: " + string.Join("; ", errors));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail($"Şablonlar okunamadı: {ex.Message}");
        }
        SelectedTemplate = Templates.FirstOrDefault(e => e.Name == _s.TemplateName) ?? Templates.FirstOrDefault();
    }

    partial void OnSelectedTemplateChanged(TemplateEntry? value)
    {
        IsTemplatePolling = false;
        _loadingTemplate = true;
        try
        {
            TemplateRows.Clear();
            ResetTrend();
            TemplateName = value?.Name ?? "";
            TemplateNote = value?.Template.Note ?? "";
            if (value is not null)
            {
                foreach (var r in value.Template.Rows)
                {
                    var vm = new TemplateRowVm(r, SaveTemplate, this);
                    TemplateRows.Add(vm);
                    if (r.Chart) AttachTrend(vm);
                }
                _s.TemplateName = value.Name;
            }
        }
        finally
        {
            _loadingTemplate = false;
        }
        UpdateTemplateCommands();
    }

    partial void OnTemplateNameChanged(string value)
    {
        if (_loadingTemplate || SelectedTemplate is not { } sel) return;
        var name = value.Trim();
        if (name.Length == 0) return; // boşa çevrilirse eski ad korunur
        sel.Template.Name = name;
        sel.Refresh();
        _s.TemplateName = name;
        SaveTemplate();
    }

    partial void OnTemplateNoteChanged(string value)
    {
        if (_loadingTemplate || SelectedTemplate is not { } sel) return;
        sel.Template.Note = value ?? "";
        SaveTemplate();
    }

    private void SaveTemplate()
    {
        if (SelectedTemplate is not { } sel) return;
        try
        {
            _templateStore.Save(sel.Template);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail($"Şablon kaydedilemedi: {ex.Message}");
        }
    }

    private IEnumerable<string> TemplateNames() => Templates.Select(e => e.Name);

    private void AddAndSelect(DeviceTemplate t)
    {
        var entry = new TemplateEntry(t);
        Templates.Add(entry);
        SelectedTemplate = entry;
    }

    // ================= Şablon işlemleri =================

    [RelayCommand]
    private void NewTemplate()
    {
        try
        {
            AddAndSelect(_templateStore.CreateEmpty(TemplateNames()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail($"Şablon oluşturulamadı: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedTemplate))]
    private void DuplicateTemplate()
    {
        if (SelectedTemplate is not { } sel) return;
        try
        {
            AddAndSelect(_templateStore.Duplicate(sel.Template, TemplateNames()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail($"Şablon kopyalanamadı: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedTemplate))]
    private void DeleteTemplate()
    {
        if (SelectedTemplate is not { } sel) return;
        if (Confirm is not null && !Confirm($"'{sel.Name}' şablonu ve dosyası silinecek. Devam edilsin mi?")) return;
        try
        {
            _templateStore.Delete(sel.Template);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail($"Şablon silinemedi: {ex.Message}");
            return;
        }
        var index = Templates.IndexOf(sel);
        Templates.Remove(sel);
        SelectedTemplate = Templates.Count == 0 ? null : Templates[Math.Min(index, Templates.Count - 1)];
    }

    [RelayCommand(CanExecute = nameof(HasSelectedTemplate))]
    private void AddTemplateRow()
    {
        if (SelectedTemplate is not { } sel) return;
        var row = new TemplateRow();
        sel.Template.Rows.Add(row);
        TemplateRows.Add(new TemplateRowVm(row, SaveTemplate, this));
        SaveTemplate();
    }

    [RelayCommand]
    private void DeleteTemplateRow(TemplateRowVm? row)
    {
        if (row is null || SelectedTemplate is not { } sel) return;
        DetachTrend(row);
        sel.Template.Rows.Remove(row.Model);
        TemplateRows.Remove(row);
        SaveTemplate();
    }

    public string SuggestedTemplateFileName() => DeviceTemplateStore.SafeFileName(SelectedTemplate?.Name ?? "sablon") + ".json";

    public void ExportTemplate(string path)
    {
        if (SelectedTemplate is not { } sel) return;
        try
        {
            _templateStore.Export(sel.Template, path);
            LastOk = true;
            LastResult = $"Şablon dışa aktarıldı: {Path.GetFileName(path)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail($"Dışa aktarılamadı: {ex.Message}");
        }
    }

    public void ImportTemplate(string path)
    {
        try
        {
            var t = _templateStore.Import(path, TemplateNames());
            AddAndSelect(t);
            LastOk = true;
            LastResult = $"Şablon içe aktarıldı: {t.Name} ({t.Rows.Count} satır)";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            Fail($"Şablon içe aktarılamadı: {ex.Message}");
        }
    }

    // ================= Okuma =================

    [RelayCommand(CanExecute = nameof(CanReadTemplate))]
    private Task ReadTemplateAsync() => ReadTemplateCoreAsync(CancellationToken.None);

    partial void OnIsTemplatePollingChanged(bool value)
    {
        _templatePollCts?.Cancel();
        _templatePollCts?.Dispose();
        _templatePollCts = null;
        if (!value) return;
        if (!CanReadTemplate())
        {
            IsTemplatePolling = false;
            return;
        }
        _templatePollCts = new CancellationTokenSource();
        _ = TemplatePollLoopAsync(_templatePollCts.Token);
    }

    private async Task TemplatePollLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var started = DateTime.UtcNow;
                if (!await ReadTemplateCoreAsync(ct))
                {
                    IsTemplatePolling = false; // geçersiz slave vb.: sorguyu durdur (hat hatalarında devam eder)
                    return;
                }
                var interval = TimeSpan.FromMilliseconds(_s.PollMs) - (DateTime.UtcNow - started);
                if (interval > TimeSpan.Zero) await Task.Delay(interval, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Şablonu bir kez okur: bitişik adresler tek istekte; bir blok okunamazsa yalnız o blokun satırları kırmızı olur, diğerleri sürer.
    /// false: giriş hatası (slave geçersiz) — sürekli okuma durmalı.
    /// </summary>
    private async Task<bool> ReadTemplateCoreAsync(CancellationToken ct)
    {
        if (!byte.TryParse(SlaveText, NumberStyles.None, CultureInfo.InvariantCulture, out var slave) || slave is < 1 or > 247)
        {
            Fail($"Geçersiz slave adresi: '{SlaveText}' (okuma için 1–247)");
            return false;
        }
        var rows = TemplateRows.ToArray();
        if (rows.Length == 0) return true;

        var plan = DeviceTemplateLogic.Plan(rows.Select(r => r.Model).ToList());
        var failed = 0;
        var succeeded = 0;
        var stamp = DateTime.Now; // bir turdaki tüm trend örnekleri aynı zaman damgasını alır
        foreach (var (index, error) in plan.Errors)
        {
            rows[index].SetFailed(error);
            rows[index].Series?.AddGap(stamp);
            failed++;
        }

        var swap = WordSwap;
        foreach (var block in plan.Blocks)
        {
            if (ct.IsCancellationRequested) return true;
            var bit = DeviceTemplateLogic.IsBit(block.Kind);
            var t = await TransactAsync(ModbusRtu.ReadRequest(slave, DeviceTemplateLogic.ReadFunction(block.Kind), block.Address, block.Count), ct);
            if (ct.IsCancellationRequested) return true;

            if (t is { Outcome: ModbusOutcome.Ok, Response: { } resp })
            {
                ushort[] words = bit
                    ? ModbusRtu.Bits(resp.Data, block.Count).Select(b => b ? (ushort)1 : (ushort)0).ToArray()
                    : ModbusRtu.Registers(resp.Data);
                var now = DateTime.Now;
                foreach (var item in block.Items)
                {
                    var slice = words.Skip(item.Offset).Take(item.Words).ToArray();
                    var rowVm = rows[item.RowIndex];
                    rowVm.SetValue(DeviceTemplateLogic.Evaluate(rowVm.Model, slice, swap), now);
                    if (rowVm.Series is { } series)
                    {
                        if (DeviceTemplateLogic.TryGetNumber(rowVm.Model, slice, swap, out var number)) series.Add(stamp, number);
                        else series.AddGap(stamp);
                    }
                    succeeded++;
                }
            }
            else
            {
                var reason = $"{DeviceTemplateLogic.Label(block.Kind)} {block.Address}–{block.Address + block.Count - 1}: {LastResult}";
                foreach (var item in block.Items)
                {
                    rows[item.RowIndex].SetFailed(reason);
                    rows[item.RowIndex].Series?.AddGap(stamp);
                }
                failed += block.Items.Count;
            }
        }

        LastOk = failed == 0;
        LastResult = failed == 0
            ? $"Şablon okundu: {succeeded} değer ({plan.Blocks.Count} istek)"
            : $"Şablon okundu: {succeeded} değer tamam, {failed} satır okunamadı (kırmızı satırların üstüne gel)";
        return true;
    }
}
