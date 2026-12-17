using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using PixieDownloader.Plugins;
using PixieDownloader.Updates;
using PixieDownloader.ViewModels;
using YtDlpCore;

namespace PixieDownloader;

public partial class App : Application
{
    private const string MutexName = "PixieDownloader.SingleInstance.v1";
    private const string ActivateEventName = "PixieDownloader.Activate.v1";

    private Mutex? _mutex;
    private EventWaitHandle? _activateEvent;

    // Composition root: services are created by hand (no DI container) and owned by App.
    private SessionLogger? _logger;
    private SettingsService? _settings;
    private YtDlpService? _ytDlpService;
    private PluginCatalog? _plugins;
    private PluginStore? _store;
    private AppUpdater? _updater;
    private FfmpegUpdateChecker? _ffmpegUpdates;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // ───── An update's downloaded exe proving it starts (AppUpdater): before the mutex, the window, any file ─────
        if (e.Args.Contains(AppUpdater.SelfTestArg, StringComparer.OrdinalIgnoreCase))
        {
            Shutdown(0);
            return;
        }

        // ───── The restart after an update: the old process still holds the mutex until it is gone ─────
        var afterUpdate = AppUpdater.AfterUpdatePid(e.Args);
        if (afterUpdate is { } oldPid)
            AppUpdater.WaitForExit(oldPid, TimeSpan.FromSeconds(20));

        // ───── Single instance (optional): focus the running window instead of opening a 2nd ─────
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool isFirstInstance);
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        if (!isFirstInstance)
        {
            _activateEvent.Set();
            Shutdown();
            return;
        }
        StartActivationListener();

        // A published exe updates itself; `dotnet run` and the tests have no single file to replace (flavor null).
        var flavor = AppUpdater.CurrentFlavor();
        var exePath = Environment.ProcessPath;
        if (flavor is not null && exePath is not null)
        {
            AppUpdater.CleanUp(exePath);   // the .old exe and .~update\ the last update left
            InstallRegistration.Sync(exePath, AppInfo.Version);   // installed with the Setup: Windows shows the version that runs
        }

        // ───── Composition root: wire the object graph by hand (no DI container) ─────
        _logger = new SessionLogger();
        _settings = new SettingsService(log: _logger.Log);

        // Load settings synchronously before constructing the VM — it copies some settings
        // (e.g. TreatAsPlaylist) into plain fields at construction time, so loading late would
        // leave those fields stuck on AppSettings' hardcoded defaults instead of the saved values.
        _settings.LoadAsync().GetAwaiter().GetResult();

        _ytDlpService = new YtDlpService(_logger, appVersion: AppInfo.Version);
        // Cookies, User-Agent and impersonation go on every yt-dlp call — the analysis and the plugins' included —
        // so they live on the service and follow the settings from here.
        var service = _ytDlpService;
        var advanced = _settings.Current.Advanced;
        service.Network = advanced.ToNetworkOptions();
        advanced.PropertyChanged += (_, _) => service.Network = advanced.ToNetworkOptions();
        var pluginsDirectory = Path.Combine(AppContext.BaseDirectory, "plugins");
        _plugins = new PluginCatalog(
            pluginsDirectory,
            dataDirectory: Path.Combine(AppContext.BaseDirectory, "data"),
            _ytDlpService, _settings.Current.Plugins, _logger);
        // The official plugins come from the latest GitHub Release (or wherever settings point); same UA as the service.
        _store = new PluginStore(PluginStore.ResolveCatalogUrl(_settings.Current.Plugins.CatalogUrl), pluginsDirectory, $"PixieDownloader/{AppInfo.Version}");
        if (flavor is { } f && exePath is not null)
            _updater = new AppUpdater(AppUpdater.ResolveReleasesUrl(_settings.Current.Updates.ReleasesUrl), exePath, AppInfo.Version, f, $"PixieDownloader/{AppInfo.Version}");
        _ffmpegUpdates = new FfmpegUpdateChecker(_ytDlpService.ToolsDirectory, $"PixieDownloader/{AppInfo.Version}");
        var viewModel = new MainViewModel(_ytDlpService, _settings, _logger, _plugins, _store, _ffmpegUpdates, _updater)
        {
            JustUpdated = afterUpdate is not null,
        };
        // What plugins may ask of the app (API 1.2: the network options, "tentar de novo") goes through the view model.
        _plugins.App = viewModel;

        // Plugins get their Configure here, on the UI thread, before the window exists; the window then
        // builds a tab for each one that has a UI. The VM is already listening, so their log lines land in the Logs tab.
        _plugins.Initialize();

        var window = new MainWindow(viewModel);
        MainWindow = window;
        window.Show();
    }

    private void StartActivationListener()
    {
        var thread = new Thread(() =>
        {
            while (_activateEvent!.WaitOne())
            {
                Dispatcher.Invoke(() =>
                {
                    if (MainWindow is { } w)
                    {
                        if (w.WindowState == WindowState.Minimized)
                            w.WindowState = WindowState.Normal;
                        w.Activate();
                        w.Topmost = true;
                        w.Topmost = false;
                    }
                });
            }
        })
        {
            IsBackground = true,
            Name = "SingleInstanceActivationListener"
        };
        thread.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // A downloaded update goes in now, while nothing else runs: rename this exe to .old, move the new one in.
        var restart = ApplyStagedUpdate();

        // Dispose in reverse dependency order; the logger flushes its JSON last.
        _plugins?.ShutdownAll();
        _store?.Dispose();
        _updater?.Dispose();
        _ffmpegUpdates?.Dispose();
        _settings?.Dispose();
        _ytDlpService?.Dispose();
        _logger?.Dispose();
        _activateEvent?.Dispose();
        _mutex?.Dispose();

        // "Reiniciar": the new exe waits for this process to be gone (its mutex with it) before it starts for real.
        if (restart && _updater is not null)
        {
            try
            {
                var psi = new ProcessStartInfo(_updater.ExePath)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(_updater.ExePath)!,
                };
                psi.ArgumentList.Add(AppUpdater.AfterUpdateArg);
                psi.ArgumentList.Add(Environment.ProcessId.ToString());
                Process.Start(psi);
            }
            catch
            {
                // The update is in place either way; the user opens it by hand.
            }
        }
        base.OnExit(e);
    }

    /// <summary>Applies the staged update, if any. True when the app should start again right after (the "Reiniciar" button).</summary>
    private bool ApplyStagedUpdate()
    {
        if (_updater?.StagedFolder is null)
            return false;
        var version = _updater.StagedVersion;
        try
        {
            _updater.Apply();
            _logger?.Log(LogEntry.Now(LogLevel.Info, "Update", $"v{version} no lugar; o app abre nela daqui em diante"));
            return _updater.RestartAfterExit;
        }
        catch (Exception ex)
        {
            _logger?.Log(LogEntry.Now(LogLevel.Error, "Update", $"não deu pra trocar o exe pela v{version}: {ex.Message}", ex: ex));
            return false;
        }
    }
}
