using YtDlpCore;

namespace YtDlpCore.Tests;

public class NetworkOptionsTests
{
    private const string Ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Safari/537.36";

    [Fact]
    public void None_adds_no_args()
    {
        Assert.Empty(NetworkOptions.None.ToArgs());
    }

    [Fact]
    public void ToArgs_sends_cookies_then_user_agent_header_then_impersonate()
    {
        var args = new NetworkOptions(@"C:\c\cookies.txt", Ua, "chrome").ToArgs();
        Assert.Equal(["--cookies", @"C:\c\cookies.txt", "--add-headers", "User-Agent:" + Ua, "--impersonate", "chrome"], args);
    }

    [Fact]
    public void ToArgs_skips_blank_values()
    {
        Assert.Empty(new NetworkOptions("  ", " ", "").ToArgs());
        Assert.Equal(["--impersonate", "firefox"], new NetworkOptions(null, null, " firefox ").ToArgs());
    }

    [Theory]
    [InlineData(Ua)]
    [InlineData("'" + Ua + "'")]                  // what the browser console prints for navigator.userAgent
    [InlineData("\"" + Ua + "\"")]
    [InlineData("User-Agent: " + Ua)]             // copied from DevTools' request headers
    [InlineData("user-agent:" + Ua)]
    [InlineData("  " + Ua + "\r\n")]
    public void CleanUserAgent_keeps_only_the_value(string pasted)
    {
        Assert.Equal(Ua, NetworkOptions.CleanUserAgent(pasted));
    }

    [Fact]
    public void CleanUserAgent_joins_lines_so_the_header_cannot_split()
    {
        Assert.Equal("Mozilla/5.0 X-Injected: 1", NetworkOptions.CleanUserAgent("Mozilla/5.0\r\nX-Injected: 1"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("''")]
    [InlineData("User-Agent:")]
    public void CleanUserAgent_blank_is_null(string? pasted)
    {
        Assert.Null(NetworkOptions.CleanUserAgent(pasted));
    }

    [Fact]
    public void NetworkFor_uses_the_requests_cookies_file_and_keeps_the_rest()
    {
        var service = new NetworkOptions(@"C:\a.txt", Ua, "chrome");
        Assert.Equal(new NetworkOptions(@"C:\b.txt", Ua, "chrome"), YtDlpService.NetworkFor(service, new AdvancedOptions(CookiesFile: @"C:\b.txt")));
        Assert.Same(service, YtDlpService.NetworkFor(service, new AdvancedOptions()));
        Assert.Same(service, YtDlpService.NetworkFor(service, new AdvancedOptions(CookiesFile: " ")));
    }

    [Fact]
    public void Each_run_reads_a_private_copy_of_the_cookies_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixie-core-tests", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            var original = Path.Combine(root, "cookies.txt");
            File.WriteAllText(original, "# Netscape HTTP Cookie File\n.example.com\tTRUE\t/\tTRUE\t0\tcf_clearance\tv1\n");
            var job = Path.Combine(root, "job-1");

            var run = YtDlpService.WithPrivateCookies(new NetworkOptions(original, Ua, "chrome"), job);

            Assert.Equal(Path.Combine(job, "cookies.txt"), run.CookiesFile);
            Assert.Equal(File.ReadAllText(original), File.ReadAllText(run.CookiesFile!));
            Assert.Equal(Ua, run.UserAgent);
            Assert.Equal("chrome", run.Impersonate);

            // What yt-dlp writes back on exit lands in the copy; the user's file stays as it was.
            File.WriteAllText(run.CookiesFile!, "# rewritten by yt-dlp\n");
            Assert.Contains("cf_clearance\tv1", File.ReadAllText(original));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void No_file_or_a_missing_one_is_passed_through_as_it_is()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pixie-core-tests", Guid.NewGuid().ToString("N"));
        var none = new NetworkOptions(null, Ua, null);
        var missing = new NetworkOptions(@"C:\definitely\not\here\cookies.txt");

        Assert.Same(none, YtDlpService.WithPrivateCookies(none, folder));
        Assert.Same(missing, YtDlpService.WithPrivateCookies(missing, folder));   // yt-dlp says what's wrong
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void AdvancedSettings_cleans_what_is_typed_and_builds_the_options()
    {
        var s = new AdvancedSettings { CookiesFilePath = @"C:\c.txt", UserAgent = "'" + Ua + "'", Impersonate = " chrome " };
        Assert.Equal(Ua, s.UserAgent);
        Assert.Equal("chrome", s.Impersonate);
        Assert.Equal(new NetworkOptions(@"C:\c.txt", Ua, "chrome"), s.ToNetworkOptions());

        s.UserAgent = " ";
        s.Impersonate = "";
        Assert.Null(s.UserAgent);
        Assert.Null(s.Impersonate);
    }

    [Fact]
    public void AdvancedSettings_raises_PropertyChanged_for_the_new_fields()
    {
        var s = new AdvancedSettings();
        var changed = new List<string?>();
        s.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        s.UserAgent = Ua;
        s.Impersonate = "firefox";

        Assert.Equal([nameof(AdvancedSettings.UserAgent), nameof(AdvancedSettings.Impersonate)], changed);
    }
}
