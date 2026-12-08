namespace SyncBridge.Core.Locations;

/// <summary>A connected drive that a job can use.</summary>
public sealed record DriveCandidate(string Name, string RootPath, long TotalBytes, long FreeBytes, bool IsRemovable)
{
    public string Display =>
        $"{Name}  ({RootPath.TrimEnd('\\', '/')}{(TotalBytes > 0 ? $", {Format.Bytes(FreeBytes)} free of {Format.Bytes(TotalBytes)}" : "")})";
}

/// <summary>Finds external drives by name on Windows (drive label) and macOS (/Volumes/&lt;name&gt;).</summary>
public static class DriveLocator
{
    /// <summary>Drives other than the system drive. USB hard disks often report as "fixed", so those are included too.</summary>
    public static IReadOnlyList<DriveCandidate> ListDrives()
    {
        var result = new List<DriveCandidate>();
        if (OperatingSystem.IsWindows())
        {
            var systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    if (d.DriveType is not (DriveType.Removable or DriveType.Fixed)) continue;
                    if (d.RootDirectory.FullName.Equals(systemRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    var name = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name.TrimEnd('\\') : d.VolumeLabel;
                    result.Add(new DriveCandidate(name, d.RootDirectory.FullName, d.TotalSize, d.AvailableFreeSpace,
                        d.DriveType == DriveType.Removable));
                }
                catch (Exception) { /* drive vanished while we looked */ }
            }
        }
        else
        {
            var roots = OperatingSystem.IsMacOS()
                ? new[] { "/Volumes" }
                : new[] { $"/media/{Environment.UserName}", $"/run/media/{Environment.UserName}", "/mnt" };
            foreach (var root in roots.Where(Directory.Exists))
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    var info = new DirectoryInfo(dir);
                    if (info.LinkTarget is not null) continue; // "/Volumes/Macintosh HD" points back to "/"
                    if (!IsWritable(dir)) continue;             // opened app disk images, Recovery

                    long total = 0, free = 0;
                    try
                    {
                        var di = new DriveInfo(dir);
                        total = di.TotalSize;
                        free = di.AvailableFreeSpace;
                    }
                    catch (Exception) { }
                    result.Add(new DriveCandidate(info.Name, dir, total, free, true));
                }
            }
        }
        return result;
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "access", SetLastError = true)]
    private static extern int Access(string path, int mode);

    /// <summary>False for read-only volumes such as opened disk images (macOS/Linux only).</summary>
    private static bool IsWritable(string dir)
    {
        try { return Access(dir, 2 /* W_OK */) == 0; }
        catch (Exception) { return true; } // if the check itself fails, show the volume
    }

    /// <summary>Root path of the connected drive with this name, or null if it is not connected.</summary>
    public static string? FindDriveRoot(string driveName)
    {
        var drives = ListDrives();
        var match = drives.FirstOrDefault(d => d.Name.Equals(driveName, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match.RootPath;

        // Drives without a label are stored by letter ("E:").
        if (OperatingSystem.IsWindows() && driveName.Length == 2 && driveName[1] == ':' && Directory.Exists(driveName + "\\"))
            return driveName + "\\";
        return null;
    }

    /// <summary>If <paramref name="path"/> is on a non-system drive, returns that drive and the path inside it.</summary>
    public static (DriveCandidate Drive, string SubPath)? DriveFor(string path)
    {
        var full = Path.GetFullPath(path);
        foreach (var d in ListDrives().OrderByDescending(d => d.RootPath.Length))
        {
            var root = d.RootPath.EndsWith(Path.DirectorySeparatorChar) ? d.RootPath : d.RootPath + Path.DirectorySeparatorChar;
            if (full.Equals(d.RootPath.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
                full.Equals(root, StringComparison.OrdinalIgnoreCase))
                return (d, "");
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return (d, full[root.Length..].Replace('\\', '/'));
        }
        return null;
    }
}
