using Velopack;

namespace MYG.UartComManager;

/// <summary>
/// Giriş noktası: önce Velopack kurulum/güncelleme/kaldırma kancaları (bu durumlarda program açılmadan çıkar), sonra WPF.
/// Aynı anda birden fazla kopya açılabilir (iki ayrı COM portu izlemek için).
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main()
    {
        VelopackApp.Build().Run();

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
