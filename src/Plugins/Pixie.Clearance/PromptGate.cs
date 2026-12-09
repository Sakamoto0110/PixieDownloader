namespace Pixie.Clearance;

/// <summary>
/// Decides when the verification window may open. One at a time: four parallel downloads failing on the same site
/// at once get one prompt, and the retry after the capture covers all four. "Agora não" mutes that site for the rest
/// of the session — the user said no, a fifth failure must not ask again. A capture unmutes it, and a failure soon
/// after one is reported as "the cookies were not enough" instead of a fresh "verify".
/// </summary>
internal sealed class PromptGate
{
    /// <summary>How long after a capture a new failure on that site means "it didn't help".</summary>
    public static readonly TimeSpan RecentCapture = TimeSpan.FromMinutes(3);

    private readonly HashSet<string> _muted = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _captures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The site whose window is open, or null.</summary>
    public string? Open { get; private set; }

    /// <summary>True = show the window for <paramref name="site"/> now (and it counts as open until <see cref="Close"/>).</summary>
    public bool TryOpen(string site)
    {
        if (Open is not null || _muted.Contains(site))
            return false;
        Open = site;
        return true;
    }

    /// <summary>The window closed; <paramref name="mute"/> = the user chose "Agora não".</summary>
    public void Close(string site, bool mute)
    {
        if (string.Equals(Open, site, StringComparison.OrdinalIgnoreCase))
            Open = null;
        if (mute)
            _muted.Add(site);
    }

    public void RecordCapture(string site, DateTime utcNow)
    {
        _captures[site] = utcNow;
        _muted.Remove(site);
    }

    public bool CapturedRecently(string site, DateTime utcNow)
        => _captures.TryGetValue(site, out var at) && utcNow - at < RecentCapture;
}

/// <summary>A site as the plugin counts it: the lower-case host without <c>www.</c>. Null for anything not http(s).</summary>
internal static class SiteKey
{
    public static string? Of(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;
        var host = uri.IdnHost.ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }
}
