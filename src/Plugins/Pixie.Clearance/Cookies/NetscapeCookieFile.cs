using System.Globalization;
using System.IO;
using System.Text;

namespace Pixie.Clearance.Cookies;

/// <summary>
/// One line of a Netscape cookies file — the format yt-dlp's <c>--cookies</c> reads. <see cref="Domain"/> starts
/// with a dot exactly when the cookie reaches subdomains (Python's cookie jar refuses the file otherwise);
/// <see cref="Expires"/> is Unix seconds, 0 for a session cookie.
/// </summary>
internal sealed record CookieLine(string Domain, string Path, bool Secure, long Expires, string Name, string Value, bool HttpOnly)
{
    public bool IncludeSubdomains => Domain.StartsWith('.');

    /// <summary>The cookie's identity: a newer line with the same domain, path and name replaces the older one.</summary>
    public string Key => $"{Domain.ToLowerInvariant()}\t{Path}\t{Name}";
}

/// <summary>Reads, merges and writes <c>local\cookies.txt</c>. Pure apart from <see cref="Read"/> and <see cref="Write"/>.</summary>
internal static class NetscapeCookieFile
{
    public const string Header = "# Netscape HTTP Cookie File";
    private const string HttpOnlyPrefix = "#HttpOnly_";

    public static IReadOnlyList<CookieLine> Parse(IEnumerable<string> lines)
    {
        var cookies = new List<CookieLine>();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r', '\n');
            var httpOnly = line.StartsWith(HttpOnlyPrefix, StringComparison.Ordinal);
            if (httpOnly)
                line = line[HttpOnlyPrefix.Length..];
            else if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var f = line.Split('\t');
            if (f.Length != 7 || f[0].Length == 0 || f[5].Length == 0)
                continue;   // not a cookie line (a JSON export, a broken edit): skipped, never fatal
            if (!long.TryParse(f[4].Length == 0 ? "0" : f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var expires))
                continue;
            cookies.Add(new CookieLine(f[0], f[2], IsTrue(f[3]), expires, f[5], f[6], httpOnly));
        }
        return cookies;
    }

    public static string Format(IEnumerable<CookieLine> cookies)
    {
        var sb = new StringBuilder();
        sb.Append(Header).Append('\n');
        sb.Append("# PixieDownloader (plugin Clearance): os cookies coletados na janela de verificação. O yt-dlp lê este arquivo.").Append('\n');
        foreach (var c in cookies)
        {
            if (!Representable(c))
                continue;
            sb.Append(c.HttpOnly ? HttpOnlyPrefix : "").Append(c.Domain)
              .Append('\t').Append(c.IncludeSubdomains ? "TRUE" : "FALSE")
              .Append('\t').Append(c.Path)
              .Append('\t').Append(c.Secure ? "TRUE" : "FALSE")
              .Append('\t').Append(c.Expires.ToString(CultureInfo.InvariantCulture))
              .Append('\t').Append(c.Name)
              .Append('\t').Append(c.Value)
              .Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// <paramref name="existing"/> with every cookie of <paramref name="incoming"/> laid over it: the same
    /// domain + path + name is replaced where it stood, a new one goes at the end. Nothing of other sites is touched.
    /// </summary>
    public static IReadOnlyList<CookieLine> Merge(IEnumerable<CookieLine> existing, IEnumerable<CookieLine> incoming)
    {
        var result = new List<CookieLine>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var c in existing.Concat(incoming))
        {
            if (index.TryGetValue(c.Key, out var at))
                result[at] = c;
            else
            {
                index[c.Key] = result.Count;
                result.Add(c);
            }
        }
        return result;
    }

    /// <summary>The cookies in <paramref name="path"/>; none when it doesn't exist.</summary>
    public static IReadOnlyList<CookieLine> Read(string path)
        => File.Exists(path) ? Parse(File.ReadAllLines(path)) : [];

    /// <summary>
    /// Writes the whole file through a temporary next to it and a rename, so a yt-dlp starting at that moment reads
    /// either the old file or the new one, never half of one. LF line endings, no BOM: what yt-dlp itself writes.
    /// </summary>
    public static void Write(string path, IEnumerable<CookieLine> cookies)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var temp = path + ".pixie-tmp";
        File.WriteAllText(temp, Format(cookies), new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    private static bool IsTrue(string s) => s.Equals("TRUE", StringComparison.OrdinalIgnoreCase);

    // A tab or a line break inside a field would split the line: such a cookie can't be written, so it isn't.
    private static bool Representable(CookieLine c)
        => !new[] { c.Domain, c.Path, c.Name, c.Value }.Any(f => f.IndexOfAny(['\t', '\r', '\n']) >= 0)
           && c.Domain.Length > 0 && c.Name.Length > 0;
}
