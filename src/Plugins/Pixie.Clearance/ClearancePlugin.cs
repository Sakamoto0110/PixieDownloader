using System.IO;
using System.Windows;
using Pixie.Clearance.Cookies;
using Pixie.Clearance.Detection;
using Pixie.Clearance.Verification;
using PixieDownloader.Sdk;
using YtDlpCore;

namespace Pixie.Clearance;

/// <summary>
/// The entry class. Listens to the two failures the host reports (API 1.2), and when one reads like "the site wants a
/// browser" (<see cref="CookieErrorDetector"/>), opens <see cref="VerifyWindow"/> — at most one at a time, never again
/// for a site the user said "Agora não" to (<see cref="PromptGate"/>). A capture becomes local\cookies.txt, the
/// window's User-Agent and Chrome impersonation in the advanced options (<see cref="IPluginHost.SetNetwork"/>), and a
/// retry of what failed on that site (<see cref="IPluginHost.RetryFailed"/>). No tab: there's nothing to show until
/// something fails.
/// </summary>
public sealed class ClearancePlugin : IPixiePlugin
{
    // WebView2 is Chromium (Edge): yt-dlp's newest Chrome target is the closest TLS fingerprint it has — its Edge
    // targets are years old.
    private const string Impersonate = "chrome";

    private readonly PromptGate _gate = new();
    private readonly LocalPaths _paths;
    private IPluginHost _host = null!;
    private VerifyWindow? _window;

    public ClearancePlugin() : this(LocalPaths.Default) { }

    internal ClearancePlugin(LocalPaths paths) => _paths = paths;

    public void Configure(IPluginHost host)
    {
        _host = host;
        host.AnalysisFailed += (_, e) => Offer(e.Url, e.Message);
        host.DownloadFailed += (_, e) => Offer(e.Request.Url, e.Result.ErrorMessage);
        // Disabled or the app closing: the window goes with it (on the UI thread, where it lives).
        host.ShutdownToken.Register(() => Application.Current?.Dispatcher.BeginInvoke(() => _window?.Close()));
    }

    private void Offer(string url, string? message)
    {
        if (CookieErrorDetector.Classify(message) is not { } error || SiteKey.Of(url) is not { } site)
            return;
        if (!_gate.TryOpen(site))
            return;

        _host.Log(LogLevel.Info, $"{site}: {error.Summary} — perguntando se quer verificar no site");
        var window = new VerifyWindow(url, site, error, _gate.CapturedRecently(site, DateTime.UtcNow), _paths,
                                      message => _host.Log(LogLevel.Warning, message));
        if (Application.Current?.MainWindow is { IsLoaded: true } main)
            window.Owner = main;
        window.Captured += (_, session) => OnCaptured(url, site, session);
        window.Closed += (_, _) =>
        {
            _gate.Close(site, window.Muted);
            if (ReferenceEquals(_window, window))
                _window = null;
        };
        _window = window;
        window.Show();
    }

    private void OnCaptured(string url, string site, CapturedSession session)
    {
        try
        {
            var file = _paths.CookiesFile;
            var existing = NetscapeCookieFile.Read(file);
            // The first capture with another cookies file in the options (an export from the user's own browser):
            // what it had comes along, so pointing the options at local\cookies.txt loses nothing.
            var current = _host.Network;
            if (current.CookiesFile is { } other && !SamePath(other, file) && File.Exists(other))
                existing = NetscapeCookieFile.Merge(NetscapeCookieFile.Read(other), existing);
            NetscapeCookieFile.Write(file, NetscapeCookieFile.Merge(existing, session.Cookies));

            _host.SetNetwork(new NetworkOptions(file, session.UserAgent, Impersonate));
            _gate.RecordCapture(site, DateTime.UtcNow);
            var retried = _host.RetryFailed(url);
            _host.Log(LogLevel.Info, $"{site}: {session.Cookies.Count} cookies em local\\cookies.txt; {retried} item(ns) tentando de novo");
        }
        catch (Exception ex)
        {
            _host.Log(LogLevel.Error, $"não deu pra guardar os cookies de {site}: {ex.Message}", ex);
        }
    }

    private static bool SamePath(string a, string b)
        => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
