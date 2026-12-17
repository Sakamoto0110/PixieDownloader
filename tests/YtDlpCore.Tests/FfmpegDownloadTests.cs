using System.IO.Compression;
using System.Net;
using YtDlpCore;

namespace YtDlpCore.Tests;

/// <summary>
/// Where the "Completo" ffmpeg comes from: gyan.dev, and its author's GitHub releases when that site doesn't answer.
/// Served from memory; the zip has the layout of the real one.
/// </summary>
public sealed class FfmpegDownloadTests : IDisposable
{
    private const string Gyan = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
    private const string Latest = "https://github.com/GyanD/codexffmpeg/releases/latest";
    private const string Tag = "https://github.com/GyanD/codexffmpeg/releases/tag/9.1";
    private const string Mirror = "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip";

    private readonly string _tools = Path.Combine(Path.GetTempPath(), "pixie-ffmpeg-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeSite _site = new();

    public void Dispose()
    {
        try { Directory.Delete(_tools, recursive: true); } catch { /* best effort */ }
    }

    private Task Download(FfmpegInstallKind kind) =>
        new BinaryManager(new HttpClient(_site), new YtDlpProcessRunner(), toolsDirectory: _tools).DownloadFfmpegAsync(kind, null, default);

    private string InstalledFfmpeg => File.ReadAllText(Path.Combine(_tools, "ffmpeg.exe"));

    private static byte[] Zip(string content)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            foreach (var name in new[] { "bin/ffmpeg.exe", "bin/ffprobe.exe", "README.txt" })
                using (var writer = new StreamWriter(zip.CreateEntry("ffmpeg-9.1-essentials_build/" + name).Open()))
                    writer.Write(content);
        return stream.ToArray();
    }

    [Fact]
    public async Task Gyan_dev_is_the_source_while_it_answers()
    {
        _site.Files[Gyan] = Zip("from gyan");

        await Download(FfmpegInstallKind.Full);

        Assert.Equal("from gyan", InstalledFfmpeg);
        Assert.Equal([Gyan], _site.Requested);
    }

    [Fact]
    public async Task When_gyan_dev_is_down_the_same_build_comes_from_github()
    {
        _site.Redirects[Latest] = Tag;
        _site.Files[Mirror] = Zip("from github");

        await Download(FfmpegInstallKind.Full);

        Assert.Equal("from github", InstalledFfmpeg);
        Assert.True(File.Exists(Path.Combine(_tools, "ffprobe.exe")));
        Assert.Equal([Gyan, Latest, Mirror], _site.Requested);
    }

    [Fact]
    public async Task With_both_down_it_fails_and_the_installed_one_stays()
    {
        Directory.CreateDirectory(_tools);
        File.WriteAllText(Path.Combine(_tools, "ffmpeg.exe"), "old");

        await Assert.ThrowsAsync<HttpRequestException>(() => Download(FfmpegInstallKind.Full));

        Assert.Equal("old", InstalledFfmpeg);
    }

    /// <summary>503 for whatever it doesn't have. Redirects are followed like the real handler does: the answer says where it ended up.</summary>
    private sealed class FakeSite : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public Dictionary<string, string> Redirects { get; } = [];
        public List<string> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requested.Add(url);
            if (Redirects.TryGetValue(url, out var target))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = new HttpRequestMessage(HttpMethod.Get, target) });
            return Task.FromResult(Files.TryGetValue(url, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes), RequestMessage = request }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request });
        }
    }
}
