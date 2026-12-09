namespace Pixie.Clearance.Detection;

/// <summary>What kind of "the site wants a browser" a yt-dlp error is.</summary>
internal enum CookieErrorKind
{
    /// <summary>yt-dlp says it outright: Cloudflare's anti-bot challenge (<c>cf-mitigated: challenge</c>).</summary>
    Cloudflare,

    /// <summary>yt-dlp asks for cookies (<c>Use --cookies…</c>), or the site wants a login / a "not a bot" sign-in.</summary>
    CookiesAsked,

    /// <summary>The page itself (not the media) came back 403/503 — what a challenge looks like when yt-dlp can't tell.</summary>
    PageRefused,
}

internal sealed record CookieError(CookieErrorKind Kind, string Summary);

/// <summary>
/// Reads one yt-dlp error (the <c>ERROR:</c> line without its prefix, as the host's events carry it) and says whether
/// a browser session — cookies from passing a check or logging in — could be the fix. Text matching on purpose: this
/// is all the host knows of a failure. A 403 on the media itself (<c>unable to download video data</c>) is not on the
/// list: on YouTube that is throttling, and cookies don't fix it. Neither is a 429 (rate limit).
/// </summary>
internal static class CookieErrorDetector
{
    private static readonly string[] CloudflareMarks = ["cloudflare", "cf-mitigated", "anti-bot challenge", "just a moment"];

    private static readonly string[] CookieMarks =
    [
        "--cookies",                     // "Use --cookies-from-browser or --cookies for the authentication", "Use --cookies, --cookies-from-browser, --username…"
        "sign in to confirm",            // YouTube: "…you're not a bot", "…your age"
        "login required",
        "registered users",              // "This video is only available for registered users"
        "account cookies are no longer valid",
    ];

    private static readonly string[] RefusedStatuses = ["http error 403", "http error 503"];

    // The page or its JSON — what a challenge blocks. Media downloads say "video data" / "fragment" instead.
    private static readonly string[] PageFetches = ["unable to download webpage", "unable to download json", "unable to download api page"];

    public static CookieError? Classify(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return null;
        var m = message.ToLowerInvariant();

        if (CloudflareMarks.Any(m.Contains))
            return new(CookieErrorKind.Cloudflare, "o Cloudflare pediu a verificação de \"sou humano\"");
        if (CookieMarks.Any(m.Contains))
            return new(CookieErrorKind.CookiesAsked, "o site pede uma sessão de navegador (verificação ou login)");
        if (RefusedStatuses.Any(m.Contains) && PageFetches.Any(m.Contains))
            return new(CookieErrorKind.PageRefused, "o site recusou a página (403/503), o que costuma ser verificação");
        return null;
    }
}
