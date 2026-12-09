using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Pixie.Library.Catalog;

namespace Pixie.Library.Tests;

/// <summary>A throw-away folder under %TEMP% with helpers to grow a fake music collection in it.</summary>
public sealed class TempTree : IDisposable
{
    private readonly List<(string Dir, FileSystemRights Rights)> _denied = [];

    public TempTree(string? name = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "pixie-library-tests", (name ?? "t") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public static string FixtureMp3 => Path.Combine(AppContext.BaseDirectory, "Fixtures", "silence.mp3");

    /// <summary>A copy of the 1 s silent MP3 at <paramref name="relative"/> (folders created as needed).</summary>
    public string Mp3(string relative)
    {
        var path = Full(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(FixtureMp3, path, overwrite: true);
        return path;
    }

    /// <summary>A file of <paramref name="bytes"/> arbitrary bytes at <paramref name="relative"/> — any extension, no real content.</summary>
    public string Junk(string relative, int bytes = 64)
    {
        var path = Full(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[bytes];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)(i * 7 + 3);
        File.WriteAllBytes(path, data);
        return path;
    }

    public string Dir(string relative)
    {
        var path = Full(relative);
        Directory.CreateDirectory(path);
        return path;
    }

    public string Full(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Waits (up to a few seconds) for the folder's mtime to differ from <paramref name="previous"/> and says whether it
    /// did. NTFS on a desktop stamps a folder the moment a file inside it is created, deleted or renamed; the GitHub
    /// runner's temp drive stamps it for a create or a delete but was never seen to for a rename (5 s) — there the
    /// incremental scan cannot see a rename and the full scan is the catch-up, so a test about it stands down.
    /// Listing the folder opens and closes a handle on it, which is what publishes a lazy stamp.
    /// </summary>
    public bool WaitForFolderChange(DateTime previous, string relative = "")
    {
        var dir = relative.Length == 0 ? Root : Full(relative);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Directory.GetLastWriteTimeUtc(dir) == previous && DateTime.UtcNow < deadline)
        {
            _ = Directory.EnumerateFileSystemEntries(dir).FirstOrDefault();
            Thread.Sleep(5);
        }
        return Directory.GetLastWriteTimeUtc(dir) != previous;
    }

    /// <summary>
    /// Publishes the folder stamps the test's own writes left pending: lists every folder of the tree (opening a handle is
    /// what publishes a lazy stamp, see <see cref="WaitForFolderChange"/>) until two passes read the same mtimes, for two
    /// seconds at most. A real library is not scanned microseconds after a file lands in it. Without this, on the GitHub
    /// runner the scan could record a folder's old stamp and then publish the new one with its own listing, so "nothing
    /// changed since the scan" came out false — it did on the 1.10.0 release run, in
    /// <c>A_new_source_counts_as_changed_only_when_its_folder_exists</c>. Never seen on a desktop, where NTFS stamps at once.
    /// </summary>
    public void Settle()
    {
        var deadline = DateTime.UtcNow.AddSeconds(2);
        Dictionary<string, DateTime>? previous = null;
        while (true)
        {
            var stamps = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Folders())
            {
                try
                {
                    _ = Directory.EnumerateFileSystemEntries(dir).FirstOrDefault();
                    stamps[dir] = Directory.GetLastWriteTimeUtc(dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // a folder a test made unlistable: nothing to publish there
                }
            }
            if (previous is not null && stamps.Count == previous.Count
                && stamps.All(s => previous.TryGetValue(s.Key, out var before) && before == s.Value))
                return;
            if (DateTime.UtcNow > deadline)
                return;
            previous = stamps;
            Thread.Sleep(5);
        }
    }

    private IEnumerable<string> Folders()
    {
        var pending = new Stack<string>();
        pending.Push(Root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            yield return dir;
            string[] children;
            try
            {
                children = Directory.GetDirectories(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var child in children)
                pending.Push(child);
        }
    }

    /// <summary>Denies the current user the right to list <paramref name="relative"/> (the B5 case: a folder that exists and refuses).</summary>
    public void DenyListing(string relative) => Deny(relative, FileSystemRights.ListDirectory);

    public void AllowListing(string relative) => Allow(relative, FileSystemRights.ListDirectory);

    /// <summary>Denies the current user creating anything in <paramref name="relative"/> (the permission-fallback case: a storage root that refuses a write).</summary>
    public void DenyWriting(string relative) => Deny(relative, FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories);

    private void Deny(string relative, FileSystemRights rights)
    {
        var dir = new DirectoryInfo(Full(relative));
        var security = dir.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(CurrentUser, rights, AccessControlType.Deny));
        dir.SetAccessControl(security);
        _denied.Add((dir.FullName, rights));
    }

    private void Allow(string relative, FileSystemRights rights)
    {
        var dir = new DirectoryInfo(Full(relative));
        var security = dir.GetAccessControl();
        security.RemoveAccessRule(new FileSystemAccessRule(CurrentUser, rights, AccessControlType.Deny));
        dir.SetAccessControl(security);
        _denied.RemoveAll(d => d.Dir == dir.FullName && d.Rights == rights);
    }

    private static SecurityIdentifier CurrentUser => WindowsIdentity.GetCurrent().User!;

    public void Dispose()
    {
        foreach (var (dir, rights) in _denied.ToArray())
        {
            try { Allow(Path.GetRelativePath(Root, dir), rights); } catch { /* best effort */ }
        }
        try { Directory.Delete(Root, recursive: true); } catch { /* best effort */ }
    }
}

/// <summary>A tag reader that remembers what it was asked and answers from a table (or nothing).</summary>
internal sealed class FakeTagReader
{
    public List<string> Calls { get; } = [];
    public Dictionary<string, TagInfo> Answers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Action<string>? OnRead { get; set; }

    public TagInfo? Read(string path)
    {
        Calls.Add(path);
        OnRead?.Invoke(path);
        return Answers.TryGetValue(path, out var info) ? info
            : Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase) ? new TagInfo(Path.GetFileNameWithoutExtension(path), "Fake", null, 1, 128, 0)
            : null;
    }

    public int CallsFor(string path) => Calls.Count(c => c.Equals(path, StringComparison.OrdinalIgnoreCase));
}
