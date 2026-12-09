namespace PixieDownloader.Plugins;

/// <summary>
/// "The same site" for <see cref="PixieDownloader.Sdk.IPluginHost.RetryFailed"/>: the same host with or without
/// <c>www.</c>, or one host a subdomain of the other (<c>m.example.com</c> and <c>example.com</c>) — the reach of a
/// cookie set for <c>.example.com</c>. Not a public-suffix list: <c>a.co.uk</c> and <c>b.co.uk</c> are different.
/// </summary>
public static class SiteMatch
{
    public static bool SameSite(string? a, string? b)
    {
        if (HostOf(a) is not { } x || HostOf(b) is not { } y)
            return false;
        return x == y || x.EndsWith("." + y, StringComparison.Ordinal) || y.EndsWith("." + x, StringComparison.Ordinal);
    }

    /// <summary>The lower-case host without a leading <c>www.</c>; null for anything that isn't an http(s) URL.</summary>
    public static string? HostOf(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;
        var host = uri.IdnHost.ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }
}
