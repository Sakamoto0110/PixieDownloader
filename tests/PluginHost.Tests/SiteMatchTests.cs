using PixieDownloader.Plugins;

namespace PluginHost.Tests;

/// <summary>"The same site" for IPluginHost.RetryFailed — what a cookie set for that site would reach.</summary>
public class SiteMatchTests
{
    [Theory]
    [InlineData("https://example.com/a", "https://example.com/b", true)]
    [InlineData("https://www.example.com/a", "http://example.com/b", true)]     // www. or not, http or https
    [InlineData("https://m.example.com/a", "https://example.com/", true)]       // a subdomain, either way round
    [InlineData("https://example.com/", "https://cdn.media.example.com/x", true)]
    [InlineData("https://EXAMPLE.com/", "https://example.COM/", true)]
    [InlineData("https://example.com/", "https://example.org/", false)]
    [InlineData("https://notexample.com/", "https://example.com/", false)]       // a suffix of the name is not a subdomain
    [InlineData("https://a.co.uk/", "https://b.co.uk/", false)]
    [InlineData("https://youtu.be/x", "https://www.youtube.com/watch?v=x", false)]
    [InlineData("not a url", "https://example.com/", false)]
    [InlineData(null, "https://example.com/", false)]
    [InlineData("ftp://example.com/", "https://example.com/", false)]
    public void Same_host_with_or_without_www_or_a_subdomain(string? a, string? b, bool expected)
    {
        Assert.Equal(expected, SiteMatch.SameSite(a, b));
    }
}
