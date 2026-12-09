using YtDlpCore;

namespace PixieDownloader.Plugins;

/// <summary>
/// What a plugin may ask of the app itself since API 1.2 — the settings and the queue live in the view model, not
/// in the catalog, so the catalog only forwards. The composition root sets <see cref="PluginCatalog.App"/> before
/// <see cref="PluginCatalog.Initialize"/>; every member is called on the UI thread (<see cref="PluginHost"/> makes sure).
/// </summary>
public interface IPluginAppBridge
{
    /// <summary>The cookies file, User-Agent and impersonation the advanced options hold.</summary>
    NetworkOptions Network { get; }

    /// <summary>Writes them into the advanced options (shown and saved); the service follows the settings.</summary>
    void SetNetwork(NetworkOptions options);

    /// <summary>"Tentar de novo" on everything that failed on that URL's site — the analysis and the queue. Returns how many restarted.</summary>
    int RetryFailed(string url);
}
