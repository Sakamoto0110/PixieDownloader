using PixieDownloader.Sdk;
using YtDlpCore;

namespace Pixie.Hello;

/// <summary>
/// The other extreme of the contract: no tab, nothing visible. A manifest pointing here
/// (<c>"entryType": "Pixie.Hello.QuietPlugin"</c>) is what the host tests use when they need a second plugin
/// that doesn't collide with <see cref="HelloPlugin"/>. It does exercise the API 1.1 and 1.2 surface, though: it
/// asks for comments and remembers the last analysis and the last failure, exposing them as capabilities the
/// tests can read back.
/// </summary>
public sealed class QuietPlugin : IPixiePlugin
{
    public const string LastAnalysisCapability = "quiet.lastAnalysis";
    /// <summary><c>Func&lt;string?&gt;</c>: <c>"analysis|&lt;url&gt;|&lt;message&gt;"</c> or <c>"download|&lt;url&gt;|&lt;error&gt;"</c>, the last one seen.</summary>
    public const string LastFailureCapability = "quiet.lastFailure";

    private string? _lastAnalysedUrl;
    private string? _lastFailure;

    public void Configure(IPluginHost host)
    {
        host.RequireAnalysisComments();
        host.AnalysisCompleted += (_, e) => _lastAnalysedUrl = e.Url;
        host.AnalysisFailed += (_, e) => _lastFailure = $"analysis|{e.Url}|{e.Message}";
        host.DownloadFailed += (_, e) => _lastFailure = $"download|{e.Request.Url}|{e.Result.ErrorMessage}";
        host.RegisterCapability(LastAnalysisCapability, (Func<string?>)(() => _lastAnalysedUrl));
        host.RegisterCapability(LastFailureCapability, (Func<string?>)(() => _lastFailure));
        host.Log(LogLevel.Debug, "configurado, sem UI");
    }
}
