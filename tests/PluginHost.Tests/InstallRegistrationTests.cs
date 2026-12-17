using System.IO;
using Microsoft.Win32;
using PixieDownloader.Updates;

namespace PluginHost.Tests;

/// <summary>
/// The version the app keeps up to date in "Aplicativos instalados", against a throwaway key under HKCU with the values
/// Inno Setup writes. The real uninstall key is never touched.
/// </summary>
public sealed class InstallRegistrationTests : IDisposable
{
    private const string Folder = @"C:\Users\someone\AppData\Local\Programs\PixieDownloader";
    private const string Exe = Folder + @"\PixieDownloader.exe";

    private readonly string _keyPath = @"Software\PixieDownloader.Tests\" + Guid.NewGuid().ToString("N");

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);

    private void Installed(string? location, string version = "1.11.0")
    {
        using var key = Registry.CurrentUser.CreateSubKey(_keyPath);
        key.SetValue("DisplayVersion", version);
        if (location is not null)
            key.SetValue("InstallLocation", location);
    }

    private string? DisplayVersion()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
        return key?.GetValue("DisplayVersion") as string;
    }

    private bool Sync(string exe, string version) => InstallRegistration.Sync(Registry.CurrentUser, _keyPath, exe, version);

    [Theory]
    [InlineData(Folder + @"\")]                  // what Inno Setup writes
    [InlineData(Folder)]
    [InlineData("\"" + Folder + "\"")]
    [InlineData(@"c:\users\SOMEONE\appdata\local\programs\pixiedownloader\")]
    public void The_installed_app_writes_its_own_version(string location)
    {
        Installed(location);

        Assert.True(Sync(Exe, "1.12.0"));
        Assert.Equal("1.12.0", DisplayVersion());
        Assert.False(Sync(Exe, "1.12.0"));   // already right: nothing to write
    }

    [Fact]
    public void A_portable_copy_leaves_the_installed_ones_entry_alone()
    {
        Installed(Folder + @"\");

        Assert.False(Sync(@"D:\Pixie\PixieDownloader.exe", "1.12.0"));
        Assert.False(Sync(Folder + @"2\PixieDownloader.exe", "1.12.0"));
        Assert.Equal("1.11.0", DisplayVersion());
    }

    [Fact]
    public void Without_an_entry_nothing_is_created()
    {
        Assert.False(Sync(Exe, "1.12.0"));
        Assert.Null(DisplayVersion());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bad\0path")]
    public void An_entry_that_does_not_say_where_is_left_alone(string? location)
    {
        Installed(location);

        Assert.False(Sync(Exe, "1.12.0"));
        Assert.Equal("1.11.0", DisplayVersion());
    }

    [Fact]
    public void The_installer_and_the_app_agree_on_the_id_and_the_mutex()
    {
        var repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "PixieDownloader.slnx")))
            repo = Path.GetDirectoryName(repo) ?? throw new InvalidOperationException("the tests run outside the repository");
        var iss = File.ReadAllText(Path.Combine(repo, "installer", "PixieDownloader.iss"));
        var app = File.ReadAllText(Path.Combine(repo, "src", "PixieDownloader", "App.xaml.cs"));

        Assert.Contains($"#define AppGuid \"{InstallRegistration.AppId.Trim('{', '}')}\"", iss);
        Assert.Contains("AppId={{{#AppGuid}}", iss);   // "{{" is how the .iss writes a literal brace
        Assert.Contains("\"PixieDownloader.SingleInstance.v1\"", app);
        Assert.Contains("AppMutex=PixieDownloader.SingleInstance.v1", iss);
    }
}
