using System.Diagnostics;
using System.Windows.Threading;

namespace MYG.UartComManager.Services;

/// <summary>
/// Arayüz iş parçacığı 3 sn'den uzun cevap vermezse app.log'a yazar (donma teşhisi için).
/// Son yapılan işlem <see cref="Mark"/> ile işaretlenir; donma kaydında o da yazılır.
/// </summary>
public static class UiHangDetector
{
    private static volatile string _lastMark = "-";

    public static void Mark(string what) => _lastMark = what;

    public static void Start(Dispatcher ui, AppLog log)
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(1000);
                var sw = Stopwatch.StartNew();
                var op = ui.BeginInvoke(() => { }, DispatcherPriority.Normal);
                if (op.Wait(TimeSpan.FromSeconds(3)) == DispatcherOperationStatus.Completed) continue;

                var mark = _lastMark;
                log.Warn($"Arayüz donması başladı (son işlem: {mark})");
                op.Wait();
                log.Warn($"Arayüz donması bitti: {sw.Elapsed.TotalSeconds:0.0} sn (son işlem: {mark})");
            }
        })
        { IsBackground = true, Name = "UiHangDetector" };
        t.Start();
    }
}
