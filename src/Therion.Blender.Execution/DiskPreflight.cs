// Disk preflight (BA-B10, doc 04). A rough output-size estimate + a free-space check so a
// long frame-sequence render fails fast with "not enough disk" instead of dying mid-way.
// Pure estimate (unit-tested); the free-space probe is separable so the runner is testable.
//
// Every way of rendering (the app, the folder worker, the render node) checks the disk the same
// way: each stage of a render counts what it writes itself and what the stages after it will
// write (the frames of the later shots of a film, the movie made from the frames), each in the
// folder it goes to, and the needs that land on one volume are added up before that volume's free
// space is compared with them (Check).

namespace Therion.Blender.Execution;

/// <summary>Bytes a render will write into <paramref name="Folder"/> (or a folder that will be made there).</summary>
public readonly record struct DiskNeed(string Folder, long Bytes);

/// <summary>Estimates render output size and checks free disk space.</summary>
public static class DiskPreflight
{
    /// <summary>Extra headroom multiplier over the estimate before a render is allowed.</summary>
    public const double SafetyFactor = 1.5;

    /// <summary>Bytes a PNG frame takes at 1080p: a measured 1.77 MB, rounded up.</summary>
    public const double FrameBytesAt1080p = 2_000_000;

    /// <summary>Least a PNG frame is counted at, however small the picture.</summary>
    public const double MinFrameBytes = 64_000;

    /// <summary>Fixed allowance for the files around the frames (the movie, logs, the job folder).</summary>
    public const long FixedMarginBytes = 32_000_000;

    /// <summary>
    /// A rough upper estimate of bytes the render will write: a frame sequence keeps every
    /// PNG (about 2 MB at 1080p, scaled by pixel count, never under a floor, plus a small
    /// fixed margin), a video is FFmpeg-compressed (light), a single still is one image.
    /// Deliberately generous — the point is to catch "nowhere near enough", not to be exact.
    /// </summary>
    public static long EstimateBytes(int frameCount, int width, int height, OutputKind kind)
    {
        long pixels = Math.Max(1L, width) * Math.Max(1L, height);
        long frames = Math.Max(1, frameCount);
        double perFrame = kind switch
        {
            OutputKind.FrameSequence => PngFrameBytes(pixels),
            OutputKind.Still => PngFrameBytes(pixels),
            OutputKind.Video => pixels * 0.2,             // H.264-ish per frame
            _ => pixels * 0.5,
        };
        long margin = kind is OutputKind.FrameSequence or OutputKind.Still ? FixedMarginBytes : 0;
        return (long)(perFrame * frames) + margin;
    }

    private static double PngFrameBytes(long pixels) =>
        Math.Max(MinFrameBytes, FrameBytesAt1080p * pixels / (1920.0 * 1080.0));

    /// <summary>True when <paramref name="freeBytes"/> comfortably covers the estimate.</summary>
    public static bool IsSufficient(long estimatedBytes, long freeBytes, double safetyFactor = SafetyFactor)
        => freeBytes >= (long)(estimatedBytes * safetyFactor);

    /// <summary>
    /// Whether the volumes of <paramref name="needs"/> have room for them: the needs on one volume
    /// are added up, and each volume's free space (<paramref name="probe"/>, by default
    /// <see cref="TryGetFreeBytes"/>; a volume whose free space is unknown passes) must cover its
    /// sum <see cref="SafetyFactor"/> times. Returns null when they all fit, otherwise why not.
    /// </summary>
    public static string? Check(IEnumerable<DiskNeed> needs, Func<string, long?>? probe = null)
        => Check(needs, probe ?? TryGetFreeBytes, VolumeOf);

    internal static string? Check(IEnumerable<DiskNeed> needs, Func<string, long?> probe, Func<string, string> volumeOf)
    {
        ArgumentNullException.ThrowIfNull(needs);
        var volumes = new List<(string Volume, string Folder, long Bytes)>();
        foreach (var need in needs)
        {
            if (string.IsNullOrWhiteSpace(need.Folder) || need.Bytes <= 0) continue;
            string volume = volumeOf(need.Folder);
            int at = volumes.FindIndex(v => v.Volume == volume);
            if (at < 0) volumes.Add((volume, need.Folder, need.Bytes));
            else volumes[at] = volumes[at] with { Bytes = volumes[at].Bytes + need.Bytes };
        }
        foreach (var (volume, folder, bytes) in volumes)
        {
            if (probe(folder) is { } free && !IsSufficient(bytes, free))
                return volumes.Count == 1
                    ? $"Not enough free disk space: the render needs about {bytes / 1_000_000} MB, but only {free / 1_000_000} MB is free."
                    : $"Not enough free disk space on {volume}: the render needs about {bytes / 1_000_000} MB there, but only {free / 1_000_000} MB is free.";
        }
        return null;
    }

    /// <summary>The volume that holds <paramref name="path"/> (which need not exist yet): on
    /// Windows its root, elsewhere the mount point it lies under. When that cannot be told, the
    /// file system root: needs that cannot be told apart are counted together.</summary>
    public static string VolumeOf(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            if (OperatingSystem.IsWindows()) return (Path.GetPathRoot(full) ?? full).ToUpperInvariant();
            string best = "/";
            foreach (var drive in DriveInfo.GetDrives())
            {
                string root = drive.RootDirectory.FullName;
                if (root.Length > best.Length && Under(full, root)) best = root;
            }
            return best;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Path.GetPathRoot(path) is { Length: > 0 } root ? root : "/";
        }
    }

    private static bool Under(string path, string root)
    {
        string trimmed = root.TrimEnd('/');
        return path == trimmed || path.StartsWith(trimmed + "/", StringComparison.Ordinal);
    }

    /// <summary>Free bytes on the volume that holds <paramref name="path"/>, or null when it
    /// can't be determined (network path, permissions) — in which case the runner proceeds.</summary>
    public static long? TryGetFreeBytes(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            if (OperatingSystem.IsWindows())
            {
                var root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root)) return null;
                return new DriveInfo(root).AvailableFreeSpace;
            }

            // On Unix the path root is always "/", which hides separate mounts (a tmpfs /tmp,
            // a data volume); DriveInfo statvfs()es the name it is given, so hand it the
            // nearest existing directory instead (the job folder may not exist yet).
            string? dir = full;
            while (dir is not null && !Directory.Exists(dir)) dir = Path.GetDirectoryName(dir);
            if (dir is null) return null;
            return new DriveInfo(dir).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
