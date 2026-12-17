using System.IO;
using System.Net;
using System.Net.Http;
using PixieDownloader.Updates;
using PixieDownloader.ViewModels;
using YtDlpCore;

namespace PluginHost.Tests;

/// <summary>
/// The daily update check: when it is due (the app's own follows the same clock), and the ffmpeg half of it (which installed ffmpeg is the app's to
/// update, how GitHub's redirect is read). The yt-dlp half is the core's UpdateChecker, unchanged.
/// </summary>
public sealed class ToolUpdateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.FromHours(-3));

    // ───── The schedule ─────

    [Fact]
    public void Never_checked_is_due() => Assert.True(UpdateSchedule.IsDue(null, Now));

    [Theory]
    [InlineData(0, false)]
    [InlineData(23, false)]
    [InlineData(24, true)]
    [InlineData(24 * 6, true)]   // the computer slept for days: due on the first look after it wakes
    public void Due_a_day_after_the_last_check(int hoursAgo, bool due) =>
        Assert.Equal(due, UpdateSchedule.IsDue(Now.AddHours(-hoursAgo), Now));

    [Fact]
    public void A_last_check_in_the_future_is_not_trusted() =>
        Assert.True(UpdateSchedule.IsDue(Now.AddDays(30), Now));

    [Fact]
    public void The_day_is_counted_in_real_time_not_in_local_dates() =>
        Assert.False(UpdateSchedule.IsDue(new DateTimeOffset(2026, 12, 17, 14, 0, 0, TimeSpan.Zero), Now));   // an hour ago, in UTC

    // ───── Which ffmpeg is the app's to update ─────

    private static readonly string Tools = Path.Combine(Path.GetTempPath(), "pixie-tool-tests", "tools");
    private static readonly string Ours = Path.Combine(Tools, "ffmpeg.exe");

    [Theory]
    [InlineData("9.0.2-essentials_build-www.gyan.dev", "9.0.2")]
    [InlineData("9.1-essentials_build-www.gyan.dev", "9.1")]
    [InlineData("9.1-full_build-www.gyan.dev", null)]                       // put there by hand: more codecs than the one the app installs
    [InlineData("2026-12-17-git-56e11dfd4e-essentials_build-www.gyan.dev", null)]
    [InlineData("N-118193-g5f38c82536-20261201", null)]                     // the "mínimo" build: no release number
    [InlineData("n9.1", null)]
    [InlineData(null, null)]
    public void Only_the_build_the_app_installs_has_a_version_to_compare(string? version, string? expected)
    {
        using var checker = new FfmpegUpdateChecker(Tools, "test/1.0", new Redirect(null));
        Assert.Equal(expected, checker.UpdatableVersion(new ToolStatus(true, Ours, version, null)));
    }

    [Fact]
    public async Task An_ffmpeg_from_the_path_is_left_alone_without_a_request()
    {
        var http = new Redirect("https://github.com/GyanD/codexffmpeg/releases/tag/9.1");
        using var checker = new FfmpegUpdateChecker(Tools, "test/1.0", http);

        var info = await checker.CheckAsync(new ToolStatus(true, @"C:\ffmpeg\bin\ffmpeg.exe", "9.0-essentials_build-www.gyan.dev", null), default);

        Assert.Null(info);
        Assert.Equal(0, http.Requests);
    }

    [Fact]
    public async Task No_ffmpeg_is_nothing_to_update()
    {
        using var checker = new FfmpegUpdateChecker(Tools, "test/1.0", new Redirect(null));
        Assert.Null(await checker.CheckAsync(ToolStatus.Missing(), default));
    }

    // ───── Reading the newest release ─────

    private static ToolStatus Installed(string version) => new(true, Ours, version + "-essentials_build-www.gyan.dev", null);

    [Theory]
    [InlineData("9.0.2", "9.1", true)]
    [InlineData("9.1", "9.1", false)]
    [InlineData("9.1", "9.1.1", true)]
    [InlineData("9.9", "9.10", true)]     // numbers, not text
    [InlineData("9.1", "9.0.3", false)]   // a fix for an older branch published after 9.1
    public async Task Compares_with_the_release_github_redirects_to(string installed, string latest, bool available)
    {
        using var checker = new FfmpegUpdateChecker(Tools, "test/1.0", new Redirect($"https://github.com/GyanD/codexffmpeg/releases/tag/{latest}"));

        var info = await checker.CheckAsync(Installed(installed), default);

        Assert.Equal(new UpdateInfo(installed, latest, available, $"https://github.com/GyanD/codexffmpeg/releases/tag/{latest}"), info);
    }

    [Theory]
    [InlineData("https://github.com/GyanD/codexffmpeg/releases/tag/2026-12-17-git-56e11dfd4e")]
    [InlineData("https://github.com/login")]
    public async Task A_redirect_to_anything_but_a_stable_release_is_a_failure_not_an_update(string target)
    {
        using var checker = new FfmpegUpdateChecker(Tools, "test/1.0", new Redirect(target));
        await Assert.ThrowsAsync<HttpRequestException>(() => checker.CheckAsync(Installed("9.0"), default));
    }

    [Fact]
    public async Task An_error_page_is_a_failure()
    {
        using var checker = new FfmpegUpdateChecker(Tools, "test/1.0", new Redirect(null));
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => checker.CheckAsync(Installed("9.0"), default));
        Assert.Contains("503", ex.Message);
    }

    // ───── What the status bar shows for a tool ─────

    private static readonly UpdateInfo Newer = new("9.0.2", "9.1", true, "https://example.test/9.1");

    [Fact]
    public void A_tool_is_green_then_yellow_with_the_update_button_then_green_again()
    {
        var tool = new ToolStatusViewModel("ffmpeg");
        tool.Update(Installed("9.0.2"));
        Assert.Equal(("Brush.Success", false), (tool.GlyphColorKey, tool.UpdateAvailable));

        tool.NewRelease = Newer;
        Assert.Equal(("Brush.Warning", true), (tool.GlyphColorKey, tool.UpdateAvailable));
        Assert.Contains("9.0.2 → 9.1", tool.UpdateToolTip);

        tool.NewRelease = null;
        Assert.Equal(("Brush.Success", false), (tool.GlyphColorKey, tool.UpdateAvailable));
    }

    [Fact]
    public void A_missing_tool_is_red_and_offers_the_install_not_the_update()
    {
        var tool = new ToolStatusViewModel("ffmpeg") { NewRelease = Newer };
        tool.Update(ToolStatus.Missing());
        Assert.Equal(("Brush.Error", false), (tool.GlyphColorKey, tool.UpdateAvailable));
    }

    [Fact]
    public void Everything_the_status_bar_binds_to_is_notified()
    {
        var tool = new ToolStatusViewModel("ffmpeg");
        tool.Update(Installed("9.0.2"));
        var raised = new List<string?>();
        tool.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        tool.NewRelease = Newer;

        Assert.Contains(nameof(tool.GlyphColorKey), raised);
        Assert.Contains(nameof(tool.UpdateAvailable), raised);
        Assert.Contains(nameof(tool.UpdateToolTip), raised);
    }

    /// <summary>Answers everything with a redirect to <paramref name="target"/>, or 503 when it is null.</summary>
    private sealed class Redirect(string? target) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var response = new HttpResponseMessage(target is null ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Found);
            if (target is not null)
                response.Headers.Location = new Uri(target);
            return Task.FromResult(response);
        }
    }
}
