using SyncBridge.Core.FileSystems;
using SyncBridge.Core.Rclone;

namespace SyncBridge.Core.Locations;

/// <summary>A location that cannot be used right now (drive unplugged, rclone missing, …).</summary>
public sealed class LocationUnavailableException(string message) : Exception(message);

/// <summary>Turns a saved location string into something the engine can read and write.</summary>
public sealed class LocationResolver(RcloneHost rclone)
{
    public RcloneHost Rclone => rclone;

    public ISyncFileSystem Open(string location) => Open(LocationSpec.Parse(location));

    public ISyncFileSystem Open(LocationSpec spec)
    {
        switch (spec.Kind)
        {
            case LocationKind.Folder:
                if (string.IsNullOrWhiteSpace(spec.Path)) throw new LocationUnavailableException("No folder chosen.");
                return new LocalFileSystem(spec.Path, spec.Path, rclone);

            case LocationKind.ExternalDrive:
                var root = DriveLocator.FindDriveRoot(spec.DriveName ?? "")
                           ?? throw new LocationUnavailableException($"External drive “{spec.DriveName}” is not connected.");
                var full = spec.Path.Length == 0 ? root : Path.Combine(root, spec.Path.Replace('/', Path.DirectorySeparatorChar));
                return new LocalFileSystem(full, spec.Describe(), rclone);

            case LocationKind.Cloud:
                if (!rclone.IsAvailable)
                    throw new LocationUnavailableException("rclone is needed for cloud folders. Open Cloud accounts to set it up.");
                return new RcloneFileSystem(rclone, spec.Account ?? "", spec.Path, spec.Describe());

            default:
                throw new LocationUnavailableException("Unknown location type.");
        }
    }

    /// <summary>True if the location can be reached right now without network calls (used by auto-run).</summary>
    public static bool IsPresent(LocationSpec spec) => spec.Kind switch
    {
        LocationKind.ExternalDrive => DriveLocator.FindDriveRoot(spec.DriveName ?? "") is not null,
        LocationKind.Folder => Directory.Exists(spec.Path),
        _ => true,
    };
}
