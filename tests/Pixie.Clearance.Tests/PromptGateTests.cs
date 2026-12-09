namespace Pixie.Clearance.Tests;

public class PromptGateTests
{
    private static readonly DateTime T0 = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void One_window_at_a_time_whatever_the_site()
    {
        var gate = new PromptGate();

        Assert.True(gate.TryOpen("example.com"));
        Assert.False(gate.TryOpen("example.com"));   // the other parallel downloads of that site
        Assert.False(gate.TryOpen("other.net"));
        Assert.Equal("example.com", gate.Open);

        gate.Close("example.com", mute: false);

        Assert.Null(gate.Open);
        Assert.True(gate.TryOpen("other.net"));
    }

    [Fact]
    public void Agora_nao_mutes_that_site_until_a_capture()
    {
        var gate = new PromptGate();
        gate.TryOpen("example.com");
        gate.Close("example.com", mute: true);

        Assert.False(gate.TryOpen("example.com"));
        Assert.True(gate.TryOpen("other.net"));
        gate.Close("other.net", mute: false);

        gate.RecordCapture("example.com", T0);   // e.g. verified through another failure path later
        Assert.True(gate.TryOpen("example.com"));
    }

    [Fact]
    public void A_failure_soon_after_a_capture_is_reported_as_not_enough()
    {
        var gate = new PromptGate();
        gate.RecordCapture("example.com", T0);

        Assert.True(gate.CapturedRecently("example.com", T0.AddMinutes(1)));
        Assert.False(gate.CapturedRecently("example.com", T0 + PromptGate.RecentCapture));
        Assert.False(gate.CapturedRecently("other.net", T0));
    }

    [Theory]
    [InlineData("https://www.Example.com/watch?v=1", "example.com")]
    [InlineData("http://example.com", "example.com")]
    [InlineData("https://m.example.com/x", "m.example.com")]
    [InlineData("https://bücher.de/", "xn--bcher-kva.de")]
    [InlineData("ftp://example.com/", null)]
    [InlineData("not a url", null)]
    [InlineData(null, null)]
    public void A_site_is_the_host_without_www(string? url, string? expected)
    {
        Assert.Equal(expected, SiteKey.Of(url));
    }
}
