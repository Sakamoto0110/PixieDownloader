namespace PixieDownloader.Updates;

/// <summary>
/// When the update checks (yt-dlp / ffmpeg, and the app itself) repeat while the app stays open. The timer ticks every
/// hour and asks the clock whether a day has passed, instead of being one 24-hour timer: a computer that slept through
/// the moment catches up within the hour, and a check that failed (offline) doesn't count, so the next tick tries again.
/// </summary>
public static class UpdateSchedule
{
    /// <summary>How long a successful check is good for. yt-dlp releases every few weeks, ffmpeg a few times a year.</summary>
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);

    /// <summary>How often the timer looks at the clock. No network: it only compares two dates.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromHours(1);

    /// <summary>How long one yt-dlp / ffmpeg check may take: a connection that hangs must not block the ones after it.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    /// <param name="lastCheck">The last check that worked, or null. One in the future (the clock was set back) is not trusted.</param>
    public static bool IsDue(DateTimeOffset? lastCheck, DateTimeOffset now) =>
        lastCheck is not { } last || last > now || now - last >= CheckEvery;
}
