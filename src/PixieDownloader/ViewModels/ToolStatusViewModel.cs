using YtDlpCore;

namespace PixieDownloader.ViewModels;

/// <summary>Status-bar indicator for a single external binary (yt-dlp / ffmpeg).</summary>
public sealed class ToolStatusViewModel : ObservableObject
{
    public string Name { get; }

    private bool _installed;
    public bool Installed
    {
        get => _installed;
        set
        {
            if (SetProperty(ref _installed, value))
            {
                OnPropertyChanged(nameof(GlyphColorKey));
                OnPropertyChanged(nameof(Tooltip));
                OnPropertyChanged(nameof(UpdateAvailable));
            }
        }
    }

    private UpdateInfo? _newRelease;
    /// <summary>The release newer than the installed one, or null: up to date, never checked, or not one the app can compare.</summary>
    public UpdateInfo? NewRelease
    {
        get => _newRelease;
        set
        {
            if (SetProperty(ref _newRelease, value))
            {
                OnPropertyChanged(nameof(GlyphColorKey));
                OnPropertyChanged(nameof(UpdateAvailable));
                OnPropertyChanged(nameof(UpdateToolTip));
            }
        }
    }

    private string? _version;
    public string? Version
    {
        get => _version;
        set
        {
            if (SetProperty(ref _version, value))
                OnPropertyChanged(nameof(Tooltip));
        }
    }

    private string? _error;
    public string? Error
    {
        get => _error;
        set
        {
            if (SetProperty(ref _error, value))
                OnPropertyChanged(nameof(Tooltip));
        }
    }

    private bool _isWorking;
    public bool IsWorking
    {
        get => _isWorking;
        set => SetProperty(ref _isWorking, value);
    }

    public ToolStatusViewModel(string name) => Name = name;

    /// <summary>Shows "Atualizar" next to the name; a missing tool shows "Instalar" instead.</summary>
    public bool UpdateAvailable => Installed && NewRelease is not null;

    public string GlyphColorKey => !Installed ? "Brush.Error" : UpdateAvailable ? "Brush.Warning" : "Brush.Success";

    public string UpdateToolTip => NewRelease is { } r ? $"{Name} {r.CurrentVersion} → {r.LatestVersion} (com a fila parada)" : "";

    public string Tooltip => Installed
        ? $"{Name} {Version}".Trim()
        : $"{Name}: não instalado{(string.IsNullOrEmpty(Error) ? "" : $" — {Error}")}";

    public void Update(ToolStatus status)
    {
        // Green only when the binary exists and reported a usable version.
        Installed = status.Installed && status.Version is not null;
        Version = status.Version;
        Error = status.Error;
    }
}
