using SyncBridge.Core;
using SyncBridge.Core.Engine;
using SyncBridge.Core.Locations;
using SyncBridge.Core.Rclone;
using SyncBridge.Core.Storage;

namespace SyncBridge.Desktop.Services;

/// <summary>Everything the app shares: storage, rclone, the sync engine and the log.</summary>
public sealed class AppServices : IAsyncDisposable
{
    public AppServices()
    {
        Paths = new AppPaths();
        Store = new JobStore(Paths);
        Settings = Store.LoadSettings();
        Rclone = new RcloneHost(Settings.RclonePath, Paths.LogDir);
        Resolver = new LocationResolver(Rclone);
        States = new StateStore(Paths.StateDir);
        Log = new FileLog(Paths.LogDir);
        Runner = new SyncRunner(Resolver, States, Log);
        Log.Prune(Math.Max(1, Settings.LogDays));
    }

    public AppPaths Paths { get; }
    public JobStore Store { get; }
    public AppSettings Settings { get; }
    public RcloneHost Rclone { get; }
    public LocationResolver Resolver { get; }
    public StateStore States { get; }
    public FileLog Log { get; }
    public SyncRunner Runner { get; }

    public void SaveSettings() => Store.SaveSettings(Settings);

    public ValueTask DisposeAsync() => Rclone.DisposeAsync();
}
