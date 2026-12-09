using Pixie.Clearance.Detection;

namespace Pixie.Clearance.Tests;

/// <summary>
/// The detector against the lines the host's events carry: yt-dlp's <c>ERROR:</c> line without the prefix. A new
/// message that should (or shouldn't) prompt is a new row here.
/// </summary>
public class CookieErrorDetectorTests
{
    [Theory]
    // yt-dlp's own wording when the generic extractor meets a challenge page (cf-mitigated: challenge)
    [InlineData("[generic] Got HTTP Error 403 caused by Cloudflare anti-bot challenge; try again with  --extractor-args \"generic:impersonate\"")]
    [InlineData("[generic] Unable to download webpage: HTTP Error 403: Forbidden (caused by <HTTPError 403: 'Forbidden'>); Cloudflare")]
    [InlineData("[somesite] abc: Unable to download webpage: <title>Just a moment...</title>")]
    public void Cloudflare_is_named_as_such(string message)
    {
        Assert.Equal(CookieErrorKind.Cloudflare, CookieErrorDetector.Classify(message)?.Kind);
    }

    [Theory]
    [InlineData("[youtube] dQw4w9WgXcQ: Sign in to confirm you’re not a bot. Use --cookies-from-browser or --cookies for the authentication. See  https://github.com/yt-dlp/yt-dlp/wiki/FAQ#how-do-i-pass-cookies-to-yt-dlp  for how to manually pass cookies")]
    [InlineData("[youtube] abc: Sign in to confirm your age. This video may be inappropriate for some users.")]
    [InlineData("[instagram] xyz: Requested content is not available, rate-limit reached or login required. Use --cookies, --cookies-from-browser, --username and --password, --netrc-cmd, or --netrc (instagram) to provide account credentials")]
    [InlineData("[vimeo] 123: This video is only available for registered users")]
    [InlineData("[youtube] abc: The provided YouTube account cookies are no longer valid. They have likely been rotated in the browser as a security measure.")]
    public void A_request_for_cookies_or_a_login_counts(string message)
    {
        Assert.Equal(CookieErrorKind.CookiesAsked, CookieErrorDetector.Classify(message)?.Kind);
    }

    [Theory]
    [InlineData("[generic] Unable to download webpage: HTTP Error 403: Forbidden (caused by <HTTPError 403: 'Forbidden'>)")]
    [InlineData("[generic] Unable to download webpage: HTTP Error 503: Service Unavailable (caused by <HTTPError 503: 'Service Unavailable'>)")]
    [InlineData("[somesite] 42: Unable to download JSON metadata: HTTP Error 403: Forbidden")]
    public void A_refused_page_is_a_maybe(string message)
    {
        Assert.Equal(CookieErrorKind.PageRefused, CookieErrorDetector.Classify(message)?.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unable to download video data: HTTP Error 403: Forbidden")]                     // YouTube throttling the media, not a check
    [InlineData("[download] Got error: HTTP Error 403: Forbidden. Retrying fragment 3 (1/10)...")]
    [InlineData("[generic] Unable to download webpage: HTTP Error 429: Too Many Requests")]      // a rate limit: cookies don't help
    [InlineData("[generic] Unable to download webpage: HTTP Error 404: Not Found")]
    [InlineData("[generic] Unable to download webpage: <urlopen error [Errno 11001] getaddrinfo failed>")]
    [InlineData("Unsupported URL: https://example.com/")]
    [InlineData("[youtube] abc: Video unavailable. This video is private")]
    [InlineData("yt-dlp saiu com código 1 ao analisar a URL.")]
    public void Everything_else_is_left_alone(string? message)
    {
        Assert.Null(CookieErrorDetector.Classify(message));
    }

    [Fact]
    public void Each_kind_has_a_summary_to_show()
    {
        Assert.Contains("Cloudflare", CookieErrorDetector.Classify("Cloudflare anti-bot challenge")!.Summary);
        Assert.Contains("login", CookieErrorDetector.Classify("Use --cookies")!.Summary);
        Assert.Contains("403/503", CookieErrorDetector.Classify("Unable to download webpage: HTTP Error 403")!.Summary);
    }
}
