// The temporary folder of one "build the project as it was", under the user's own cache folder. A lock
// file in it stays open while the folder is in use, so the clean-up at start removes only what no
// running ThIDE holds, however long another window has been open.

using System;
using System.IO;
using Therion.Blender.Execution;

namespace ThIDE.Services;

public sealed class PastBuildFolder : IDisposable
{
    private const string LockName = ".lock";
    private readonly string _folder;
    private FileStream? _lock;

    private PastBuildFolder(string folder, FileStream held) => (_folder, _lock) = (folder, held);

    public static string DefaultRoot => PrivateFolders.Of("past-builds");

    /// <summary>The folder for the project's files.</summary>
    public string Copy => Path.Combine(_folder, "copy");

    public static PastBuildFolder Create(string root)
    {
        PrivateFolders.Ensure(root, tighten: true);
        var folder = Path.Combine(root, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(folder);
        return new PastBuildFolder(folder, Hold(folder));
    }

    private static FileStream Hold(string folder) =>
        new(Path.Combine(folder, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    public void Dispose()
    {
        if (_lock is null) return;
        _lock.Dispose();
        _lock = null;
        Delete(_folder);
    }

    /// <summary>Removes the folders no ThIDE is using. Returns how many.</summary>
    public static int RemoveLeftovers(string root)
    {
        if (!Directory.Exists(root)) return 0;
        var removed = 0;
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            try
            {
                // Made a moment ago, and its lock file not there yet.
                if (!File.Exists(Path.Combine(folder, LockName)) && DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) < TimeSpan.FromHours(1)) continue;
                Hold(folder).Dispose();
                if (Delete(folder)) removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* in use, or next time */ }
        }
        return removed;
    }

    private static bool Delete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }   // a viewer has a file open: the next start
    }
}
