using System.IO;
using System.Security;
using Microsoft.Win32;

namespace PixieDownloader.Updates;

/// <summary>
/// The entry the installer (<c>installer/PixieDownloader.iss</c>) leaves in "Aplicativos instalados". The app updates
/// itself by swapping its own exe (<see cref="AppUpdater"/>), without running a Setup again, so Windows would go on
/// showing the version that was first installed; at each start the app writes its own there. A portable copy has no
/// entry, and one running beside an installed app is not the copy the entry is about: both leave it alone.
/// </summary>
public static class InstallRegistration
{
    /// <summary>The <c>AppId</c> in the .iss (a test compares them). It must never change.</summary>
    public const string AppId = "{6BC3878D-68BF-4A97-BFD5-FD68F115DA09}";

    /// <summary>Under HKCU, since the install is per user; <c>_is1</c> is Inno Setup's suffix.</summary>
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId + "_is1";

    /// <summary>Makes the entry say <paramref name="version"/> when it is about this exe's folder. True when it wrote something. Never throws.</summary>
    public static bool Sync(string exePath, string version) => Sync(Registry.CurrentUser, UninstallKey, exePath, version);

    internal static bool Sync(RegistryKey root, string keyPath, string exePath, string version)
    {
        try
        {
            using var key = root.OpenSubKey(keyPath, writable: true);
            if (key?.GetValue("InstallLocation") is not string { Length: > 0 } location || !SameFolder(location, Path.GetDirectoryName(exePath)))
                return false;
            if (key.GetValue("DisplayVersion") as string == version)
                return false;
            key.SetValue("DisplayVersion", version);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            return false;   // a label in the Windows settings; not worth a word to the user
        }
    }

    private static bool SameFolder(string a, string? b) =>
        b is not null && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim('"')));
}
