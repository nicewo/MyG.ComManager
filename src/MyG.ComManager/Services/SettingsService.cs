using System.Text.Json;
using System.Text.Json.Serialization;
using MyG.ComManager.Core;
using MyG.ComManager.Core.Modbus;

namespace MyG.ComManager.Services;

public sealed class QuickCommand
{
    public string Name { get; set; } = "";
    public string Payload { get; set; } = "";
    public bool IsHex { get; set; }
}

public sealed class AppSettings
{
    // Bağlantı
    public string Mode { get; set; } = "Serial";
    public string? PortName { get; set; }
    public int BaudRate { get; set; } = 115200;
    public int DataBits { get; set; } = 8;
    public string Parity { get; set; } = "None";
    public string StopBits { get; set; } = "One";
    public string Handshake { get; set; } = "None";
    public bool Dtr { get; set; }
    public bool Rts { get; set; }
    public bool AutoReconnect { get; set; } = true;
    public string Encoding { get; set; } = "UTF-8";
    public string? HidDevicePath { get; set; }
    public int HidReportId { get; set; }

    // Terminal
    public bool ShowTimestamps { get; set; } = true;
    public bool ShowHex { get; set; }
    public bool ShowControl { get; set; }
    public bool ShowTx { get; set; } = true;
    public bool AutoScroll { get; set; } = true;
    public bool SplitOnNewline { get; set; } = true;
    /// <summary>Bu kadar ms veri gelmezse sonraki veri yeni satırda başlar (0 = kapalı).</summary>
    public int IdleGapMs { get; set; } = 100;
    public int MaxLines { get; set; } = 5000;

    // Gönderme
    public bool SendHex { get; set; }
    public bool Escapes { get; set; } = true;
    public LineEnding LineEnding { get; set; } = LineEnding.Lf;
    public ChecksumKind Checksum { get; set; } = ChecksumKind.None;
    public int PeriodMs { get; set; } = 1000;
    public List<string> History { get; set; } = [];
    public List<QuickCommand> QuickCommands { get; set; } = [];

    // Sayfa: "Terminal" / "Modbus"
    public string Page { get; set; } = "Terminal";

    // Modbus RTU
    public ModbusSettings Modbus { get; set; } = new();
}

public sealed class ModbusSettings
{
    public int Slave { get; set; } = 1;
    public ModbusFunction Function { get; set; } = ModbusFunction.ReadHoldingRegisters;
    public string Address { get; set; } = "0";
    public int Quantity { get; set; } = 10;
    public ValueFormat Format { get; set; } = ValueFormat.UInt16;
    public bool WordSwap { get; set; }
    public bool ShowDelta { get; set; }
    public int PollMs { get; set; } = 500;
    public int TimeoutMs { get; set; } = 500;
    public bool SkipEcho { get; set; }
    public bool ShowTraffic { get; set; } = true;
    public ModbusFunction WriteFunction { get; set; } = ModbusFunction.WriteSingleRegister;
    public string WriteAddress { get; set; } = "0";
    public string WriteValues { get; set; } = "";

    // Toplu aktarım
    public bool BulkView { get; set; }
    public string View { get; set; } = "Live";

    /// <summary>Cihaz şablonu sekmesinde son seçilen şablonun adı (isteğe bağlı).</summary>
    public string TemplateName { get; set; } = "";
    public bool Ascii { get; set; }

    // Bağlantı türü: "Serial" (varsayılan) ya da "Tcp"; eski ayar dosyalarında yok
    public string Connection { get; set; } = "Serial";
    public string TcpHost { get; set; } = "";
    public int TcpPort { get; set; } = 502;

    // Otomatik algılama
    public bool ScanRtu { get; set; } = true;
    public bool ScanAscii { get; set; } = true;
    public bool ScanMks { get; set; } = true;
    public bool ScanFullBus { get; set; }
    public bool ScanStopOnFirst { get; set; } = true;
    public int ScanMarginMs { get; set; } = 50;
    public int ScanListenMs { get; set; } = 1500;
    public int BulkSourceSlave { get; set; } = 1;
    public ModbusFunction BulkFunction { get; set; } = ModbusFunction.ReadHoldingRegisters;
    public string BulkAddress { get; set; } = "0";
    public int BulkCount { get; set; } = 100;
    public int BulkTargetSlave { get; set; } = 2;
    public bool BulkSingleWrites { get; set; }
    public int BulkBlockSize { get; set; } = 100;
    public bool BulkVerify { get; set; } = true;
}

/// <summary>%AppData%\MYG TECH\ComManager\settings.json</summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _file = Path.Combine(AppPaths.DataFolder, "settings.json");

    public AppSettings Settings { get; }

    public SettingsService()
    {
        Settings = Load() ?? new AppSettings();
        if (Settings.BaudRate <= 0) Settings.BaudRate = 115200;
        if (Settings.DataBits is < 5 or > 8) Settings.DataBits = 8;
        if (Settings.MaxLines is < 500 or > 200_000) Settings.MaxLines = 5000;
        if (Settings.IdleGapMs is < 0 or > 10_000) Settings.IdleGapMs = 100;
        if (Settings.PeriodMs is < 10 or > 3_600_000) Settings.PeriodMs = 1000;
        Settings.Modbus ??= new ModbusSettings();
    }

    private AppSettings? Load()
    {
        try
        {
            return File.Exists(_file) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_file), Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(_file, JsonSerializer.Serialize(Settings, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
