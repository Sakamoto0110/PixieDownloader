using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using YtDlpCore;

namespace PixieDownloader.Updates;

/// <summary>
/// Is there a newer stable ffmpeg than the one the app installed? Only the "Completo" build counts (gyan.dev's
/// release-essentials, in the app's own tools folder): the "mínimo" one is cut from ffmpeg's development branch and
/// carries no release number to compare, and an ffmpeg from the PATH or put there by hand isn't the app's to replace.
/// The version comes from the same author's GitHub releases, where <c>releases/latest</c> redirects to the newest
/// stable one (<c>…/releases/tag/9.1</c>; the git snapshots published in between are pre-releases) — one small request,
/// no GitHub API, and gyan.dev itself is often down.
/// It lives in the app and not in the core because <see cref="IYtDlpService"/> is part of what plugins compile
/// against: a new member there is a new SDK version.
/// </summary>
public sealed class FfmpegUpdateChecker : IDisposable
{
    public const string DefaultReleasesUrl = "https://github.com/GyanD/codexffmpeg/releases";

    // "9.1-essentials_build-www.gyan.dev": a git snapshot of the same author starts with a date, "2026-12-17-git-…".
    private static readonly Regex Essentials = new(@"^(\d+(?:\.\d+)+)-essentials_build\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex StableTag = new(@"/releases/tag/(\d+(?:\.\d+)+)/?$", RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly string _toolsDirectory;
    private readonly Uri _latest;

    /// <param name="toolsDirectory">The app's tools folder; an ffmpeg anywhere else is left alone.</param>
    /// <param name="handler">The tests hand in a fake; the app leaves it null. Must not follow redirects: the redirect is the answer.</param>
    public FfmpegUpdateChecker(string toolsDirectory, string userAgent, HttpMessageHandler? handler = null)
    {
        _toolsDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(toolsDirectory));
        _latest = new Uri(DefaultReleasesUrl + "/latest");
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }, disposeHandler: true);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
    }

    /// <summary>The release number of an ffmpeg the app can update, or null when <paramref name="installed"/> isn't one.</summary>
    internal string? UpdatableVersion(ToolStatus installed)
    {
        if (installed.Path is null || installed.Version is null)
            return null;
        var folder = Path.GetDirectoryName(Path.GetFullPath(installed.Path));
        if (!string.Equals(folder, _toolsDirectory, StringComparison.OrdinalIgnoreCase))
            return null;
        return Essentials.Match(installed.Version) is { Success: true } m ? m.Groups[1].Value : null;
    }

    /// <summary>Compares <paramref name="installed"/> with the newest stable release; null (and no request) when it isn't the app's to update.</summary>
    public async Task<UpdateInfo?> CheckAsync(ToolStatus installed, CancellationToken ct)
    {
        if (UpdatableVersion(installed) is not { } current)
            return null;

        using var request = new HttpRequestMessage(HttpMethod.Head, _latest);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.MovedPermanently or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
            throw new HttpRequestException($"o GitHub respondeu {(int)response.StatusCode} à versão do ffmpeg", null, response.StatusCode);

        var target = response.Headers.Location is { } location ? new Uri(_latest, location) : null;
        if (target is null || StableTag.Match(target.AbsolutePath) is not { Success: true } tag)
            throw new HttpRequestException($"não reconheci a versão do ffmpeg em \"{target}\"");

        var latest = tag.Groups[1].Value;
        return new UpdateInfo(current, latest, IsNewer(latest, current), target.AbsoluteUri);
    }

    /// <summary>Numbers only: "9.1" is newer than "9.0.1" and than "9.0". Anything unreadable is never newer.</summary>
    internal static bool IsNewer(string candidate, string current) =>
        Version.TryParse(candidate, out var a) && Version.TryParse(current, out var b) && a > b;

    public void Dispose() => _http.Dispose();
}
