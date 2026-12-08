using System.Diagnostics;

namespace SyncBridge.Desktop.Services;

/// <summary>Small operating-system helpers: open folders and links, start at login, open a terminal.</summary>
public static class Platform
{
    public static string SystemName => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";

    public static void Open(string pathOrUrl)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo(pathOrUrl) { UseShellExecute = true });
            else
                Process.Start(OperatingSystem.IsMacOS() ? "open" : "xdg-open", [pathOrUrl]);
        }
        catch (Exception) { /* nothing sensible to do */ }
    }

    /// <summary>Opens a terminal window running a command, so the person can answer its questions.</summary>
    public static void OpenTerminal(string exe, params string[] args)
    {
        var quoted = string.Join(" ", new[] { exe }.Concat(args).Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo("cmd.exe", $"/k \"{quoted}\"") { UseShellExecute = true });
        }
        else if (OperatingSystem.IsMacOS())
        {
            var script = Path.Combine(Path.GetTempPath(), $"syncbridge-{Guid.NewGuid():N}.command");
            File.WriteAllText(script, "#!/bin/sh\n" + quoted.Replace("\"", "'") + "\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Process.Start("open", [script]);
        }
        else
        {
            Process.Start("x-terminal-emulator", ["-e", quoted]);
        }
    }
}

/// <summary>Starts SyncBridge (minimised to the tray) when the person signs in.</summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SyncBridge";
    private const string MacLabel = "com.syncbridge.app";

    private static string MacPlist =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", MacLabel + ".plist");

    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    public static bool IsEnabled()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        return OperatingSystem.IsMacOS() && File.Exists(MacPlist);
    }

    public static void SetEnabled(bool enabled)
    {
        var exe = Environment.ProcessPath ?? "";
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue(ValueName, $"\"{exe}\" --minimized");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (!enabled)
            {
                if (File.Exists(MacPlist)) File.Delete(MacPlist);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(MacPlist)!);
            File.WriteAllText(MacPlist, $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0">
                <dict>
                  <key>Label</key><string>{MacLabel}</string>
                  <key>ProgramArguments</key>
                  <array><string>{System.Security.SecurityElement.Escape(exe)}</string><string>--minimized</string></array>
                  <key>RunAtLoad</key><true/>
                </dict>
                </plist>
                """);
        }
    }
}
