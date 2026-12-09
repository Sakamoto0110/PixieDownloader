using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using PixieDownloader;
using PixieDownloader.Updates;

namespace PluginHost.Tests;

/// <summary>
/// The app's self-update against a "release" served from memory (the paths GitHub uses: <c>releases/latest/download/</c>
/// and <c>releases/download/vX.Y.Z/</c>), on a temporary folder standing in for the app's: what it picks, what it
/// refuses before touching anything, the swap at exit and the clean-up at start. The new exe's version and its
/// self-test are faked here, except in the two tests that run the real PixieDownloader.exe of this build.
/// </summary>
public sealed class AppUpdaterTests : IDisposable
{
    private const string Base = "https://example.test/owner/repo/releases";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "pixie-update-tests", Guid.NewGuid().ToString("N"));
    private readonly MemoryHandler _http = new();

    public AppUpdaterTests()
    {
        Directory.CreateDirectory(AppDir);
        File.WriteAllText(ExePath, "old exe");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string AppDir => Path.Combine(_root, "app");
    private string ExePath => Path.Combine(AppDir, "PixieDownloader.exe");

    // ───── Picking the release ─────

    private static string Sums(string version, string sdk = "1.2.0") => $"""
        {new string('a', 64)}  PixieDownloader-v{version}-win-x64.zip
        {new string('b', 64)}  PixieDownloader-v{version}-win-x64-portable.zip
        {new string('c', 64)}  PixieDownloader.Sdk.{sdk}.nupkg
        """;

    [Fact]
    public void Each_flavor_picks_its_own_zip_and_the_sdk_comes_along()
    {
        var normal = AppUpdater.PickRelease(Sums("1.10.0"), AppFlavor.FrameworkDependent);
        var portable = AppUpdater.PickRelease(Sums("1.10.0"), AppFlavor.Portable);

        Assert.Equal(new AppRelease("1.10.0", "PixieDownloader-v1.10.0-win-x64.zip", new string('a', 64), "1.2.0"), normal);
        Assert.Equal(new AppRelease("1.10.0", "PixieDownloader-v1.10.0-win-x64-portable.zip", new string('b', 64), "1.2.0"), portable);
    }

    [Fact]
    public void Sha256sum_binary_markers_crlf_and_junk_lines_are_fine()
    {
        var sums = $"# comment\r\n\r\nnot a hash  PixieDownloader-v2.0.0-win-x64.zip\r\n{new string('D', 64)} *PixieDownloader-v1.10.0-win-x64.zip\r\n";

        var release = AppUpdater.PickRelease(sums, AppFlavor.FrameworkDependent);

        Assert.Equal("1.10.0", release!.Version);
        Assert.Equal(new string('d', 64), release.Sha256);   // lower-cased
        Assert.Null(release.SdkVersion);
        Assert.Null(AppUpdater.PickRelease(sums, AppFlavor.Portable));   // no portable zip listed
    }

    [Theory]
    [InlineData("1.10.0", "1.9.0", true)]     // numbers, not text
    [InlineData("2.0.0", "1.9.0+42881a2", true)]
    [InlineData("1.9.0", "1.9.0", false)]
    [InlineData("1.8.0", "1.9.0", false)]
    [InlineData("x", "1.9.0", false)]
    public void Newer_compares_the_numbers(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, AppUpdater.IsNewer(candidate, current));
    }

    [Fact]
    public async Task Check_reads_the_latest_sums_and_says_nothing_when_this_is_the_newest()
    {
        _http.Serve("/owner/repo/releases/latest/download/SHA256SUMS.txt", Sums("1.10.0"));

        var newer = await Updater("1.9.0").CheckAsync(CancellationToken.None);
        var same = await Updater("1.10.0").CheckAsync(CancellationToken.None);

        Assert.Equal("1.10.0", newer!.Version);
        Assert.Null(same);
        Assert.All(_http.Requested, path => Assert.Equal("/owner/repo/releases/latest/download/SHA256SUMS.txt", path));
    }

    [Fact]
    public async Task A_release_without_sums_is_said_in_words()
    {
        var ex = await Assert.ThrowsAsync<AppUpdateException>(() => Updater("1.9.0").CheckAsync(CancellationToken.None));
        Assert.Contains("SHA256SUMS", ex.Message);
    }

    // ───── Download: everything is checked before anything is staged ─────

    [Fact]
    public async Task Download_verifies_unpacks_and_stages_the_release()
    {
        var release = Publish("1.10.0");
        var progress = new List<double>();
        var updater = Updater("1.9.0");

        await updater.DownloadAsync(release, new Recorder(progress), CancellationToken.None);

        Assert.Equal("1.10.0", updater.StagedVersion);
        Assert.Equal(Path.Combine(AppDir, ".~update", "unpacked", "PixieDownloader"), updater.StagedFolder);
        Assert.Equal("new exe 1.10.0", File.ReadAllText(Path.Combine(updater.StagedFolder!, "PixieDownloader.exe")));
        Assert.Contains("/owner/repo/releases/download/v1.10.0/PixieDownloader-v1.10.0-win-x64.zip", _http.Requested);
        Assert.Equal(100, progress[^1]);
        Assert.True(new DirectoryInfo(Path.Combine(AppDir, ".~update")).Attributes.HasFlag(FileAttributes.Hidden));
        Assert.Equal("old exe", File.ReadAllText(ExePath));   // nothing replaced until the app exits
    }

    [Fact]
    public async Task A_zip_that_does_not_match_its_hash_is_refused_and_nothing_stays()
    {
        var release = Publish("1.10.0") with { Sha256 = new string('0', 64) };
        var updater = Updater("1.9.0");

        var ex = await Assert.ThrowsAsync<AppUpdateException>(() => updater.DownloadAsync(release, null, CancellationToken.None));

        Assert.Contains("não bate", ex.Message);
        AssertNothingStaged(updater);
    }

    [Fact]
    public async Task An_exe_that_says_another_version_is_refused()
    {
        var release = Publish("1.10.0");
        var updater = Updater("1.9.0", readVersion: _ => "1.9.0");

        var ex = await Assert.ThrowsAsync<AppUpdateException>(() => updater.DownloadAsync(release, null, CancellationToken.None));

        Assert.Contains("1.9.0", ex.Message);
        AssertNothingStaged(updater);
    }

    [Fact]
    public async Task An_exe_that_fails_its_self_test_is_refused()
    {
        var release = Publish("1.10.0");
        string? tested = null;
        var updater = Updater("1.9.0", selfTest: (exe, _) => { tested = exe; return Task.FromResult(false); });

        var ex = await Assert.ThrowsAsync<AppUpdateException>(() => updater.DownloadAsync(release, null, CancellationToken.None));

        Assert.Contains("não abriu", ex.Message);
        Assert.EndsWith(Path.Combine("unpacked", "PixieDownloader", "PixieDownloader.exe"), tested);   // the downloaded one, not the running one
        AssertNothingStaged(updater);
    }

    [Fact]
    public async Task A_zip_without_the_exe_is_refused()
    {
        var release = Publish("1.10.0", withExe: false);
        var updater = Updater("1.9.0");

        await Assert.ThrowsAsync<AppUpdateException>(() => updater.DownloadAsync(release, null, CancellationToken.None));

        AssertNothingStaged(updater);
    }

    // ───── Apply at exit, clean up at start ─────

    [Fact]
    public async Task Apply_renames_the_running_exe_and_moves_the_new_one_in_then_the_next_start_cleans_up()
    {
        var updater = Updater("1.9.0");
        await updater.DownloadAsync(Publish("1.10.0"), null, CancellationToken.None);

        updater.Apply();

        Assert.Equal("new exe 1.10.0", File.ReadAllText(ExePath));
        Assert.Equal("old exe", File.ReadAllText(ExePath + ".old"));
        Assert.Equal("license 1.10.0", File.ReadAllText(Path.Combine(AppDir, "LICENSE")));
        Assert.Null(updater.StagedFolder);

        AppUpdater.CleanUp(ExePath);

        Assert.False(File.Exists(ExePath + ".old"));
        Assert.False(Directory.Exists(Path.Combine(AppDir, ".~update")));
        Assert.Equal("new exe 1.10.0", File.ReadAllText(ExePath));
    }

    [Fact]
    public async Task When_the_new_exe_cannot_move_in_the_old_one_is_put_back()
    {
        var updater = Updater("1.9.0");
        await updater.DownloadAsync(Publish("1.10.0"), null, CancellationToken.None);
        File.Delete(Path.Combine(updater.StagedFolder!, "PixieDownloader.exe"));   // gone from under it (an antivirus, say)

        Assert.ThrowsAny<IOException>(updater.Apply);

        Assert.Equal("old exe", File.ReadAllText(ExePath));   // never left without an exe
        Assert.False(File.Exists(ExePath + ".old"));
    }

    [Fact]
    public void Nothing_staged_means_Apply_does_nothing()
    {
        Updater("1.9.0").Apply();

        Assert.Equal("old exe", File.ReadAllText(ExePath));
        Assert.False(File.Exists(ExePath + ".old"));
    }

    [Theory]
    [InlineData(new[] { "--after-update", "4242" }, 4242)]
    [InlineData(new[] { "x", "--AFTER-UPDATE", "7" }, 7)]
    [InlineData(new[] { "--after-update" }, null)]
    [InlineData(new[] { "--after-update", "abc" }, null)]
    [InlineData(new string[0], null)]
    public void The_restart_argument_carries_the_old_pid(string[] args, int? expected)
    {
        Assert.Equal(expected, AppUpdater.AfterUpdatePid(args));
    }

    [Fact]
    public void The_releases_url_is_the_repository_s_unless_settings_say_otherwise()
    {
        Assert.Equal(AppInfo.RepositoryUrl + "/releases", AppUpdater.ResolveReleasesUrl(null).AbsoluteUri);
        Assert.Equal(AppInfo.RepositoryUrl + "/releases", AppUpdater.ResolveReleasesUrl("not a url").AbsoluteUri);
        Assert.Equal("http://127.0.0.1:8766/releases", AppUpdater.ResolveReleasesUrl(" http://127.0.0.1:8766/releases ").AbsoluteUri);
    }

    // ───── The real exe of this build ─────

    private static string BuiltExe => Path.Combine(AppContext.BaseDirectory, "PixieDownloader.exe");

    [Fact]
    public void The_version_read_off_the_exe_is_the_app_version()
    {
        Assert.Equal(AppInfo.Version, AppUpdater.ReadProductVersion(BuiltExe));
    }

    [Fact]
    public async Task The_real_exe_passes_its_self_test_without_opening_a_window()
    {
        // App.OnStartup returns 0 on --self-test before the mutex: this works even with the app open.
        Assert.True(await AppUpdater.RunSelfTestAsync(BuiltExe, CancellationToken.None));
    }

    // ───── Helpers ─────

    private AppUpdater Updater(string current, Func<string, string?>? readVersion = null, Func<string, CancellationToken, Task<bool>>? selfTest = null)
        => new(new Uri(Base), ExePath, current, AppFlavor.FrameworkDependent, "PixieDownloader/test", _http,
               readVersion ?? (exe => File.ReadAllText(exe).Replace("new exe ", "")),
               selfTest ?? ((_, _) => Task.FromResult(true)));

    /// <summary>Builds the release zip the way release.ps1 does (one PixieDownloader\ folder) and serves it.</summary>
    private AppRelease Publish(string version, bool withExe = true)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (withExe)
                Add(zip, "PixieDownloader/PixieDownloader.exe", $"new exe {version}");
            Add(zip, "PixieDownloader/LICENSE", $"license {version}");
            Add(zip, "PixieDownloader/LEIA-ME.txt", "leia-me");
        }
        var bytes = buffer.ToArray();
        var asset = $"PixieDownloader-v{version}-win-x64.zip";
        _http.Serve($"/owner/repo/releases/download/v{version}/{asset}", bytes);
        return new AppRelease(version, asset, Convert.ToHexStringLower(SHA256.HashData(bytes)), null);

        static void Add(ZipArchive zip, string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
    }

    private void AssertNothingStaged(AppUpdater updater)
    {
        Assert.Null(updater.StagedFolder);
        Assert.False(Directory.Exists(Path.Combine(AppDir, ".~update")));
        Assert.Equal("old exe", File.ReadAllText(ExePath));
    }

    private sealed class Recorder(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }

    /// <summary>Serves bytes by exact path; anything else is 404. Remembers what was asked.</summary>
    private sealed class MemoryHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

        public List<string> Requested { get; } = [];

        public void Serve(string path, string text) => _files[path] = System.Text.Encoding.UTF8.GetBytes(text);

        public void Serve(string path, byte[] bytes) => _files[path] = bytes;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requested.Add(path);
            if (!_files.TryGetValue(path, out var bytes))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            response.Content.Headers.ContentLength = bytes.Length;
            return Task.FromResult(response);
        }
    }
}
