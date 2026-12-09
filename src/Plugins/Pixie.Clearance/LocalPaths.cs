using System.IO;

namespace Pixie.Clearance;

/// <summary>
/// <c>local\</c> next to the exe — where the owner wants what a browser session leaves behind: the cookies file
/// yt-dlp reads, and the verification window's own browser profile (so the session survives and the next check
/// tends to pass at once). Not <c>data\clearance\</c> on purpose: it's the app's cookies, not the plugin's.
/// <c>AppContext.BaseDirectory</c> is the exe's folder (the same formula as <c>tools\</c>).
/// </summary>
internal sealed class LocalPaths(string root)
{
    public static LocalPaths Default { get; } = new(Path.Combine(AppContext.BaseDirectory, "local"));

    public string Root { get; } = root;

    /// <summary>All sites in one file; a capture replaces only the cookies it brings.</summary>
    public string CookiesFile => Path.Combine(Root, "cookies.txt");

    /// <summary>The WebView2 user data folder.</summary>
    public string BrowserProfile => Path.Combine(Root, "webview");
}
