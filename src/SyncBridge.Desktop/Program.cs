using Avalonia;
using SyncBridge.Desktop.Services;

namespace SyncBridge.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // "SyncBridge --quit": used by the installer and uninstaller to close the app cleanly.
        if (args.Contains("--quit")) return SingleInstance.QuitRunningCopy(TimeSpan.FromSeconds(20)) ? 0 : 1;

        // "SyncBridge --list-drives": prints the drives the External drive option offers (for troubleshooting).
        if (args.Contains("--list-drives"))
        {
            foreach (var d in Core.Locations.DriveLocator.ListDrives())
                Console.WriteLine($"{d.Name}\t{d.RootPath}\t{(d.IsRemovable ? "removable" : "fixed")}\t{Core.Format.Bytes(d.FreeBytes)} free");
            return 0;
        }

        // Only one copy runs at a time; a second launch just brings the first window forward.
        if (!SingleInstance.TryStart()) return 0;
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        }
        finally
        {
            SingleInstance.Release();
        }
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
