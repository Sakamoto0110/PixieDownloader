using System.Text.Json;
using YtDlpCore;

namespace YtDlpCore.Tests;

/// <summary>"Áudio: Original" — the site's own track copied into an audio file instead of converted to MP3.</summary>
public class OriginalAudioTests
{
    private static readonly AudioOptions Mp3 = new("192k");
    private static readonly AudioOptions Original = new("192k") { KeepOriginal = true };

    private static DownloadRequest Request(AudioOptions audio, VideoOptions? video = null)
        => new("https://example.com/v", @"C:\out", "%(title)s.%(ext)s", audio, new AdvancedOptions()) { Video = video ?? new VideoOptions() };

    [Fact]
    public void Mp3_is_still_the_default_and_keeps_the_chosen_bitrate()
    {
        Assert.False(new AudioOptions().KeepOriginal);
        Assert.Equal(["-x", "--audio-format", "mp3", "--audio-quality", "192K"], YtDlpService.ExtractAudioArgs(Mp3));
    }

    [Fact]
    public void Original_asks_for_a_copy_and_the_highest_bitrate_for_what_cannot_be_copied()
    {
        Assert.Equal(["-x", "--audio-format", "best", "--audio-quality", "320K"], YtDlpService.ExtractAudioArgs(Original));
    }

    [Fact]
    public void Separate_audio_as_mp3_is_one_encode()
    {
        var (file, args) = Assert.Single(YtDlpService.SeparateAudioAttempts(@"C:\job\clip.mp4", Mp3));
        Assert.Equal(@"C:\job\clip.mp3", file);
        Assert.Equal(["-vn", "-c:a", "libmp3lame", "-b:a", "192K", file], args[^6..]);
    }

    [Fact]
    public void Separate_original_audio_tries_every_copy_before_encoding()
    {
        var attempts = YtDlpService.SeparateAudioAttempts(@"C:\job\clip.mp4", Original);

        Assert.Equal([".m4a", ".opus", ".mp3", ".mp3"], attempts.Select(a => Path.GetExtension(a.File)));
        Assert.All(attempts.Take(3), a => Assert.Equal(["-vn", "-c:a", "copy", a.File], a.Args[^4..]));
        Assert.Equal(["-c:a", "libmp3lame", "-b:a", "320K", attempts[3].File], attempts[3].Args[^5..]);
    }

    [Theory]
    [InlineData("[download] Destination: C:\\job\\a.webm", @"C:\job\a.webm", false)]
    [InlineData("[ExtractAudio] Destination: C:\\job\\a.opus", @"C:\job\a.opus", true)]
    [InlineData("[ExtractAudio] Destination: C:\\job\\a.m4a", @"C:\job\a.m4a", true)]
    public void The_original_audio_is_the_file_the_extraction_wrote(string line, string destination, bool isFinal)
        => Assert.Equal(isFinal, YtDlpService.IsFinalDestination(Request(Original), line, destination));

    [Fact]
    public void With_a_video_the_final_file_is_the_video_whatever_the_audio_is()
    {
        var request = Request(Original, new VideoOptions(DownloadVideo: true, ExtractAudioSeparate: true));
        Assert.True(YtDlpService.IsFinalDestination(request, @"[download] Destination: C:\job\a.mp4", @"C:\job\a.mp4"));
        Assert.False(YtDlpService.IsFinalDestination(request, @"[ExtractAudio] Destination: C:\job\a.m4a", @"C:\job\a.m4a"));
    }

    [Fact]
    public void A_gif_option_left_on_does_not_matter_when_only_the_audio_is_downloaded()
    {
        var request = Request(Mp3, new VideoOptions(DownloadVideo: false, ExtractGif: true));
        Assert.True(YtDlpService.IsFinalDestination(request, @"[ExtractAudio] Destination: C:\job\a.mp3", @"C:\job\a.mp3"));
    }

    [Fact]
    public void The_choice_survives_a_restart_in_the_pending_queue()
    {
        var entry = new PendingDownload("https://example.com/v", "v", @"C:\out", "%(title)s.%(ext)s", Original, new VideoOptions(), 10);
        var back = Assert.Single(PendingQueueFile.Parse(PendingQueueFile.Format([entry]).Split('\n')));
        Assert.True(back.Audio!.KeepOriginal);
        Assert.Equal("192k", back.Audio.Bitrate);
    }

    [Fact]
    public void A_pending_line_or_a_settings_file_from_before_the_option_means_mp3()
    {
        var back = Assert.Single(PendingQueueFile.Parse(["""{"url":"https://example.com/v","title":"v","audio":{"bitrate":"320k"}}"""]));
        Assert.False(back.Audio!.KeepOriginal);

        var settings = JsonSerializer.Deserialize<AudioSettings>("""{"Bitrate":"320k"}""")!;
        Assert.False(settings.KeepOriginal);
        Assert.Equal("320k", settings.Bitrate);
    }
}
