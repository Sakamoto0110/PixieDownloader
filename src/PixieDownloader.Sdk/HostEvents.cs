using YtDlpCore;

namespace PixieDownloader.Sdk;

/// <summary>An analysis the user ran just finished — the same result the preview panel shows.</summary>
public sealed class AnalysisCompletedEventArgs(string url, UrlInfo info) : EventArgs
{
    /// <summary>What the user typed or pasted.</summary>
    public string Url { get; } = url;

    /// <summary>A <see cref="VideoUrlInfo"/> or a <see cref="PlaylistUrlInfo"/>.</summary>
    public UrlInfo Info { get; } = info;
}

/// <summary>An analysis the user ran failed (API 1.2). A cancelled one — a newer URL replaced it — is not a failure.</summary>
public sealed class AnalysisFailedEventArgs(string url, string message) : EventArgs
{
    /// <summary>What the user typed or pasted.</summary>
    public string Url { get; } = url;

    /// <summary>Why: yt-dlp's first <c>ERROR:</c> line without the prefix (<c>"[generic] Unable to download webpage: HTTP Error 403…"</c>), as the status bar shows it.</summary>
    public string Message { get; } = message;
}

/// <summary>A download job failed (API 1.2) — in yt-dlp or in the ffmpeg pass after it. Raised once per request; a cancelled job is not a failure.</summary>
public sealed class DownloadFailedEventArgs(DownloadRequest request, DownloadResult result) : EventArgs
{
    public DownloadRequest Request { get; } = request;

    /// <summary>Never <see cref="DownloadResult.Success"/>; <see cref="DownloadResult.ErrorMessage"/> says why (yt-dlp's last <c>ERROR:</c> line, without the prefix).</summary>
    public DownloadResult Result { get; } = result;
}

/// <summary>A download job finished writing its final file (the ffmpeg pass included, when there was one).</summary>
public sealed class DownloadCompletedEventArgs(DownloadRequest request, DownloadResult result) : EventArgs
{
    public DownloadRequest Request { get; } = request;

    /// <summary>Always <see cref="DownloadResult.Success"/>; <see cref="DownloadResult.OutputFilePath"/> is the delivered file.</summary>
    public DownloadResult Result { get; } = result;
}
