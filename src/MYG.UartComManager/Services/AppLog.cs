
namespace MYG.UartComManager.Services;

public enum LogLevel { Info, Success, Warn, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message)
{
    public string TimeText => Time.ToString("HH:mm:ss");
}

/// <summary>Arayüzdeki günlük + %AppData%\MYG TECH\UartComManager\app.log (son ~1 MB).</summary>
public sealed class AppLog
{
    private readonly object _gate = new();
    private readonly string _file = Path.Combine(AppPaths.DataFolder, "app.log");

    public event Action<LogEntry>? Written;

    public AppLog()
    {
        try
        {
            if (File.Exists(_file) && new FileInfo(_file).Length > 1_000_000)
            {
                File.Move(_file, _file + ".old", overwrite: true);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Info(string m) => Write(LogLevel.Info, m);
    public void Success(string m) => Write(LogLevel.Success, m);
    public void Warn(string m) => Write(LogLevel.Warn, m);
    public void Error(string m) => Write(LogLevel.Error, m);

    public void Write(LogLevel level, string message)
    {
        var e = new LogEntry(DateTime.Now, level, message);
        lock (_gate)
        {
            try
            {
                File.AppendAllText(_file, $"{e.Time:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        Written?.Invoke(e);
    }
}

public static class AppPaths
{
    /// <summary>
    /// Ayar ve günlük klasörü. %LocalAppData%\MYG.UartComManager kullanılmaz: orası Velopack kurulum klasörü,
    /// güncelleme/kaldırmada değişir.
    /// </summary>
    public static string DataFolder { get; } = CreateDataFolder();

    private static string CreateDataFolder()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MYG TECH", "UartComManager");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
