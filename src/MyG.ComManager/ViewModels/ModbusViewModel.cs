using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyG.ComManager.Core;
using MyG.ComManager.Core.Modbus;
using MyG.ComManager.Services;

namespace MyG.ComManager.ViewModels;

/// <summary>Modbus tablosunda bir adres (register ya da bit).</summary>
public sealed partial class ModbusRow : ObservableObject
{
    public ModbusRow(ushort address, string reference, string? deltaName, bool isBit)
    {
        Address = address;
        Reference = reference;
        DeltaName = deltaName ?? "";
        IsBit = isBit;
    }

    public ushort Address { get; }
    public string AddressText => Address.ToString(CultureInfo.InvariantCulture);
    public string HexAddress => "0x" + Address.ToString("X4", CultureInfo.InvariantCulture);
    public string Reference { get; }
    public string DeltaName { get; }
    public bool IsBit { get; }

    /// <summary>Ham register değeri (bitlerde 0/1).</summary>
    public ushort Raw { get; private set; }

    [ObservableProperty] public partial string RawHex { get; set; } = "";
    [ObservableProperty] public partial string Value { get; set; } = "";
    [ObservableProperty] public partial bool BitOn { get; set; }

    /// <summary>Son okumada değer değiştiyse true (satır kısa süre vurgulanır).</summary>
    [ObservableProperty] public partial bool Changed { get; set; }

    public void SetRaw(ushort raw, string value, bool first)
    {
        Changed = !first && raw != Raw;
        Raw = raw;
        RawHex = IsBit ? (raw != 0 ? "1" : "0") : raw.ToString("X4", CultureInfo.InvariantCulture);
        BitOn = raw != 0;
        Value = value;
    }
}

/// <summary>Modbus RTU master sayfası. Ana penceredeki seri port bağlantısını kullanır.</summary>
public sealed partial class ModbusViewModel : ObservableObject
{
    private const int MaxTraffic = 300;

    private readonly Func<SerialSession?> _session;
    private readonly ModbusSettings _s;
    private readonly Action _save;
    private readonly SemaphoreSlim _bus = new(1, 1);
    private readonly TerminalFormat _hex = new() { ShowHex = true };
    private readonly TerminalFormat _text = new() { Encoding = System.Text.Encoding.ASCII, ShowControl = false };
    private CancellationTokenSource? _pollCts;

    // Tablodaki son okuma (format değişince yeniden okumadan yeniden yazmak için)
    private ModbusFunction _lastFc;
    private ushort _lastAddress;
    private ushort[] _lastValues = [];

    public event Action? TrafficAdded;

    public ModbusMaster Master { get; } = new();

    /// <summary>Modbus TCP istemcisi (TCP bağlantı kipinde kullanılır).</summary>
    public ModbusTcpClient Tcp { get; } = new();

    private bool _serialConnected;

    /// <summary>Otomatik algılama (ana görünüm modeli oluşturur; portu o yönetir).</summary>
    public ScanViewModel? Scan { get; set; }

    public ModbusViewModel(Func<SerialSession?> session, ModbusSettings settings, Action save)
    {
        _session = session;
        _s = settings;
        _save = save;
        SlaveText = settings.Slave.ToString(CultureInfo.InvariantCulture);
        Function = ReadFunctions.Any(o => o.Value == settings.Function) ? settings.Function : ModbusFunction.ReadHoldingRegisters;
        AddressText = settings.Address;
        QuantityText = settings.Quantity.ToString(CultureInfo.InvariantCulture);
        Format = settings.Format;
        WordSwap = settings.WordSwap;
        ShowDelta = settings.ShowDelta;
        PollText = settings.PollMs.ToString(CultureInfo.InvariantCulture);
        TimeoutText = settings.TimeoutMs.ToString(CultureInfo.InvariantCulture);
        SkipEcho = settings.SkipEcho;
        Ascii = settings.Ascii;
        ShowTraffic = settings.ShowTraffic;
        TcpHostText = settings.TcpHost;
        TcpPortText = settings.TcpPort.ToString(CultureInfo.InvariantCulture);
        UseTcp = settings.Connection == "Tcp";
        WriteFunction = WriteFunctions.Any(o => o.Value == settings.WriteFunction) ? settings.WriteFunction : ModbusFunction.WriteSingleRegister;
        WriteAddressText = settings.WriteAddress;
        WriteValuesText = settings.WriteValues;
        LoadBulkSettings();
        LoadTemplates();
        if (UseTcp && View == ModbusView.Scan) View = ModbusView.Live; // algılama yalnız seri portta
    }

    // ================= Seçenekler =================

    public IReadOnlyList<Option<ModbusFunction>> ReadFunctions { get; } =
    [
        new(ModbusFunction.ReadHoldingRegisters, ModbusRtu.FunctionLabel(ModbusFunction.ReadHoldingRegisters)),
        new(ModbusFunction.ReadInputRegisters, ModbusRtu.FunctionLabel(ModbusFunction.ReadInputRegisters)),
        new(ModbusFunction.ReadCoils, ModbusRtu.FunctionLabel(ModbusFunction.ReadCoils)),
        new(ModbusFunction.ReadDiscreteInputs, ModbusRtu.FunctionLabel(ModbusFunction.ReadDiscreteInputs)),
    ];

    public IReadOnlyList<Option<ModbusFunction>> WriteFunctions { get; } =
    [
        new(ModbusFunction.WriteSingleRegister, ModbusRtu.FunctionLabel(ModbusFunction.WriteSingleRegister)),
        new(ModbusFunction.WriteMultipleRegisters, ModbusRtu.FunctionLabel(ModbusFunction.WriteMultipleRegisters)),
        new(ModbusFunction.WriteSingleCoil, ModbusRtu.FunctionLabel(ModbusFunction.WriteSingleCoil)),
        new(ModbusFunction.WriteMultipleCoils, ModbusRtu.FunctionLabel(ModbusFunction.WriteMultipleCoils)),
    ];

    public IReadOnlyList<Option<ValueFormat>> Formats { get; } =
        Enum.GetValues<ValueFormat>().Select(f => new Option<ValueFormat>(f, RegisterFormat.Label(f))).ToList();

    // ================= Durum =================

    public ObservableCollection<ModbusRow> Rows { get; } = [];
    public ObservableCollection<TerminalLine> Traffic { get; } = [];

    public IReadOnlyList<Option<bool>> ConnectionKinds { get; } = [new(false, "Seri port"), new(true, "TCP")];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReadOnceCommand), nameof(WriteCommand), nameof(BulkReadCommand), nameof(BulkWriteCommand))]
    [NotifyPropertyChangedFor(nameof(ConnectionHint))]
    public partial bool IsConnected { get; set; }

    /// <summary>true: Modbus TCP, false: ana penceredeki seri port.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSerialMode), nameof(ConnectionHint), nameof(AsciiToolTip), nameof(ScanTabToolTip), nameof(CanOpenScan))]
    public partial bool UseTcp { get; set; }

    public bool IsSerialMode => !UseTcp;
    public bool CanOpenScan => !UseTcp && IsBulkIdle;

    public string AsciiToolTip => UseTcp
        ? "Modbus TCP'de ASCII kipi yok (çerçeveleme MBAP ile yapılır); yalnız Seri port kipinde kullanılır."
        : "Modbus ASCII (':' + HEX + LRC + CR LF). Kapalıyken RTU. Delta DVP fabrika ayarı ASCII 9600 7E1.";

    public string ScanTabToolTip => UseTcp
        ? "Otomatik algılama (RTU/ASCII/MKS baud ve parite taraması) yalnız Seri port kipinde çalışır; MKS protokolü TCP'de yoktur."
        : "Seri port için baud / format / slave taraması";

    [ObservableProperty] public partial string TcpHostText { get; set; } = "";
    [ObservableProperty] public partial string TcpPortText { get; set; } = "502";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TcpButtonText), nameof(CanEditTcp))]
    public partial bool IsTcpConnected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditTcp))]
    public partial bool IsTcpConnecting { get; set; }

    public string TcpButtonText => IsTcpConnected ? "Kes" : "Bağlan";
    public bool CanEditTcp => !IsTcpConnected && !IsTcpConnecting;

    [ObservableProperty] public partial bool IsBusy { get; set; }

    public string ConnectionHint => IsConnected ? ""
        : UseTcp ? "Modbus TCP için cihazın IP adresini ve portunu (genelde 502) yazıp Bağlan'a bas. Birim no olarak Slave kutusu kullanılır."
        : "Modbus için sol taraftan RS485 dönüştürücünün COM portuna bağlan (Seri port kipi).";

    [ObservableProperty] public partial string SlaveText { get; set; } = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBitRead), nameof(QuantityHint))]
    public partial ModbusFunction Function { get; set; }

    public bool IsBitRead => ModbusRtu.IsBitFunction(Function);
    public string QuantityHint => IsBitRead ? $"1–{ModbusRtu.MaxReadBits}" : $"1–{ModbusRtu.MaxReadRegisters}";

    [ObservableProperty] public partial string AddressText { get; set; } = "0";
    [ObservableProperty] public partial string AddressNote { get; set; } = "";
    [ObservableProperty] public partial string QuantityText { get; set; } = "10";
    [ObservableProperty] public partial ValueFormat Format { get; set; }
    [ObservableProperty] public partial bool WordSwap { get; set; }
    [ObservableProperty] public partial bool ShowDelta { get; set; }
    [ObservableProperty] public partial bool IsPolling { get; set; }
    [ObservableProperty] public partial string PollText { get; set; } = "500";
    [ObservableProperty] public partial string TimeoutText { get; set; } = "500";
    [ObservableProperty] public partial bool SkipEcho { get; set; }

    /// <summary>Modbus ASCII kipi (Delta DVP fabrika ayarı gibi cihazlar için).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeLabel))]
    public partial bool Ascii { get; set; }

    public string ModeLabel => Ascii ? "ASCII" : "RTU";
    [ObservableProperty] public partial bool ShowTraffic { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WriteHint))]
    public partial ModbusFunction WriteFunction { get; set; }

    [ObservableProperty] public partial string WriteAddressText { get; set; } = "0";
    [ObservableProperty] public partial string WriteValuesText { get; set; } = "";

    public string WriteHint => WriteFunction switch
    {
        ModbusFunction.WriteSingleCoil => "Değer: 1 / 0 (on / off)",
        ModbusFunction.WriteMultipleCoils => "Değerler: 1 0 1 1  ya da  1011",
        ModbusFunction.WriteSingleRegister => "Değer seçili formatta (16 bit): 1234, -5, 0x1F",
        _ => "Değerler seçili formatta, virgül/boşlukla: 10, 20, 0xFF  (32 bit formatta her değer 2 register)",
    };

    [ObservableProperty] public partial long OkCount { get; set; }
    [ObservableProperty] public partial long TimeoutCount { get; set; }
    [ObservableProperty] public partial long ErrorCount { get; set; }
    [ObservableProperty] public partial string LastResult { get; set; } = "Henüz istek gönderilmedi";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLastError))]
    public partial bool LastOk { get; set; } = true;

    public bool IsLastError => !LastOk;

    // ================= Ayar değişiklikleri =================

    partial void OnSlaveTextChanged(string value)
    {
        if (byte.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var b) && b <= 247) _s.Slave = b;
    }

    partial void OnFunctionChanged(ModbusFunction value) => _s.Function = value;

    partial void OnAddressTextChanged(string value)
    {
        _s.Address = value;
        AddressNote = ModbusAddress.TryParse(value, out var a, out var note)
            ? note ?? $"0x{a:X4}  ·  ref {ModbusRtu.Reference(Function, a)}"
            : string.IsNullOrWhiteSpace(value) ? "" : "Geçersiz adres";
    }

    partial void OnQuantityTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var q) && q > 0) _s.Quantity = q;
    }

    partial void OnFormatChanged(ValueFormat value)
    {
        _s.Format = value;
        RefreshRows();
        ReformatBulkRows();
    }

    partial void OnWordSwapChanged(bool value)
    {
        _s.WordSwap = value;
        RefreshRows();
    }

    partial void OnShowDeltaChanged(bool value) => _s.ShowDelta = value;

    partial void OnPollTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms >= 20) _s.PollMs = ms;
    }

    partial void OnTimeoutTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms >= 20) _s.TimeoutMs = ms;
    }

    partial void OnAsciiChanged(bool value)
    {
        _s.Ascii = value;
        Master.Ascii = value;
    }

    partial void OnSkipEchoChanged(bool value)
    {
        _s.SkipEcho = value;
        Master.SkipEcho = value;
    }

    partial void OnShowTrafficChanged(bool value) => _s.ShowTraffic = value;
    partial void OnWriteFunctionChanged(ModbusFunction value) => _s.WriteFunction = value;
    partial void OnWriteAddressTextChanged(string value) => _s.WriteAddress = value;
    partial void OnWriteValuesTextChanged(string value) => _s.WriteValues = value;

    partial void OnUseTcpChanged(bool value)
    {
        _s.Connection = value ? "Tcp" : "Serial";
        if (value)
        {
            if (View == ModbusView.Scan) View = ModbusView.Live;
        }
        else
        {
            DisconnectTcp();
        }
        ToggleTcpCommand.NotifyCanExecuteChanged();
        UpdateConnected();
    }

    partial void OnTcpHostTextChanged(string value) => _s.TcpHost = value.Trim();

    partial void OnTcpPortTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is >= 1 and <= 65535) _s.TcpPort = p;
    }

    partial void OnIsTcpConnectedChanged(bool value) => UpdateConnected();

    /// <summary>Ana pencere seri port durumunu bildirir.</summary>
    public void SetSerialConnected(bool connected)
    {
        _serialConnected = connected;
        UpdateConnected();
    }

    private void UpdateConnected() => IsConnected = UseTcp ? IsTcpConnected : _serialConnected;

    [RelayCommand(CanExecute = nameof(CanToggleTcp))]
    private async Task ToggleTcpAsync()
    {
        if (IsTcpConnected)
        {
            DisconnectTcp();
            LastOk = true;
            LastResult = "TCP bağlantısı kesildi";
            return;
        }
        var host = TcpHostText.Trim();
        if (host.Length == 0)
        {
            Fail("IP adresi ya da ana bilgisayar adı gir.");
            return;
        }
        if (!int.TryParse(TcpPortText, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            Fail($"Geçersiz port: '{TcpPortText}' (1–65535, Modbus TCP için genelde 502)");
            return;
        }
        IsTcpConnecting = true;
        try
        {
            await Tcp.ConnectAsync(host, port);
            IsTcpConnected = true;
            LastOk = true;
            LastResult = $"TCP bağlandı: {host}:{port}";
            AddTrafficMessage(LineKind.Success, LastResult);
            _save();
        }
        catch (IOException ex)
        {
            Fail(ex.Message);
        }
        finally
        {
            IsTcpConnecting = false;
        }
    }

    private bool CanToggleTcp() => UseTcp && !IsTcpConnecting;

    private void DisconnectTcp()
    {
        Tcp.Disconnect();
        IsTcpConnected = false;
    }

    partial void OnIsTcpConnectingChanged(bool value) => ToggleTcpCommand.NotifyCanExecuteChanged();

    partial void OnIsConnectedChanged(bool value)
    {
        UpdateTemplateCommands();
        if (!value)
        {
            IsPolling = false;
            IsTemplatePolling = false;
            _bulkCts?.Cancel();
        }
    }

    partial void OnIsPollingChanged(bool value)
    {
        _pollCts?.Cancel();
        _pollCts?.Dispose();
        _pollCts = null;
        if (!value) return;
        if (!IsConnected)
        {
            IsPolling = false;
            return;
        }
        _pollCts = new CancellationTokenSource();
        _ = PollLoopAsync(_pollCts.Token);
    }

    // ================= Okuma =================

    private bool CanTransact() => IsConnected; // istekler _bus ile sıraya girer

    [RelayCommand(CanExecute = nameof(CanTransact))]
    private Task ReadOnceAsync() => ReadCoreAsync(CancellationToken.None);

    private async Task PollLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var started = DateTime.UtcNow;
                if (!await ReadCoreAsync(ct))
                {
                    // Geçersiz giriş: sorguyu durdur (zaman aşımı / CRC gibi hat hatalarında devam eder)
                    if (_inputError)
                    {
                        IsPolling = false;
                        return;
                    }
                }
                var interval = TimeSpan.FromMilliseconds(_s.PollMs) - (DateTime.UtcNow - started);
                if (interval > TimeSpan.Zero) await Task.Delay(interval, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private bool _inputError;

    private async Task<bool> ReadCoreAsync(CancellationToken ct)
    {
        _inputError = false;
        if (!TryReadInputs(out var slave, out var address, out var qty))
        {
            _inputError = true;
            return false;
        }
        byte[] request;
        try
        {
            request = ModbusRtu.ReadRequest(slave, Function, address, qty);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            Fail(ex.Message.Split(" (Parameter")[0]);
            _inputError = true;
            return false;
        }

        var fc = Function;
        var t = await TransactAsync(request, ct);
        if (t is null) return false;
        if (t.Outcome != ModbusOutcome.Ok || t.Response is null) return false;

        ushort[] values = ModbusRtu.IsBitFunction(fc)
            ? ModbusRtu.Bits(t.Response.Data, qty).Select(b => b ? (ushort)1 : (ushort)0).ToArray()
            : ModbusRtu.Registers(t.Response.Data);
        ApplyRows(fc, address, values);
        return true;
    }

    private bool TryReadInputs(out byte slave, out ushort address, out ushort qty)
    {
        slave = 0;
        address = 0;
        qty = 0;
        if (!byte.TryParse(SlaveText, NumberStyles.None, CultureInfo.InvariantCulture, out slave) || slave > 247)
        {
            Fail($"Geçersiz slave adresi: '{SlaveText}' (0–247, 0 = yayın)");
            return false;
        }
        if (!ModbusAddress.TryParse(AddressText, out address, out _))
        {
            Fail($"Geçersiz başlangıç adresi: '{AddressText}' (ör. 100, 0x1064, D100, M0, X7)");
            return false;
        }
        if (!ushort.TryParse(QuantityText, NumberStyles.None, CultureInfo.InvariantCulture, out qty) || qty == 0)
        {
            Fail($"Geçersiz adet: '{QuantityText}' ({QuantityHint})");
            return false;
        }
        if (slave == 0)
        {
            Fail("Okuma yayın adresine (0) gönderilemez; slave 1–247 olmalı.");
            return false;
        }
        return true;
    }

    // ================= Yazma =================

    [RelayCommand(CanExecute = nameof(CanTransact))]
    private async Task WriteAsync()
    {
        if (!byte.TryParse(SlaveText, NumberStyles.None, CultureInfo.InvariantCulture, out var slave) || slave > 247)
        {
            Fail($"Geçersiz slave adresi: '{SlaveText}'");
            return;
        }
        if (!ModbusAddress.TryParse(WriteAddressText, out var address, out _))
        {
            Fail($"Geçersiz yazma adresi: '{WriteAddressText}'");
            return;
        }
        byte[] request;
        try
        {
            request = WriteFunction switch
            {
                ModbusFunction.WriteSingleCoil => ModbusRtu.WriteSingleCoil(slave, address, SingleBit()),
                ModbusFunction.WriteMultipleCoils => ModbusRtu.WriteMultipleCoils(slave, address, RegisterFormat.ParseBits(WriteValuesText)),
                ModbusFunction.WriteSingleRegister => ModbusRtu.WriteSingleRegister(slave, address, SingleRegister()),
                _ => ModbusRtu.WriteMultipleRegisters(slave, address, RegisterFormat.ParseValues(WriteValuesText, Format, WordSwap)),
            };
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            Fail(ex.Message.Split(" (Parameter")[0]);
            return;
        }

        var t = await TransactAsync(request, CancellationToken.None);
        // Yazılan aralık tabloda görünüyorsa hemen tazele (sorgu açık değilse)
        if (t?.Outcome is ModbusOutcome.Ok or ModbusOutcome.Broadcast && !IsPolling && _lastValues.Length > 0) await ReadCoreAsync(CancellationToken.None);
    }

    private bool SingleBit()
    {
        var bits = RegisterFormat.ParseBits(WriteValuesText);
        return bits.Length == 1 ? bits[0] : throw new FormatException("Tek coil yazmada tek değer girilmeli (1 / 0).");
    }

    private ushort SingleRegister()
    {
        if (RegisterFormat.Is32Bit(Format)) throw new FormatException("06 tek register yazar; 32 bit değer için 16 Çoklu register yaz'ı seç.");
        var v = RegisterFormat.ParseValues(WriteValuesText, Format, WordSwap);
        return v.Length == 1 ? v[0] : throw new FormatException("Tek register yazmada tek değer girilmeli; birden çok değer için 16 Çoklu register yaz'ı seç.");
    }

    /// <summary>Tabloda çift tıklanan satırı yazma alanına taşır.</summary>
    public void PrepareWrite(ModbusRow row)
    {
        WriteAddressText = row.AddressText;
        if (row.IsBit)
        {
            WriteFunction = ModbusFunction.WriteSingleCoil;
            WriteValuesText = row.BitOn ? "0" : "1"; // tersini öner
        }
        else
        {
            WriteFunction = RegisterFormat.Is32Bit(Format) ? ModbusFunction.WriteMultipleRegisters : ModbusFunction.WriteSingleRegister;
            WriteValuesText = row.Value == "″" ? "" : row.Value.Replace(" ", "", StringComparison.Ordinal);
            if (Format == ValueFormat.Binary) WriteValuesText = "0b" + WriteValuesText;
        }
    }

    // ================= Ortak işlem =================

    private async Task<ModbusTransaction?> TransactAsync(byte[] request, CancellationToken ct)
    {
        var tcp = UseTcp;
        var session = tcp ? null : _session();
        if (!tcp && session is null)
        {
            Fail("Bağlı değil.");
            return null;
        }
        var timeout = TimeSpan.FromMilliseconds(_s.TimeoutMs);
        await _bus.WaitAsync(ct);
        IsBusy = true;
        try
        {
            ModbusTransaction t;
            if (tcp)
            {
                t = await Tcp.TransactAsync(request, timeout, ct);
                AddTraffic(LineKind.Tx, t.Request);
            }
            else
            {
                AddTraffic(LineKind.Tx, request);
                t = await Master.TransactAsync(session!.WriteAsync, session!.Options.BaudRate, request, timeout, ct);
            }
            Report(t);
            return t;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or ObjectDisposedException)
        {
            Fail($"Gönderilemedi: {ex.Message}");
            return null;
        }
        finally
        {
            IsBusy = false;
            _bus.Release();
        }
    }

    private void Report(ModbusTransaction t)
    {
        var ms = $"{t.Elapsed.TotalMilliseconds:0} ms";
        if (t.Received.Length > 0) AddTraffic(LineKind.Rx, t.Received);
        switch (t.Outcome)
        {
            case ModbusOutcome.Ok:
                OkCount++;
                LastOk = true;
                LastResult = $"Tamam · {ms}";
                break;
            case ModbusOutcome.Broadcast:
                OkCount++;
                LastOk = true;
                LastResult = "Yayın gönderildi (slave 0, cevap beklenmez)";
                break;
            case ModbusOutcome.Timeout:
                TimeoutCount++;
                LastOk = false;
                LastResult = UseTcp
                    ? $"Zaman aşımı ({_s.TimeoutMs} ms): " + (t.Received.Length == 0 ? "cevap yok" : $"eksik cevap ({t.Received.Length} bayt)") +
                        " — IP/port, birim no ve cihazda Modbus TCP'nin açık olduğunu kontrol et"
                    : t.Received.Length == 0
                    ? $"Zaman aşımı ({_s.TimeoutMs} ms): cevap yok — slave no, baud/parite, A/B kabloları, sonlandırma direncini kontrol et"
                    : $"Zaman aşımı: eksik cevap ({t.Received.Length} bayt) — parite/stop biti ya da hat gürültüsü";
                AddTrafficMessage(LineKind.Warn, LastResult);
                break;
            case ModbusOutcome.Exception:
                ErrorCount++;
                LastOk = false;
                LastResult = $"İstisna {t.Response!.ExceptionCode:X2}: {ModbusRtu.ExceptionText(t.Response.ExceptionCode)} · {ms}";
                AddTrafficMessage(LineKind.Error, LastResult);
                break;
            case ModbusOutcome.CrcError:
                ErrorCount++;
                LastOk = false;
                LastResult = "CRC hatası — baud/parite uyumsuz ya da hatta gürültü";
                AddTrafficMessage(LineKind.Error, LastResult);
                break;
            default:
                ErrorCount++;
                LastOk = false;
                LastResult = $"Uyumsuz cevap: {t.Response?.Detail ?? "beklenmeyen veri"}" +
                    (SkipEcho || UseTcp ? "" : " — dönüştürücü gönderdiğini geri okuyorsa 'Yankıyı atla'yı aç");
                AddTrafficMessage(LineKind.Error, LastResult);
                break;
        }
    }

    private void Fail(string message)
    {
        LastOk = false;
        LastResult = message;
        AddTrafficMessage(LineKind.Error, message);
    }

    private void AddTraffic(LineKind kind, byte[] data)
    {
        if (!ShowTraffic) return;
        Traffic.Add(TerminalLine.Data(DateTime.Now, kind, Ascii && !UseTcp ? _text : _hex, data));
        TrimTraffic();
    }

    private void AddTrafficMessage(LineKind kind, string message)
    {
        Traffic.Add(TerminalLine.Message(DateTime.Now, kind, _hex, message));
        TrimTraffic();
    }

    private void TrimTraffic()
    {
        while (Traffic.Count > MaxTraffic) Traffic.RemoveAt(0);
        TrafficAdded?.Invoke();
    }

    // ================= Tablo =================

    private void ApplyRows(ModbusFunction fc, ushort address, ushort[] values)
    {
        var same = _lastFc == fc && _lastAddress == address && Rows.Count == values.Length;
        _lastFc = fc;
        _lastAddress = address;
        _lastValues = values;
        var bit = ModbusRtu.IsBitFunction(fc);
        var texts = bit ? values.Select(v => v.ToString(CultureInfo.InvariantCulture)).ToArray() : RegisterFormat.Format(values, Format, WordSwap);
        if (!same)
        {
            Rows.Clear();
            for (var i = 0; i < values.Length; i++)
            {
                var a = (ushort)(address + i);
                var row = new ModbusRow(a, ModbusRtu.Reference(fc, a), ModbusAddress.DeltaName(a, bit), bit);
                row.SetRaw(values[i], texts[i], first: true);
                Rows.Add(row);
            }
            return;
        }
        for (var i = 0; i < values.Length; i++) Rows[i].SetRaw(values[i], texts[i], first: false);
    }

    private void RefreshRows()
    {
        if (_lastValues.Length == 0 || Rows.Count != _lastValues.Length || ModbusRtu.IsBitFunction(_lastFc)) return;
        var texts = RegisterFormat.Format(_lastValues, Format, WordSwap);
        for (var i = 0; i < Rows.Count; i++) Rows[i].SetRaw(_lastValues[i], texts[i], first: true);
    }

    [RelayCommand]
    private void ClearStats()
    {
        OkCount = TimeoutCount = ErrorCount = 0;
        LastOk = true;
        LastResult = "Sayaçlar sıfırlandı";
    }

    [RelayCommand]
    private void ClearTraffic() => Traffic.Clear();

    public string ExportTraffic() => string.Join(Environment.NewLine, Traffic.Select(l => l.ToExport(withTime: true)));

    public void Stop()
    {
        IsPolling = false;
        IsTemplatePolling = false;
        _bulkCts?.Cancel();
        Tcp.Disconnect();
        _save();
    }
}
