using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls.Primitives;
using MyG.ComManager;
using MyG.ComManager.Core.Modbus;
using MyG.ComManager.Services;
using MyG.ComManager.ViewModels;

namespace MYG.Screenshots;

/// <summary>
/// MyG Com Manager ekran görüntüleri. Kullanım: MyG.ComManager.Screenshots.exe &lt;çıktı klasörü&gt; [sürüm]
/// Gerçek port/cihaz/ayar bilgisi görünmez: her şey aşağıdaki demo verisidir. Hiçbir porta bağlanılmaz.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine("docs", "screenshots"));
        var version = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]) ? args[1] : "v1.0.0";
        try
        {
            Shot.Watchdog(90);
            Velopack.VelopackApp.Build().Run();
            Shot.UseResourcesOf(typeof(App).Assembly);
            // Uygulamanın kaynakları (App.xaml) yüklenir ama açılış kodu (OnStartup: gerçek pencere, ağ/port işleri) ÇALIŞMAZ
            var app = new App();
            app.InitializeComponent();
            Shot.SkipAppStartup();

            var log = new AppLog();
            var vm = new MainViewModel(log, new SettingsService(), new UpdateService(log));
            var window = new MainWindow(vm);
            var host = Shot.Adopt(window, 1240, 820);

            Demo.Common(vm, version);
            Demo.Terminal(vm);
            Check(window, "PageTerminal");
            Console.WriteLine("adım: görüntü alınıyor");
            Shot.Save(host, Path.Combine(outDir, "01-seri-terminal.png"));

            Demo.Modbus(vm);
            Check(window, "PageModbus");
            Check(window, "ModbusLive");
            Console.WriteLine("adım: görüntü alınıyor");
            Shot.Save(host, Path.Combine(outDir, "02-modbus-rtu.png"));
            Environment.Exit(0);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.Exit(1);
            return 1;
        }
    }

    private static void Check(Window window, string name)
    {
        if (window.FindName(name) is ToggleButton t) t.IsChecked = true;
    }
}

internal static class Demo
{
    private static readonly DateTime T0 = DateTime.Today.AddHours(10).AddMinutes(32).AddSeconds(5);

    public static void Common(MainViewModel vm, string version)
    {
        vm.VersionText = version;
        vm.IsUpdateReady = false;
        vm.Mode = ConnectionMode.Serial;

        vm.Ports.Clear();
        vm.Ports.Add(new PortInfo("COM3", "Silicon Labs CP210x USB to UART Bridge", "Silicon Labs", "10C4", "EA60"));
        vm.Ports.Add(new PortInfo("COM5", "USB-SERIAL CH340", "wch.cn", "1A86", "7523"));
        vm.Ports.Add(new PortInfo("COM7", "USB Serial Port (RS485)", "FTDI", "0403", "6001"));

        vm.QuickCommands.Clear();
        vm.QuickCommands.Add(new QuickCommand { Name = "Durum", Payload = "STATUS?" });
        vm.QuickCommands.Add(new QuickCommand { Name = "Pompa aç", Payload = "SET PUMP ON" });
        vm.QuickCommands.Add(new QuickCommand { Name = "Pompa kapat", Payload = "SET PUMP OFF" });
        vm.QuickCommands.Add(new QuickCommand { Name = "Sürüm", Payload = "VER?" });
        vm.QuickCommands.Add(new QuickCommand { Name = "Ping", Payload = "AA 55 01 00", IsHex = true });
    }

    public static void Terminal(MainViewModel vm)
    {
        vm.IsModbusPage = false;
        vm.SelectedPort = vm.Ports[1];
        vm.BaudText = "115200";
        vm.DataBits = 8;
        vm.Parity = System.IO.Ports.Parity.None;
        vm.StopBits = System.IO.Ports.StopBits.One;
        vm.ShowTimestamps = true;
        vm.ShowHex = false;
        vm.ShowTx = true;
        vm.AutoScroll = true;
        vm.SendHex = false;
        vm.SendText = "SET PUMP ON";
        vm.State = LinkState.Connected;
        vm.StateDetail = "COM5 · 115200 8N1 · USB-SERIAL CH340";
        vm.PinCts = true;
        vm.PinDsr = true;
        vm.RxBytes = 18_432;
        vm.TxBytes = 96;

        var format = (TerminalFormat)typeof(MainViewModel)
            .GetField("_format", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        var t = T0;
        TerminalLine Rx(string s) => TerminalLine.Data(t = t.AddMilliseconds(137), LineKind.Rx, format, Encoding.UTF8.GetBytes(s));
        TerminalLine Tx(string s) => TerminalLine.Data(t = t.AddMilliseconds(1850), LineKind.Tx, format, Encoding.UTF8.GetBytes(s));
        TerminalLine Msg(LineKind k, string s) => TerminalLine.Message(t = t.AddMilliseconds(20), k, format, s);

        vm.Lines.Clear();
        foreach (var line in new[]
        {
            Msg(LineKind.Success, "COM5 açıldı · 115200 8N1"),
            Rx("[BOOT] DepoLink pompa kartı · fw 1.4.2"),
            Rx("[LORA] 868.1 MHz · SF9 · BW125 · hazır"),
            Rx("[DEPO] seviye=72%  sınır: aç<30%  kapat>90%"),
            Tx("STATUS?"),
            Rx("STATE=IDLE LEVEL=72% PUMP=OFF RSSI=-71 SNR=9.5"),
            Tx("SET PUMP ON"),
            Rx("OK"),
            Rx("[POMPA] kontaktör çekti · akım 6.8 A"),
            Rx("STATE=RUN LEVEL=72% PUMP=ON RSSI=-70 SNR=9.8"),
            Rx("[LORA] depo paketi alındı · seviye=74%"),
            Rx("[LORA] depo paketi alındı · seviye=77%"),
            Tx("VER?"),
            Rx("DepoLink 1.4.2 build 2026-11-28"),
            Rx("[LORA] depo paketi alındı · seviye=81%"),
            Msg(LineKind.Info, "Hızlı komut: Durum"),
            Tx("STATUS?"),
            Rx("STATE=RUN LEVEL=81% PUMP=ON RSSI=-69 SNR=10.1"),
        })
        {
            vm.Lines.Add(line);
        }
    }

    public static void Modbus(MainViewModel vm)
    {
        vm.IsModbusPage = true;
        vm.SelectedPort = vm.Ports[2];
        vm.BaudText = "9600";
        vm.Parity = System.IO.Ports.Parity.Even;
        vm.State = LinkState.Connected;
        vm.StateDetail = "COM7 · 9600 8E1 · USB Serial Port (RS485)";

        var m = vm.Modbus;
        m.IsConnected = true; // OnStateChanged gerçek port olmadığı için false yapar; demo için açık göster
        m.IsBulkView = false;
        m.SlaveText = "1";
        m.Function = ModbusFunction.ReadHoldingRegisters;
        m.AddressText = "4096";
        m.QuantityText = "12";
        m.Format = MyG.ComManager.Core.Modbus.ValueFormat.Int16;
        m.ShowDelta = true;
        m.PollText = "500";
        m.TimeoutText = "500";
        m.ShowTraffic = true;
        m.WriteFunction = ModbusFunction.WriteSingleRegister;
        m.WriteAddressText = "4096";
        m.WriteValuesText = "860";
        m.OkCount = 1284;
        m.TimeoutCount = 2;
        m.ErrorCount = 0;
        m.LastResult = "Tamam · 38 ms";
        m.LastOk = true;

        ushort[] first = [850, 847, 120, 35, 1, 3000, 2985, 0, 412, 65, 1, 7];
        ushort[] now = [850, 848, 120, 35, 1, 3000, 2991, 0, 413, 65, 1, 7];
        m.Rows.Clear();
        for (var i = 0; i < now.Length; i++)
        {
            var a = (ushort)(0x1000 + i);
            var row = new ModbusRow(a, ModbusRtu.Reference(ModbusFunction.ReadHoldingRegisters, a), ModbusAddress.DeltaName(a, false), false);
            row.SetRaw(first[i], ((short)first[i]).ToString(System.Globalization.CultureInfo.InvariantCulture), first: true);
            row.SetRaw(now[i], ((short)now[i]).ToString(System.Globalization.CultureInfo.InvariantCulture), first: false);
            m.Rows.Add(row);
        }

        var hex = new TerminalFormat { ShowHex = true };
        var t = T0.AddMinutes(4);
        byte[] Bytes(string s) => Convert.FromHexString(s.Replace(" ", "", StringComparison.Ordinal));
        m.Traffic.Clear();
        for (var i = 0; i < 4; i++)
        {
            m.Traffic.Add(TerminalLine.Data(t = t.AddMilliseconds(500), LineKind.Tx, hex, Bytes("01 03 10 00 00 0C 41 0F")));
            m.Traffic.Add(TerminalLine.Data(t = t.AddMilliseconds(38), LineKind.Rx, hex, Bytes(i < 3
                ? "01 03 18 03 52 03 4F 00 78 00 23 00 01 0B B8 0B A9 00 00 01 9C 00 41 00 01 00 07 69 CC"
                : "01 03 18 03 52 03 50 00 78 00 23 00 01 0B B8 0B AF 00 00 01 9D 00 41 00 01 00 07 8A EA")));
        }
    }
}
