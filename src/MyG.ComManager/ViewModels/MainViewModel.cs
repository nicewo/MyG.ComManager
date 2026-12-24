using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Ports;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MyG.ComManager.Core;
using MyG.ComManager.Core.Modbus;
using MyG.ComManager.Services;

namespace MyG.ComManager.ViewModels;

public enum ConnectionMode { Serial, Hid }

public enum LinkState { Disconnected, Connected, Reconnecting }

public sealed partial class MainViewModel : ObservableObject
{
    private const int MaxHistory = 50;

    private readonly Dispatcher _ui = Application.Current.Dispatcher;
    private readonly AppLog _log;
    private readonly SettingsService _settingsService;
    private readonly AppSettings _s;
    private readonly UpdateService _updates;
    private readonly TerminalFormat _format = new();
    private readonly LineAssembler _assembler = new();
    private readonly ConcurrentQueue<(DateTime Time, byte[] Data)> _incoming = new();
    private readonly DispatcherTimer _flushTimer;
    private readonly DispatcherTimer _pinTimer;
    private readonly DispatcherTimer _reconnectTimer;
    private readonly DispatcherTimer _periodicTimer;

    private SerialSession? _serial;
    private HidSession? _hid;
    private TerminalLine? _openRxLine;
    private int _historyIndex = -1;
    private bool _periodicBusy;
    private bool _refreshingPorts;
    private bool _reconnectBusy;
    private bool _portsLoaded;

    /// <summary>Terminal yeni satır aldıktan sonra (görünüm otomatik kaydırma için kullanır).</summary>
    public event Action? LinesFlushed;

    public MainViewModel(AppLog log, SettingsService settings, UpdateService updates)
    {
        _log = log;
        _settingsService = settings;
        _s = settings.Settings;
        _updates = updates;

        _flushTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Background, (_, _) => FlushIncoming(), _ui);
        _pinTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => PollPins(), _ui) { IsEnabled = false };
        _reconnectTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, async (_, _) => await TryReconnectAsync(), _ui) { IsEnabled = false };
        _periodicTimer = new DispatcherTimer(DispatcherPriority.Normal, _ui) { IsEnabled = false };
        _periodicTimer.Tick += async (_, _) => await PeriodicTickAsync();

        // Ayarları yükle (bu atamalar OnChanged kancalarını tetikler; kancalar _s'yi aynı değerle günceller)
        Mode = _s.Mode == "Hid" ? ConnectionMode.Hid : ConnectionMode.Serial;
        BaudText = _s.BaudRate.ToString(CultureInfo.InvariantCulture);
        DataBits = _s.DataBits;
        Parity = Enum.TryParse<Parity>(_s.Parity, out var p) ? p : System.IO.Ports.Parity.None;
        StopBits = Enum.TryParse<StopBits>(_s.StopBits, out var sb) && sb != System.IO.Ports.StopBits.None ? sb : System.IO.Ports.StopBits.One;
        Handshake = Enum.TryParse<Handshake>(_s.Handshake, out var h) ? h : System.IO.Ports.Handshake.None;
        Dtr = _s.Dtr;
        Rts = _s.Rts;
        AutoReconnect = _s.AutoReconnect;
        EncodingName = TextEncodings.Names.Contains(_s.Encoding) ? _s.Encoding : "UTF-8";
        HidReportIdText = _s.HidReportId.ToString("X2", CultureInfo.InvariantCulture);
        ShowTimestamps = _s.ShowTimestamps;
        ShowHex = _s.ShowHex;
        ShowControl = _s.ShowControl;
        ShowTx = _s.ShowTx;
        AutoScroll = _s.AutoScroll;
        SplitOnNewline = _s.SplitOnNewline;
        IdleGapText = _s.IdleGapMs.ToString(CultureInfo.InvariantCulture);
        SendHex = _s.SendHex;
        Escapes = _s.Escapes;
        LineEnding = _s.LineEnding;
        Checksum = _s.Checksum;
        PeriodText = _s.PeriodMs.ToString(CultureInfo.InvariantCulture);
        IsModbusPage = _s.Page == "Modbus";
        Modbus = new ModbusViewModel(() => _serial, _s.Modbus, _settingsService.Save);
        Modbus.Scan = new ScanViewModel(_s.Modbus, () => SelectedPort?.Name, () => Modbus.SlaveText, ReleasePortAsync, ApplyScanHitAsync,
            _settingsService.Save);
        foreach (var q in _s.QuickCommands) QuickCommands.Add(q);
        QuickCommands.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasQuickCommands));

        LoadHistory();
        VersionText = $"v{_updates.CurrentVersion}";
        _log.Written += e => _ui.BeginInvoke(() => AddMessage(e.Level switch
        {
            Services.LogLevel.Success => LineKind.Success,
            Services.LogLevel.Warn => LineKind.Warn,
            Services.LogLevel.Error => LineKind.Error,
            _ => LineKind.Info,
        }, e.Message, e.Time));
    }

    // ================= Seçenek listeleri =================

    public IReadOnlyList<string> BaudRates { get; } = SerialFormat.CommonBaudRates.Select(b => b.ToString(CultureInfo.InvariantCulture)).ToList();
    public IReadOnlyList<int> DataBitsOptions { get; } = [8, 7, 6, 5];

    public IReadOnlyList<Option<Parity>> ParityOptions { get; } =
    [
        new(System.IO.Ports.Parity.None, "Yok (N)"), new(System.IO.Ports.Parity.Even, "Çift (E)"), new(System.IO.Ports.Parity.Odd, "Tek (O)"),
        new(System.IO.Ports.Parity.Mark, "Mark (M)"), new(System.IO.Ports.Parity.Space, "Space (S)"),
    ];

    public IReadOnlyList<Option<StopBits>> StopBitsOptions { get; } =
    [
        new(System.IO.Ports.StopBits.One, "1"), new(System.IO.Ports.StopBits.OnePointFive, "1.5"), new(System.IO.Ports.StopBits.Two, "2"),
    ];

    public IReadOnlyList<Option<Handshake>> HandshakeOptions { get; } =
    [
        new(System.IO.Ports.Handshake.None, "Yok"), new(System.IO.Ports.Handshake.RequestToSend, "Donanım (RTS/CTS)"),
        new(System.IO.Ports.Handshake.XOnXOff, "Yazılım (XON/XOFF)"), new(System.IO.Ports.Handshake.RequestToSendXOnXOff, "RTS/CTS + XON/XOFF"),
    ];

    public IReadOnlyList<string> EncodingOptions { get; } = TextEncodings.Names;

    public IReadOnlyList<Option<LineEnding>> LineEndingOptions { get; } =
    [
        new(Core.LineEnding.None, "Satır sonu yok"), new(Core.LineEnding.Cr, "CR (\\r)"), new(Core.LineEnding.Lf, "LF (\\n)"),
        new(Core.LineEnding.CrLf, "CR+LF (\\r\\n)"),
    ];

    public IReadOnlyList<Option<ChecksumKind>> ChecksumOptions { get; } =
    [
        new(ChecksumKind.None, "Sağlama yok"), new(ChecksumKind.Crc16Modbus, "+ CRC16 Modbus"), new(ChecksumKind.Xor8, "+ XOR (1 bayt)"),
        new(ChecksumKind.Sum8, "+ Toplam (1 bayt)"),
    ];

    // ================= Durum =================

    public ObservableCollection<PortInfo> Ports { get; } = [];
    public ObservableCollection<HidDeviceInfo> HidDevices { get; } = [];
    public ObservableCollection<TerminalLine> Lines { get; } = [];
    public ObservableCollection<QuickCommand> QuickCommands { get; } = [];

    public bool HasQuickCommands => QuickCommands.Count > 0;

    public ModbusViewModel Modbus { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTerminalPage))]
    public partial bool IsModbusPage { get; set; }

    public bool IsTerminalPage => !IsModbusPage;

    partial void OnIsModbusPageChanged(bool value) => _s.Page = value ? "Modbus" : "Terminal";

    partial void OnStateChanged(LinkState value) => Modbus?.SetSerialConnected(value == LinkState.Connected && _serial is not null);

    [ObservableProperty] public partial string VersionText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(IsDisconnected), nameof(CanEditConnection), nameof(ConnectButtonText), nameof(StateText),
        nameof(IsSerialConnected))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(RunQuickCommandCommand))]
    public partial LinkState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSerialMode), nameof(IsHidMode), nameof(IsSerialConnected))]
    public partial ConnectionMode Mode { get; set; }

    public bool IsSerialMode => Mode == ConnectionMode.Serial;
    public bool IsHidMode => Mode == ConnectionMode.Hid;
    public bool IsConnected => State == LinkState.Connected;
    public bool IsDisconnected => State == LinkState.Disconnected;
    public bool IsSerialConnected => IsConnected && IsSerialMode;
    public bool CanEditConnection => State == LinkState.Disconnected;

    public string ConnectButtonText => State switch
    {
        LinkState.Connected => "Bağlantıyı kes",
        LinkState.Reconnecting => "Yeniden bağlanmayı durdur",
        _ => "Bağlan",
    };

    public string StateText => State switch
    {
        LinkState.Connected => "Bağlı",
        LinkState.Reconnecting => "Yeniden bağlanıyor",
        _ => "Bağlı değil",
    };

    [ObservableProperty] public partial string StateDetail { get; set; } = "Port seçip Bağlan'a bas";

    [ObservableProperty] public partial bool IsUpdateReady { get; set; }
    [ObservableProperty] public partial string UpdateText { get; set; } = "";

    // ---- Seri port ayarları ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedPortDetail))]
    public partial PortInfo? SelectedPort { get; set; }

    public string SelectedPortDetail => SelectedPort?.Detail is { Length: > 0 } d ? d : Ports.Count == 0 ? "Hiç COM port bulunamadı" : "";

    [ObservableProperty] public partial string BaudText { get; set; } = "115200";
    [ObservableProperty] public partial int DataBits { get; set; } = 8;
    [ObservableProperty] public partial Parity Parity { get; set; }
    [ObservableProperty] public partial StopBits StopBits { get; set; } = System.IO.Ports.StopBits.One;
    [ObservableProperty] public partial Handshake Handshake { get; set; }
    [ObservableProperty] public partial bool Dtr { get; set; }
    [ObservableProperty] public partial bool Rts { get; set; }
    [ObservableProperty] public partial bool AutoReconnect { get; set; }
    [ObservableProperty] public partial string EncodingName { get; set; } = "UTF-8";

    [ObservableProperty] public partial bool PinCts { get; set; }
    [ObservableProperty] public partial bool PinDsr { get; set; }
    [ObservableProperty] public partial bool PinCd { get; set; }

    // ---- HID ----

    [ObservableProperty] public partial HidDeviceInfo? SelectedHid { get; set; }
    [ObservableProperty] public partial string HidReportIdText { get; set; } = "00";

    // ---- Terminal ----

    [ObservableProperty] public partial bool ShowTimestamps { get; set; }
    [ObservableProperty] public partial bool ShowHex { get; set; }
    [ObservableProperty] public partial bool ShowControl { get; set; }
    [ObservableProperty] public partial bool ShowTx { get; set; }
    [ObservableProperty] public partial bool AutoScroll { get; set; }
    [ObservableProperty] public partial bool SplitOnNewline { get; set; }
    [ObservableProperty] public partial string IdleGapText { get; set; } = "100";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CounterText))]
    public partial long RxBytes { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CounterText))]
    public partial long TxBytes { get; set; }

    public string CounterText => $"RX {FormatBytes(RxBytes)}   TX {FormatBytes(TxBytes)}";

    // ---- Gönderme ----

    [ObservableProperty] public partial string SendText { get; set; } = "";
    [ObservableProperty] public partial bool SendHex { get; set; }
    [ObservableProperty] public partial bool Escapes { get; set; }
    [ObservableProperty] public partial LineEnding LineEnding { get; set; }
    [ObservableProperty] public partial ChecksumKind Checksum { get; set; }
    [ObservableProperty] public partial bool IsPeriodic { get; set; }
    [ObservableProperty] public partial string PeriodText { get; set; } = "1000";

    public string SendHint => Mode == ConnectionMode.Hid
        ? "HEX bayt: 01 02 0A …  (rapor kimliği ayrıca eklenir, rapor sıfırla tamamlanır)"
        : SendHex ? "HEX bayt: 01 03 00 00 00 0A  ·  0x01,0x03  ·  0103000A" : "Metin  ·  kaçış: \\r \\n \\t \\xHH  ·  ↑↓ geçmiş";

    // ================= Ayar değişiklikleri =================

    partial void OnModeChanged(ConnectionMode value)
    {
        _s.Mode = value == ConnectionMode.Hid ? "Hid" : "Serial";
        OnPropertyChanged(nameof(SendHint));
        if (value == ConnectionMode.Hid && HidDevices.Count == 0) RefreshHid();
    }

    partial void OnBaudTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var b) && b > 0) _s.BaudRate = b;
    }

    partial void OnDataBitsChanged(int value) => _s.DataBits = value;
    partial void OnParityChanged(Parity value) => _s.Parity = value.ToString();
    partial void OnStopBitsChanged(StopBits value) => _s.StopBits = value.ToString();
    partial void OnHandshakeChanged(Handshake value) => _s.Handshake = value.ToString();
    partial void OnAutoReconnectChanged(bool value) => _s.AutoReconnect = value;

    partial void OnDtrChanged(bool value)
    {
        _s.Dtr = value;
        ApplyLine(s => s.Dtr = value, "DTR");
    }

    partial void OnRtsChanged(bool value)
    {
        _s.Rts = value;
        ApplyLine(s => s.Rts = value, "RTS");
    }

    private void ApplyLine(Action<SerialSession> set, string name)
    {
        if (_serial is null) return;
        try
        {
            set(_serial);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AddMessage(LineKind.Warn, $"{name} ayarlanamadı: {ex.Message}");
        }
    }

    partial void OnEncodingNameChanged(string value)
    {
        _s.Encoding = value;
        _format.Encoding = TextEncodings.Get(value);
        RefreshLines();
    }

    partial void OnHidReportIdTextChanged(string value)
    {
        if (TryParseByte(value, out var b)) _s.HidReportId = b;
    }

    partial void OnShowTimestampsChanged(bool value) => _s.ShowTimestamps = value;

    partial void OnShowHexChanged(bool value)
    {
        _s.ShowHex = value;
        _format.ShowHex = value;
        RefreshLines();
    }

    partial void OnShowControlChanged(bool value)
    {
        _s.ShowControl = value;
        _format.ShowControl = value;
        RefreshLines();
    }

    partial void OnShowTxChanged(bool value) => _s.ShowTx = value;
    partial void OnAutoScrollChanged(bool value) => _s.AutoScroll = value;

    partial void OnSplitOnNewlineChanged(bool value)
    {
        _s.SplitOnNewline = value;
        _assembler.SplitOnNewline = value;
    }

    partial void OnIdleGapTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms <= 10_000)
        {
            _s.IdleGapMs = ms;
            _assembler.IdleGap = TimeSpan.FromMilliseconds(ms);
        }
    }

    partial void OnSendHexChanged(bool value)
    {
        _s.SendHex = value;
        OnPropertyChanged(nameof(SendHint));
    }

    partial void OnEscapesChanged(bool value) => _s.Escapes = value;
    partial void OnLineEndingChanged(LineEnding value) => _s.LineEnding = value;
    partial void OnChecksumChanged(ChecksumKind value) => _s.Checksum = value;

    partial void OnPeriodTextChanged(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) && ms >= 10)
        {
            _s.PeriodMs = ms;
            _periodicTimer.Interval = TimeSpan.FromMilliseconds(ms);
        }
    }

    partial void OnIsPeriodicChanged(bool value)
    {
        if (!value)
        {
            _periodicTimer.Stop();
            return;
        }
        if (!int.TryParse(PeriodText, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) || ms < 10)
        {
            AddMessage(LineKind.Error, "Periyot en az 10 ms olmalı.");
            IsPeriodic = false;
            return;
        }
        _periodicTimer.Interval = TimeSpan.FromMilliseconds(ms);
        _periodicTimer.Start();
    }

    // ================= Açılış / kapanış =================

    public async Task InitializeAsync()
    {
        _log.Info($"MyG Com Manager {VersionText} açıldı.");
        _assembler.SplitOnNewline = SplitOnNewline;
        _assembler.IdleGap = TimeSpan.FromMilliseconds(_s.IdleGapMs);
        _format.Encoding = TextEncodings.Get(EncodingName);
        _format.ShowHex = ShowHex;
        _format.ShowControl = ShowControl;
        await RefreshPortsAsync();
        _ = CheckForUpdatesCoreAsync(manual: false);
    }

    public async Task ShutdownAsync()
    {
        IsPeriodic = false;
        Modbus.Stop();
        _reconnectTimer.Stop();
        _s.History = [.. _history];
        _s.QuickCommands = [.. QuickCommands];
        _settingsService.Save();
        await CloseSessionsAsync();
        _updates.ApplyOnExit();
    }

    // ================= Port / cihaz listeleri =================

    private readonly List<string> _history = [];

    /// <summary>Görünüm, Windows bir cihaz takıldı/çıkarıldı dediğinde çağırır (WM_DEVICECHANGE).</summary>
    public async Task OnDevicesChangedAsync()
    {
        await RefreshPortsAsync();
        if (Mode == ConnectionMode.Hid && !IsConnected) RefreshHid();
    }

    [RelayCommand]
    private async Task RefreshPortsAsync()
    {
        if (_refreshingPorts) return;
        _refreshingPorts = true;
        try
        {
            UiHangDetector.Mark("port listesi");
            var list = await Task.Run(PortCatalog.GetPorts);
            var wanted = SelectedPort?.Name ?? _s.PortName;
            var added = list.Where(p => Ports.All(o => !o.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase))).ToList();
            var removed = Ports.Where(o => list.All(p => !p.Name.Equals(o.Name, StringComparison.OrdinalIgnoreCase))).ToList();
            var first = !_portsLoaded;
            _portsLoaded = true;

            Ports.Clear();
            foreach (var p in list) Ports.Add(p);
            SelectedPort = Ports.FirstOrDefault(p => p.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                ?? (State == LinkState.Disconnected ? Ports.FirstOrDefault() : SelectedPort);
            OnPropertyChanged(nameof(SelectedPortDetail));

            if (!first)
            {
                foreach (var p in added) AddMessage(LineKind.Info, $"Port takıldı: {p.Display}");
                foreach (var p in removed) AddMessage(LineKind.Info, $"Port çıkarıldı: {p.Name}");
            }

            // Bağlı port listeden kalktıysa okuma hatası beklemeden kopmuş say
            if (_serial is not null && State == LinkState.Connected &&
                list.All(p => !p.Name.Equals(_serial.Options.PortName, StringComparison.OrdinalIgnoreCase)))
            {
                await HandleLostAsync(_serial, "port sistemden kaldırıldı (kablo çekildi?)");
            }
        }
        finally
        {
            _refreshingPorts = false;
        }
    }

    [RelayCommand]
    private void RefreshHid()
    {
        try
        {
            var wanted = SelectedHid?.Path ?? _s.HidDevicePath;
            var list = HidCatalog.GetDevices();
            HidDevices.Clear();
            foreach (var d in list) HidDevices.Add(d);
            SelectedHid = HidDevices.FirstOrDefault(d => d.Path == wanted) ?? HidDevices.FirstOrDefault();
        }
        catch (Exception ex)
        {
            AddMessage(LineKind.Error, $"HID cihazları listelenemedi: {ex.Message}");
        }
    }

    // ================= Bağlan / kes =================

    [RelayCommand]
    private async Task ToggleConnectionAsync()
    {
        if (Modbus.Scan?.IsScanning == true)
        {
            AddMessage(LineKind.Warn, "Otomatik algılama sürüyor; önce Durdur'a bas.");
            return;
        }
        switch (State)
        {
            case LinkState.Connected:
                await DisconnectAsync();
                break;
            case LinkState.Reconnecting:
                _reconnectTimer.Stop();
                State = LinkState.Disconnected;
                StateDetail = "Yeniden bağlanma durduruldu";
                AddMessage(LineKind.Info, "Yeniden bağlanma durduruldu.");
                break;
            default:
                if (Mode == ConnectionMode.Serial) await ConnectSerialAsync(quiet: false);
                else await ConnectHidAsync();
                break;
        }
    }

    private bool TryBuildSerialOptions(out SerialOptions options)
    {
        options = null!;
        if (SelectedPort is null)
        {
            AddMessage(LineKind.Error, "COM port seçilmedi. Cihazı takıp ⟳ ile listeyi yenile.");
            return false;
        }
        if (!int.TryParse(BaudText, NumberStyles.None, CultureInfo.InvariantCulture, out var baud) || baud is < 50 or > 20_000_000)
        {
            AddMessage(LineKind.Error, $"Geçersiz baud: '{BaudText}'");
            return false;
        }
        options = new SerialOptions(SelectedPort.Name, baud, DataBits, Parity, StopBits, Handshake, Dtr, Rts);
        return true;
    }

    private async Task<bool> ConnectSerialAsync(bool quiet, SerialOptions? reuse = null)
    {
        SerialOptions opts;
        if (reuse is not null)
        {
            opts = reuse with { Dtr = Dtr, Rts = Rts };
        }
        else if (!TryBuildSerialOptions(out opts))
        {
            return false;
        }

        SerialSession session;
        try
        {
            UiHangDetector.Mark("port açma " + opts.PortName);
            session = await Task.Run(() => SerialSession.Open(opts));
        }
        catch (UnauthorizedAccessException)
        {
            if (!quiet) AddMessage(LineKind.Error, $"{opts.PortName} açılamadı: port başka bir program tarafından kullanılıyor (Arduino IDE, PuTTY, başka bir kopya...).");
            return false;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            if (!quiet) AddMessage(LineKind.Error, $"{opts.PortName} açılamadı: {ex.Message}");
            return false;
        }

        _serial = session;
        session.DataReceived += OnData;
        session.Faulted += reason => _ui.BeginInvoke(async () => await HandleLostAsync(session, reason));
        _assembler.Reset();
        _openRxLine = null;
        _s.PortName = opts.PortName;
        State = LinkState.Connected;
        var desc = Ports.FirstOrDefault(p => p.Name == opts.PortName)?.Description;
        var fmt = SerialFormat.Short(opts.DataBits, opts.Parity.ToString(), opts.StopBits.ToString());
        StateDetail = $"{opts.PortName} · {opts.BaudRate} {fmt}" + (desc is null ? "" : $" · {desc}");
        _log.Success($"{opts.PortName} açıldı ({opts.BaudRate} {fmt}" +
            (opts.Handshake == System.IO.Ports.Handshake.None ? "" : $", akış: {opts.Handshake}") + ").");
        PollPins();
        _pinTimer.Start();
        _settingsService.Save();
        return true;
    }

    private async Task ConnectHidAsync()
    {
        if (SelectedHid is not { } info)
        {
            AddMessage(LineKind.Error, "HID cihazı seçilmedi.");
            return;
        }
        HidSession session;
        try
        {
            session = await Task.Run(() => HidSession.Open(info));
        }
        catch (Exception ex)
        {
            AddMessage(LineKind.Error, $"{info.Display} açılamadı: {ex.Message}");
            return;
        }
        _hid = session;
        session.DataReceived += OnData;
        session.Faulted += reason => _ui.BeginInvoke(async () => await HandleLostAsync(session, reason));
        _assembler.Reset();
        _openRxLine = null;
        _s.HidDevicePath = info.Path;
        State = LinkState.Connected;
        StateDetail = $"HID {info.Vid:X4}:{info.Pid:X4} · {info.Product}";
        _log.Success($"HID açıldı: {info.Display} (giriş {info.InputLength} B, çıkış {info.OutputLength} B).");
        if (!ShowHex)
        {
            ShowHex = true;
            AddMessage(LineKind.Info, "HID raporları için HEX görünüm açıldı.");
        }
        _settingsService.Save();
    }

    /// <summary>Algılama portu kendisi açacağı için açık bağlantıyı kapatır.</summary>
    private async Task ReleasePortAsync()
    {
        if (Mode != ConnectionMode.Serial) Mode = ConnectionMode.Serial;
        if (State == LinkState.Connected)
        {
            await DisconnectAsync();
            AddMessage(LineKind.Info, "Otomatik algılama için bağlantı kapatıldı.");
        }
        else if (State == LinkState.Reconnecting)
        {
            _reconnectTimer.Stop();
            State = LinkState.Disconnected;
        }
    }

    /// <summary>Algılamada bulunan ayarları sol tarafa ve Modbus sayfasına uygular, bağlanır.</summary>
    private async Task ApplyScanHitAsync(ScanHit hit)
    {
        if (State != LinkState.Disconnected) await ReleasePortAsync();
        var c = hit.Combo;
        Mode = ConnectionMode.Serial;
        BaudText = c.BaudRate.ToString(CultureInfo.InvariantCulture);
        DataBits = c.DataBits;
        Parity = c.Parity switch { SerialParity.Even => System.IO.Ports.Parity.Even, SerialParity.Odd => System.IO.Ports.Parity.Odd, _ => System.IO.Ports.Parity.None };
        StopBits = c.StopBits == 2 ? System.IO.Ports.StopBits.Two : System.IO.Ports.StopBits.One;
        Handshake = System.IO.Ports.Handshake.None;

        if (c.Protocol == ScanProtocol.Mks)
        {
            IsModbusPage = false;
            SendHex = true;
            Checksum = ChecksumKind.Sum8;
            ShowHex = true;
            SendText = $"FA {hit.Slave:X2} 30";
            AddMessage(LineKind.Info, $"MKS sürücü (adres {hit.Slave}) Modbus kapalı: kendi protokolü için Terminal hazırlandı " +
                "(HEX + toplam). 'FA adr 30' encoder okur. Modbus'u açmak için sürücü menüsünden Mb_RTU → Enable.");
        }
        else
        {
            Modbus.SlaveText = hit.SlaveText;
            Modbus.Ascii = c.Protocol == ScanProtocol.Ascii;
            Modbus.SkipEcho = hit.Echo;
            Modbus.View = ModbusView.Live;
            IsModbusPage = true;
        }
        await ConnectSerialAsync(quiet: false);
    }

    private async Task DisconnectAsync()
    {
        IsPeriodic = false;
        Modbus.IsPolling = false;
        _reconnectTimer.Stop();
        var name = _serial?.Options.PortName ?? (_hid is not null ? "HID cihazı" : "Bağlantı");
        await CloseSessionsAsync();
        State = LinkState.Disconnected;
        StateDetail = "Bağlantı kapatıldı";
        _log.Info($"{name} kapatıldı.");
    }

    private async Task CloseSessionsAsync()
    {
        _pinTimer.Stop();
        PinCts = PinDsr = PinCd = false;
        if (_serial is { } s)
        {
            _serial = null;
            s.DataReceived -= OnData;
            await s.DisposeAsync();
        }
        if (_hid is { } h)
        {
            _hid = null;
            h.DataReceived -= OnData;
            await h.DisposeAsync();
        }
        FlushIncoming();
    }

    /// <summary>Bağlantı kendiliğinden koptu (USB çekildi, sürücü hatası...).</summary>
    private async Task HandleLostAsync(object session, string reason)
    {
        if (!ReferenceEquals(session, _serial) && !ReferenceEquals(session, _hid)) return; // eski oturum
        var serialOptions = _serial?.Options;
        await CloseSessionsAsync();
        _log.Warn($"Bağlantı koptu: {reason}");

        if (serialOptions is not null && AutoReconnect)
        {
            _reconnectOptions = serialOptions;
            State = LinkState.Reconnecting;
            StateDetail = $"{serialOptions.PortName} bekleniyor...";
            AddMessage(LineKind.Info, $"{serialOptions.PortName} yeniden takılınca otomatik bağlanılacak.");
            _reconnectTimer.Start();
        }
        else
        {
            IsPeriodic = false;
            State = LinkState.Disconnected;
            StateDetail = "Bağlantı koptu";
        }
    }

    private SerialOptions? _reconnectOptions;

    private async Task TryReconnectAsync()
    {
        if (State != LinkState.Reconnecting || _reconnectOptions is null || _reconnectBusy)
        {
            _reconnectTimer.Stop();
            return;
        }
        if (!SerialPort.GetPortNames().Contains(_reconnectOptions.PortName, StringComparer.OrdinalIgnoreCase)) return;
        _reconnectBusy = true;
        try
        {
            if (await ConnectSerialAsync(quiet: true, _reconnectOptions))
            {
                _reconnectTimer.Stop();
                _log.Success($"{_reconnectOptions.PortName} yeniden bağlandı.");
            }
        }
        finally
        {
            _reconnectBusy = false;
        }
    }

    private void PollPins()
    {
        if (_serial?.ReadPins() is { } pins)
        {
            PinCts = pins.Cts;
            PinDsr = pins.Dsr;
            PinCd = pins.Cd;
        }
    }

    // ================= Veri alma =================

    /// <summary>Okuma iş parçacığından gelir: yalnız kuyruğa atılır, ekrana 40 ms'de bir toplu yazılır.</summary>
    private void OnData(byte[] data)
    {
        // Modbus isteği cevap bekliyorsa veri ona gider, terminale düşmez
        if (_serial is not null && Modbus.Master.Feed(data)) return;
        _incoming.Enqueue((DateTime.Now, data));
    }

    private void FlushIncoming()
    {
        if (_incoming.IsEmpty) return;
        var any = false;
        var hid = _hid is not null;
        while (_incoming.TryDequeue(out var item))
        {
            RxBytes += item.Data.Length;
            if (hid) _assembler.Break(); // her HID raporu ayrı satır
            foreach (var seg in _assembler.Feed(item.Data, item.Time))
            {
                if (seg.StartsNewLine || _openRxLine is null)
                {
                    _openRxLine = TerminalLine.Data(item.Time, LineKind.Rx, _format, seg.Data);
                    Lines.Add(_openRxLine);
                }
                else
                {
                    _openRxLine.Append(seg.Data);
                }
                any = true;
            }
        }
        if (any)
        {
            TrimLines();
            LinesFlushed?.Invoke();
        }
    }

    private void TrimLines()
    {
        var max = _s.MaxLines;
        if (Lines.Count <= max + 200) return;
        var remove = Lines.Count - max;
        for (var i = 0; i < remove; i++) Lines.RemoveAt(0);
    }

    private void AddMessage(LineKind kind, string message, DateTime? time = null)
    {
        _assembler.Break();
        _openRxLine = null;
        Lines.Add(TerminalLine.Message(time ?? DateTime.Now, kind, _format, message));
        TrimLines();
        LinesFlushed?.Invoke();
    }

    private void RefreshLines()
    {
        foreach (var l in Lines) l.Refresh();
    }

    // ================= Gönderme =================

    private bool CanSend() => State == LinkState.Connected;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        if (await SendPayloadAsync(SendText, SendHex, quiet: false))
        {
            RememberHistory(SendText);
        }
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task RunQuickCommandAsync(QuickCommand? q)
    {
        if (q is not null) await SendPayloadAsync(q.Payload, q.IsHex, quiet: false);
    }

    private async Task PeriodicTickAsync()
    {
        if (_periodicBusy || State != LinkState.Connected) return;
        _periodicBusy = true;
        try
        {
            if (!await SendPayloadAsync(SendText, SendHex, quiet: false))
            {
                IsPeriodic = false;
                AddMessage(LineKind.Warn, "Periyodik gönderim durduruldu.");
            }
        }
        finally
        {
            _periodicBusy = false;
        }
    }

    private async Task<bool> SendPayloadAsync(string text, bool hex, bool quiet)
    {
        if (State != LinkState.Connected) return false;
        byte[] payload;
        try
        {
            payload = BuildPayload(text, hex);
        }
        catch (FormatException ex)
        {
            AddMessage(LineKind.Error, ex.Message);
            return false;
        }
        if (payload.Length == 0)
        {
            if (!quiet) AddMessage(LineKind.Warn, "Gönderilecek veri yok.");
            return false;
        }

        try
        {
            byte[] sent;
            if (_serial is { } s)
            {
                await s.WriteAsync(payload);
                sent = payload;
            }
            else if (_hid is { } h)
            {
                if (!TryParseByte(HidReportIdText, out var id))
                {
                    AddMessage(LineKind.Error, $"Geçersiz rapor kimliği: '{HidReportIdText}' (00-FF)");
                    return false;
                }
                sent = await h.WriteAsync(id, payload);
            }
            else
            {
                return false;
            }
            TxBytes += sent.Length;
            if (ShowTx)
            {
                _assembler.Break();
                _openRxLine = null;
                Lines.Add(TerminalLine.Data(DateTime.Now, LineKind.Tx, _format, sent));
                TrimLines();
                LinesFlushed?.Invoke();
            }
            return true;
        }
        catch (TimeoutException)
        {
            AddMessage(LineKind.Error, "Gönderim zaman aşımı: karşı taraf veri kabul etmiyor (akış kontrolü / CTS?).");
            return false;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            AddMessage(LineKind.Error, $"Gönderilemedi: {ex.Message}");
            return false;
        }
    }

    /// <summary>Metin/HEX → bayt; sağlama eklenir; metin kipinde satır sonu en sona eklenir. HID'de giriş hep HEX'tir.</summary>
    private byte[] BuildPayload(string text, bool hex)
    {
        if (Mode == ConnectionMode.Hid) return PayloadParser.ParseHex(text);
        var data = hex ? PayloadParser.ParseHex(text) : PayloadParser.ParseText(text, _format.Encoding, Escapes);
        data = Checksums.Append(data, Checksum);
        return hex ? data : [.. data, .. LineEndings.Bytes(LineEnding)];
    }

    // ---- Geçmiş (↑ ↓) ----

    private void RememberHistory(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        _history.Remove(text);
        _history.Add(text);
        if (_history.Count > MaxHistory) _history.RemoveAt(0);
        _historyIndex = -1;
    }

    private void LoadHistory() => _history.AddRange(_s.History.TakeLast(MaxHistory));

    /// <summary>↑ (older=true) / ↓ ile gönderim geçmişinde gezinir.</summary>
    public void NavigateHistory(bool older)
    {
        if (_history.Count == 0) return;
        if (_historyIndex < 0) _historyIndex = _history.Count;
        _historyIndex = Math.Clamp(_historyIndex + (older ? -1 : 1), 0, _history.Count);
        SendText = _historyIndex < _history.Count ? _history[_historyIndex] : "";
    }

    // ---- Hızlı komutlar ----

    [RelayCommand]
    private void AddQuickCommand()
    {
        if (string.IsNullOrWhiteSpace(SendText))
        {
            AddMessage(LineKind.Warn, "Önce gönderme kutusuna komutu yaz, sonra + ile kaydet.");
            return;
        }
        var hex = SendHex || Mode == ConnectionMode.Hid;
        if (QuickCommands.Any(q => q.Payload == SendText && q.IsHex == hex)) return;
        var name = SendText.Length > 24 ? SendText[..22] + "…" : SendText;
        QuickCommands.Add(new QuickCommand { Name = name, Payload = SendText, IsHex = hex });
        _s.QuickCommands = [.. QuickCommands];
        _settingsService.Save();
    }

    [RelayCommand]
    private void RemoveQuickCommand(QuickCommand? q)
    {
        if (q is null) return;
        QuickCommands.Remove(q);
        _s.QuickCommands = [.. QuickCommands];
        _settingsService.Save();
    }

    [RelayCommand]
    private void EditQuickCommand(QuickCommand? q)
    {
        if (q is null) return;
        SendText = q.Payload;
        SendHex = q.IsHex;
    }

    // ---- Terminal araçları ----

    [RelayCommand]
    private void Clear()
    {
        Lines.Clear();
        _openRxLine = null;
        _assembler.Break();
        RxBytes = 0;
        TxBytes = 0;
    }

    public string ExportText(IEnumerable<TerminalLine> lines, bool withTime) =>
        string.Join(Environment.NewLine, lines.Select(l => l.ToExport(withTime)));

    public void ExportTo(string path)
    {
        try
        {
            File.WriteAllText(path, ExportText(Lines, withTime: true) + Environment.NewLine);
            _log.Success($"Terminal kaydedildi: {path} ({Lines.Count} satır)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Error($"Kaydedilemedi: {ex.Message}");
        }
    }

    [RelayCommand]
    private void OpenDataFolder() =>
        Process.Start(new ProcessStartInfo(AppPaths.DataFolder) { UseShellExecute = true })?.Dispose();

    [RelayCommand]
    private static void OpenDeviceManager()
    {
        try
        {
            Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    // ================= Güncelleme =================

    [RelayCommand]
    private Task CheckForUpdatesAsync() => CheckForUpdatesCoreAsync(manual: true);

    private async Task CheckForUpdatesCoreAsync(bool manual)
    {
        if (IsUpdateReady) return;
        UiHangDetector.Mark("güncelleme denetimi");
        if (await Task.Run(() => _updates.CheckAndDownloadAsync(manual)))
        {
            UpdateText = $"Yeni sürüm hazır: v{_updates.PendingVersion}";
            IsUpdateReady = true;
        }
    }

    [RelayCommand]
    private async Task RestartForUpdateAsync()
    {
        IsPeriodic = false;
        _s.History = [.. _history];
        _settingsService.Save();
        await CloseSessionsAsync();
        _updates.ApplyAndRestart();
    }

    // ================= Yardımcılar =================

    private static bool TryParseByte(string text, out byte value)
    {
        var t = text.Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        return byte.TryParse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }

    private static string FormatBytes(long n) => n switch
    {
        < 1024 => $"{n} B",
        < 1024 * 1024 => $"{n / 1024.0:0.0} KB",
        _ => $"{n / (1024.0 * 1024):0.00} MB",
    };
}
