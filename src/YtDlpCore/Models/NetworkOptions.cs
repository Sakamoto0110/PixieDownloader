namespace YtDlpCore;

/// <summary>
/// What every yt-dlp call that reaches a site sends besides the URL — the analysis and the download alike:
/// a cookies file, the User-Agent and the browser to impersonate. Together they are how a site behind
/// Cloudflare is reached: the <c>cf_clearance</c> cookie a browser earns only counts with that browser's
/// User-Agent (and IP), and some sites also check that the connection itself looks like a browser's, which is
/// what <c>--impersonate</c> does (curl_cffi, bundled in the official yt-dlp.exe).
/// </summary>
/// <param name="CookiesFile">A Netscape-format cookies file (<c>--cookies</c>); null = none.</param>
/// <param name="UserAgent">Sent as the <c>User-Agent</c> header (<c>--add-headers</c>); null = yt-dlp's own.</param>
/// <param name="Impersonate">A <c>--impersonate</c> target ("chrome", "firefox", "chrome-131", "chrome:windows-10"…); null = off.</param>
public sealed record NetworkOptions(string? CookiesFile = null, string? UserAgent = null, string? Impersonate = null)
{
    public static NetworkOptions None { get; } = new();

    /// <summary>The yt-dlp arguments, always in the same order; a blank value adds nothing.</summary>
    public IReadOnlyList<string> ToArgs()
    {
        var args = new List<string>();
        if (!string.IsNullOrWhiteSpace(CookiesFile))
        {
            args.Add("--cookies");
            args.Add(CookiesFile.Trim());
        }
        // --user-agent still works, but yt-dlp lists it as a deprecated alias of this.
        if (CleanUserAgent(UserAgent) is { } ua)
        {
            args.Add("--add-headers");
            args.Add("User-Agent:" + ua);
        }
        if (!string.IsNullOrWhiteSpace(Impersonate))
        {
            args.Add("--impersonate");
            args.Add(Impersonate.Trim());
        }
        return args;
    }

    /// <summary>
    /// The User-Agent as it should be sent, from whatever was pasted: the browser console prints
    /// <c>navigator.userAgent</c> in quotes, DevTools' request headers show it as <c>User-Agent: …</c>, and a
    /// paste can carry a line break — none of that is part of the value (and a line break in a header would be a
    /// second header). Blank = null.
    /// </summary>
    public static string? CleanUserAgent(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var ua = string.Join(' ', value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (ua.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase))
            ua = ua["User-Agent:".Length..].TrimStart();
        if (ua.Length >= 2 && (ua[0] is '"' or '\'' or '`') && ua[^1] == ua[0])
            ua = ua[1..^1].Trim();
        return ua.Length == 0 ? null : ua;
    }
}
