using SyncBridge.Core.Rclone;

namespace SyncBridge.Core.Locations;

public enum LocationKind
{
    /// <summary>A folder on this computer or a network path.</summary>
    Folder,
    /// <summary>A folder on an external drive, found by the drive's name so a changed drive letter does not matter.</summary>
    ExternalDrive,
    /// <summary>A folder in a cloud account configured in rclone.</summary>
    Cloud,
}

/// <summary>
/// Where one side of a job lives. Stored in jobs as a single string:
/// <list type="bullet">
/// <item><c>D:\Photos</c> or <c>/Users/me/Photos</c>: a folder</item>
/// <item><c>drive://My Passport/Backups/Photos</c>: a folder on the external drive named "My Passport"</item>
/// <item><c>cloud://gdrive/Backups/Photos</c>: a folder in the rclone account "gdrive"</item>
/// </list>
/// </summary>
public sealed record LocationSpec(LocationKind Kind, string Path, string? DriveName = null, string? Account = null)
{
    private const string DrivePrefix = "drive://";
    private const string CloudPrefix = "cloud://";

    public static LocationSpec Folder(string path) => new(LocationKind.Folder, NormaliseFolder(path));
    public static LocationSpec OnDrive(string driveName, string subPath) => new(LocationKind.ExternalDrive, Clean(subPath), driveName);
    public static LocationSpec InCloud(string account, string path) => new(LocationKind.Cloud, Clean(path), Account: account);

    public static LocationSpec Parse(string value)
    {
        value = value.Trim();
        if (value.StartsWith(DrivePrefix, StringComparison.OrdinalIgnoreCase))
        {
            var (name, rest) = SplitFirst(value[DrivePrefix.Length..]);
            return OnDrive(Uri.UnescapeDataString(name), rest);
        }
        if (value.StartsWith(CloudPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var (name, rest) = SplitFirst(value[CloudPrefix.Length..]);
            return InCloud(Uri.UnescapeDataString(name), rest);
        }
        return Folder(value);
    }

    public override string ToString() => Kind switch
    {
        LocationKind.ExternalDrive => $"{DrivePrefix}{Uri.EscapeDataString(DriveName ?? "")}/{Path}",
        LocationKind.Cloud => $"{CloudPrefix}{Uri.EscapeDataString(Account ?? "")}/{Path}",
        _ => Path,
    };

    /// <summary>Short description for the interface.</summary>
    public string Describe(IReadOnlyList<CloudAccount>? accounts = null) => Kind switch
    {
        LocationKind.ExternalDrive => $"External drive “{DriveName}”" + (Path.Length > 0 ? $" › {Path.Replace("/", " › ")}" : ""),
        LocationKind.Cloud => (accounts?.FirstOrDefault(a => a.Name == Account)?.Display ?? $"Cloud ({Account})")
                              + (Path.Length > 0 ? $" › {Path.Replace("/", " › ")}" : " › (top folder)"),
        _ => Path,
    };

    public bool IsEmpty => Kind switch
    {
        LocationKind.ExternalDrive => string.IsNullOrWhiteSpace(DriveName),
        LocationKind.Cloud => string.IsNullOrWhiteSpace(Account),
        _ => string.IsNullOrWhiteSpace(Path),
    };

    private static (string First, string Remainder) SplitFirst(string s)
    {
        var i = s.IndexOf('/');
        return i < 0 ? (s, "") : (s[..i], s[(i + 1)..]);
    }

    private static string Clean(string p) => p.Replace('\\', '/').Trim('/');

    private static string NormaliseFolder(string path)
    {
        path = path.Trim().Trim('"');
        if (path.Length == 0) return path;
        // "D:" alone means "current folder on D:" to Windows; the person means the whole drive.
        if (OperatingSystem.IsWindows() && path.Length == 2 && path[1] == ':') return path + "\\";
        if (path.Length > 3 && (path.EndsWith('\\') || path.EndsWith('/'))) path = path.TrimEnd('\\', '/');
        return path;
    }
}
