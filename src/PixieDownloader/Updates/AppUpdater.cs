using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PixieDownloader.Updates;

/// <summary>Which of the two release zips this exe came from — the one an update must download.</summary>
public enum AppFlavor
{
    /// <summary><c>PixieDownloader-vX.Y.Z-win-x64.zip</c>: ~1 MB, runs on the installed .NET 10 Desktop Runtime.</summary>
    FrameworkDependent,

    /// <summary><c>PixieDownloader-vX.Y.Z-win-x64-portable.zip</c>: the runtime is inside the exe.</summary>
    Portable,
}

/// <summary>What the header shows about the app's own update.</summary>
public enum AppUpdateState
{
    /// <summary>Nothing newer (or not checked, or not a published exe).</summary>
    None,
    /// <summary>A newer release exists: "Atualizar app".</summary>
    Available,
    /// <summary>Downloading, verifying, self-testing.</summary>
    Downloading,
    /// <summary>Staged in <c>.~update\</c>: "Reiniciar", or it goes in when the app closes.</summary>
    Ready,
}

/// <summary>A newer release that fits this exe: its version, the zip of this flavor and that zip's SHA-256.</summary>
/// <param name="SdkVersion">The plugin API it carries (from the <c>.nupkg</c>'s name), when the release lists one.</param>
public sealed record AppRelease(string Version, string Asset, string Sha256, string? SdkVersion);

/// <summary>Something that makes an update impossible, said in words for the status line.</summary>
public sealed class AppUpdateException(string message) : Exception(message);

/// <summary>
/// The app updating itself from its GitHub Releases, with no installer and no second exe. <see cref="CheckAsync"/>
/// reads <c>releases/latest/download/SHA256SUMS.txt</c> — one small file that names the newest zips and their hashes,
/// no GitHub API and no rate limit, the way the plugin store reads <c>plugins.json</c>. <see cref="DownloadAsync"/>
/// fetches this flavor's zip from <c>releases/download/vX.Y.Z/</c> into <c>.~update\</c> next to the exe, checks the
/// hash, unpacks, checks the new exe's own version and runs it once with <c>--self-test</c> (it must start and exit
/// with 0) — so a broken or wrong download never replaces anything. <see cref="Apply"/> runs at the app's exit (App.OnExit):
/// Windows won't overwrite a running exe but will rename it, so the current one becomes <c>PixieDownloader.exe.old</c>
/// and the new one takes its name; the next start deletes the <c>.old</c> (<see cref="CleanUp"/>). Everything the user
/// owns lives beside the exe and is not in the zip (settings, data, plugins, tools, local), so nothing else moves.
/// </summary>
public sealed class AppUpdater : IDisposable
{
    public const string DefaultReleasesUrl = AppInfo.RepositoryUrl + "/releases";

    /// <summary><c>.~update\</c> next to the exe: the download and the unpacked release, until <see cref="Apply"/> (or the next start).</summary>
    public const string StagingFolderName = ".~update";

    /// <summary>Suffix of the exe the last update replaced; deleted by the next start.</summary>
    public const string OldSuffix = ".old";

    /// <summary><c>--self-test</c>: start, prove the runtime loads, exit 0 — before the window, the mutex, anything on disk.</summary>
    public const string SelfTestArg = "--self-test";

    /// <summary><c>--after-update &lt;pid&gt;</c>: the restart after an update waits for the old process to be gone first.</summary>
    public const string AfterUpdateArg = "--after-update";

    private const string SumsFile = "SHA256SUMS.txt";
    private const string ExeInZip = "PixieDownloader.exe";
    private static readonly TimeSpan SelfTestTimeout = TimeSpan.FromSeconds(30);

    private static readonly Regex AppAsset = new(@"^PixieDownloader-v(\d+\.\d+\.\d+)-win-x64(-portable)?\.zip$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SdkAsset = new(@"^PixieDownloader\.Sdk\.(\d+\.\d+\.\d+)\.nupkg$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Sha256Hex = new("^[0-9a-fA-F]{64}$", RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly Func<string, string?> _readVersion;
    private readonly Func<string, CancellationToken, Task<bool>> _selfTest;

    /// <param name="releasesUrl">The <c>…/releases</c> page of the repository (or a stand-in with the same layout).</param>
    /// <param name="exePath">The running exe — what <see cref="Apply"/> replaces.</param>
    /// <param name="handler">The tests hand in one that serves files from memory; the app leaves it null.</param>
    /// <param name="readVersion">The product version of an exe on disk; the tests fake it, the app reads the file.</param>
    /// <param name="selfTest">Runs a downloaded exe with <see cref="SelfTestArg"/>; true = it started and exited with 0.</param>
    public AppUpdater(Uri releasesUrl, string exePath, string currentVersion, AppFlavor flavor, string userAgent,
                      HttpMessageHandler? handler = null, Func<string, string?>? readVersion = null,
                      Func<string, CancellationToken, Task<bool>>? selfTest = null)
    {
        ReleasesUrl = new Uri(releasesUrl.AbsoluteUri.TrimEnd('/') + "/");
        ExePath = exePath;
        CurrentVersion = currentVersion;
        Flavor = flavor;
        _readVersion = readVersion ?? ReadProductVersion;
        _selfTest = selfTest ?? RunSelfTestAsync;
        _http = new HttpClient(handler ?? new HttpClientHandler(), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(60) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
    }

    public Uri ReleasesUrl { get; }
    public string ExePath { get; }
    public string CurrentVersion { get; }
    public AppFlavor Flavor { get; }

    /// <summary>The unpacked, verified release waiting for the app to exit, or null.</summary>
    public string? StagedFolder { get; private set; }

    /// <summary>The version in <see cref="StagedFolder"/>.</summary>
    public string? StagedVersion { get; private set; }

    /// <summary>Set by "Reiniciar": the exit that applies the update also starts the new exe.</summary>
    public bool RestartAfterExit { get; set; }

    private string StagingFolder => Path.Combine(Path.GetDirectoryName(ExePath)!, StagingFolderName);

    /// <summary>The app's default, or what <c>Settings.Updates.ReleasesUrl</c> says when it is an http(s) URL.</summary>
    public static Uri ResolveReleasesUrl(string? configured) =>
        Uri.TryCreate(configured?.Trim(), UriKind.Absolute, out var custom) && custom.Scheme is "http" or "https"
            ? custom
            : new Uri(DefaultReleasesUrl);

    /// <summary>
    /// What this process is: null when it isn't a published exe at all (<c>dotnet run</c>, the tests — there is no single
    /// file to replace, so no updater), otherwise which zip it came from. A single-file app's own assembly has no file of
    /// its own; the portable one carries the runtime inside too, so even CoreLib has none, while the framework-dependent
    /// one loads CoreLib from the shared .NET install.
    /// </summary>
    public static AppFlavor? CurrentFlavor()
    {
#pragma warning disable IL3000 // Location is empty inside a single-file bundle — that is exactly what is being asked here
        if (!string.IsNullOrEmpty(typeof(AppUpdater).Assembly.Location))
            return null;
        return string.IsNullOrEmpty(typeof(object).Assembly.Location) ? AppFlavor.Portable : AppFlavor.FrameworkDependent;
#pragma warning restore IL3000
    }

    // ───── Check ─────

    /// <summary>The newest release when it is newer than this exe and has this flavor's zip; null when there's nothing to do.</summary>
    public async Task<AppRelease?> CheckAsync(CancellationToken ct)
    {
        using var response = await _http.GetAsync(new Uri(ReleasesUrl, "latest/download/" + SumsFile), ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new AppUpdateException("a última release não tem SHA256SUMS.txt");
        response.EnsureSuccessStatusCode();
        var sums = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var release = PickRelease(sums, Flavor);
        return release is not null && IsNewer(release.Version, CurrentVersion) ? release : null;
    }

    /// <summary>This flavor's zip in a <c>SHA256SUMS.txt</c> (<c>&lt;hash&gt;  &lt;file&gt;</c> per line), or null.</summary>
    internal static AppRelease? PickRelease(string sums, AppFlavor flavor)
    {
        AppRelease? found = null;
        string? sdk = null;
        foreach (var raw in sums.Split('\n'))
        {
            var parts = raw.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !Sha256Hex.IsMatch(parts[0]))
                continue;
            var name = parts[1].TrimStart('*').Trim();   // sha256sum marks binary mode with a '*'
            if (SdkAsset.Match(name) is { Success: true } s)
                sdk = s.Groups[1].Value;
            if (AppAsset.Match(name) is { Success: true } m && m.Groups[2].Success == (flavor == AppFlavor.Portable))
                found = new AppRelease(m.Groups[1].Value, name, parts[0].ToLowerInvariant(), null);
        }
        return found is null ? null : found with { SdkVersion = sdk };
    }

    /// <summary>Numbers only: "1.10.0" is newer than "1.9.0". Anything unreadable is never newer.</summary>
    internal static bool IsNewer(string candidate, string current)
        => Version.TryParse(candidate, out var c) && Version.TryParse(current.Split('+')[0], out var cur) && c > cur;

    /// <summary>Where the release's page is — the fallback when the update can't be done in place.</summary>
    public Uri ReleasePage(string version) => new(ReleasesUrl, "tag/v" + version);

    // ───── Download ─────

    /// <summary>
    /// Downloads, verifies and unpacks <paramref name="release"/> into <c>.~update\</c>, and runs the new exe's self-test.
    /// On success it is <see cref="StagedFolder"/>, applied when the app exits; on any failure nothing is left staged
    /// and the exception says why (<see cref="AppUpdateException"/>, or the network's own).
    /// </summary>
    public async Task DownloadAsync(AppRelease release, IProgress<double>? progress, CancellationToken ct)
    {
        StagedFolder = null;
        StagedVersion = null;
        var staging = StagingFolder;
        try
        {
            DeleteQuietly(staging);
            var info = Directory.CreateDirectory(staging);
            info.Attributes |= FileAttributes.Hidden;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AppUpdateException($"sem permissão pra escrever na pasta do app ({Path.GetDirectoryName(ExePath)}) — baixe pela página da release");
        }

        try
        {
            var zip = Path.Combine(staging, release.Asset);
            await DownloadFileAsync(new Uri(ReleasesUrl, $"download/v{release.Version}/{release.Asset}"), zip, progress, ct).ConfigureAwait(false);

            var hash = await Sha256Async(zip, ct).ConfigureAwait(false);
            if (!hash.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new AppUpdateException($"o arquivo baixado não bate com o SHA256SUMS.txt ({hash[..12]}… em vez de {release.Sha256[..12]}…)");

            var unpacked = Path.Combine(staging, "unpacked");
            ZipFile.ExtractToDirectory(zip, unpacked);   // refuses entries that would land outside the folder
            File.Delete(zip);
            var folder = Path.Combine(unpacked, "PixieDownloader");
            var exe = Path.Combine(folder, ExeInZip);
            if (!File.Exists(exe))
                throw new AppUpdateException("o zip da release não tem PixieDownloader\\PixieDownloader.exe");

            var version = _readVersion(exe);
            if (!string.Equals(version, release.Version, StringComparison.Ordinal))
                throw new AppUpdateException($"o exe baixado diz ser a versão {version ?? "?"}, não a {release.Version}");

            if (!await _selfTest(exe, ct).ConfigureAwait(false))
                throw new AppUpdateException($"a v{release.Version} não abriu neste computador (teste de inicialização falhou) — nada foi trocado");

            StagedFolder = folder;
            StagedVersion = release.Version;
        }
        catch
        {
            DeleteQuietly(staging);
            throw;
        }
    }

    private async Task DownloadFileAsync(Uri url, string destination, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new AppUpdateException($"a release não tem o arquivo {Path.GetFileName(url.LocalPath)}");
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long done = 0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            done += read;
            if (total is > 0)
                progress?.Report(done * 100.0 / total.Value);
        }
        progress?.Report(100);
    }

    private static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
    }

    /// <summary>"1.9.0" from the exe's version resource ("1.9.0+commit" → "1.9.0"); null when it has none.</summary>
    internal static string? ReadProductVersion(string exe)
        => FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0].Trim();

    // The downloaded exe, started once with --self-test from its staging folder: it returns before the mutex, the
    // window or any file, so it can't disturb the running app. DOTNET_DISABLE_GUI_ERRORS keeps a missing-runtime
    // error (a future build needing a newer .NET) from popping a dialog: the exit code says it anyway.
    internal static async Task<bool> RunSelfTestAsync(string exe, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        psi.ArgumentList.Add(SelfTestArg);
        psi.Environment["DOTNET_DISABLE_GUI_ERRORS"] = "1";
        using var process = Process.Start(psi);
        if (process is null)
            return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SelfTestTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    // ───── Apply (at exit) and clean up (at start) ─────

    /// <summary>
    /// Puts the staged release in place: the running exe is renamed to <c>.old</c> (allowed while it runs; overwriting
    /// is not) and the new one takes its path; LICENSE and LEIA-ME.txt are copied over. If the new exe can't be moved in,
    /// the old one is renamed back — the app is never left without an exe. Called by App.OnExit.
    /// </summary>
    public void Apply()
    {
        if (StagedFolder is not { } folder)
            return;
        var newExe = Path.Combine(folder, ExeInZip);
        var old = ExePath + OldSuffix;
        if (File.Exists(old))
            File.Delete(old);   // a leftover the last start couldn't delete; it isn't running now
        File.Move(ExePath, old);
        try
        {
            File.Move(newExe, ExePath);
        }
        catch
        {
            File.Move(old, ExePath);
            throw;
        }

        var dir = Path.GetDirectoryName(ExePath)!;
        foreach (var file in Directory.GetFiles(folder))
            try { File.Copy(file, Path.Combine(dir, Path.GetFileName(file)), overwrite: true); } catch (IOException) { /* a text file; not worth failing for */ }
        StagedFolder = null;
    }

    /// <summary>At start: deletes what the last update left — the <c>.old</c> exe and <c>.~update\</c>. Best effort.</summary>
    public static void CleanUp(string exePath)
    {
        try
        {
            if (File.Exists(exePath + OldSuffix))
                File.Delete(exePath + OldSuffix);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still mapped by the old process that hasn't quite gone; the next start tries again.
        }
        DeleteQuietly(Path.Combine(Path.GetDirectoryName(exePath)!, StagingFolderName));
    }

    /// <summary>The pid after <see cref="AfterUpdateArg"/>, when the app was started by an update's restart.</summary>
    public static int? AfterUpdatePid(IReadOnlyList<string> args)
    {
        for (int i = 0; i + 1 < args.Count; i++)
            if (string.Equals(args[i], AfterUpdateArg, StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out var pid))
                return pid;
        return null;
    }

    /// <summary>Waits (up to <paramref name="timeout"/>) for the process that restarted us to be gone — its mutex and its exe with it.</summary>
    public static void WaitForExit(int pid, TimeSpan timeout)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.WaitForExit(timeout);
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
    }

    private static void DeleteQuietly(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the next start's CleanUp.
        }
    }

    public void Dispose() => _http.Dispose();
}
