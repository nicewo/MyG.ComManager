using System.Net.Http;
using Velopack;
using Velopack.Sources;

namespace MYG.UartComManager.Services;

/// <summary>
/// GitHub Releases üzerinden otomatik güncelleme (Velopack). İnternet yoksa ya da program kurulum dışı
/// (Visual Studio / dotnet run) çalışıyorsa sessizce hiçbir şey yapmaz.
/// </summary>
public sealed class UpdateService(AppLog log)
{
    public const string RepositoryUrl = "https://github.com/nicewo/UartComManager";

    private readonly UpdateManager _manager = new(new GithubSource(RepositoryUrl, accessToken: null, prerelease: false));
    private UpdateInfo? _pending;

    public bool IsInstalled => _manager.IsInstalled;

    public string CurrentVersion =>
        _manager.CurrentVersion?.ToString() ?? typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "?";

    public string? PendingVersion => _pending?.TargetFullRelease.Version.ToString();

    /// <summary>Yeni sürüm varsa arka planda indirir. İndirildiyse true.</summary>
    public async Task<bool> CheckAndDownloadAsync(bool manual)
    {
        if (!IsInstalled)
        {
            if (manual) log.Warn("Güncelleme denetlenmedi: program kurulum dışı (geliştirme derlemesi) çalışıyor.");
            return false;
        }
        try
        {
            var info = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
            if (info is null)
            {
                if (manual) log.Success($"Güncel sürüm kullanılıyor (v{CurrentVersion}).");
                return false;
            }
            log.Info($"Yeni sürüm bulundu: v{info.TargetFullRelease.Version}, indiriliyor...");
            await _manager.DownloadUpdatesAsync(info).ConfigureAwait(false);
            _pending = info;
            log.Success($"v{PendingVersion} indirildi. Yeniden başlatınca kurulur (ya da program kapanınca).");
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            // İnternet yok / GitHub'a ulaşılamıyor: sonraki açılışta tekrar denenir
            if (manual) log.Warn($"Güncelleme denetlenemedi (internet yok olabilir): {ex.Message}");
            return false;
        }
        catch (Exception ex)
        {
            log.Error($"Güncelleme hatası: {ex.Message}");
            return false;
        }
    }

    public void ApplyAndRestart()
    {
        if (_pending is not null)
        {
            _manager.ApplyUpdatesAndRestart(_pending);
        }
    }

    /// <summary>Program kapanınca indirilen sürümü sessizce kurar (yeniden başlatmadan).</summary>
    public void ApplyOnExit()
    {
        if (_pending is not null)
        {
            _manager.WaitExitThenApplyUpdates(_pending, silent: true, restart: false);
        }
    }
}
