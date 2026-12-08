using System.Text.Json;
using System.Text.Json.Serialization;
using SyncBridge.Core.Models;

namespace SyncBridge.Core.Storage;

/// <summary>Where SyncBridge keeps its jobs, state and logs on each operating system.</summary>
public sealed class AppPaths
{
    public AppPaths(string? dataDirOverride = null)
    {
        DataDir = dataDirOverride ?? DefaultDataDir();
        Directory.CreateDirectory(DataDir);
    }

    public string DataDir { get; }
    public string JobsFile => Path.Combine(DataDir, "jobs.json");
    public string SettingsFile => Path.Combine(DataDir, "settings.json");
    public string StateDir => Path.Combine(DataDir, "state");
    public string LogDir => Path.Combine(DataDir, "logs");

    private static string DefaultDataDir()
    {
        var env = Environment.GetEnvironmentVariable("SYNCBRIDGE_DATA");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SyncBridge");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "Application Support", "SyncBridge");
        return Path.Combine(home, ".local", "share", "SyncBridge");
    }
}

public sealed class AppSettings
{
    public string? RclonePath { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool AutoSyncPaused { get; set; }
    public int LogDays { get; set; } = 30;

    /// <summary>Save a copy of the jobs whenever they change.</summary>
    public bool AutoBackup { get; set; } = true;

    /// <summary>Where automatic backups go; null means Documents/SyncBridge Backups.</summary>
    public string? BackupFolder { get; set; }

    /// <summary>The automatic backup the person chose not to restore at start-up (so they are not asked again).</summary>
    public DateTime? DismissedRestoreUtc { get; set; }

    [JsonIgnore]
    public string EffectiveBackupFolder => string.IsNullOrWhiteSpace(BackupFolder) ? JobsBackup.DefaultFolder : BackupFolder;
}

/// <summary>Reads and writes jobs.json and settings.json.</summary>
public sealed class JobStore(AppPaths paths)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _lock = new();

    public List<SyncJob> LoadJobs()
    {
        lock (_lock)
        {
            if (!File.Exists(paths.JobsFile)) return new();
            try
            {
                return JsonSerializer.Deserialize<List<SyncJob>>(File.ReadAllText(paths.JobsFile), Json) ?? new();
            }
            catch (JsonException)
            {
                // Keep the damaged file for inspection rather than overwrite it.
                File.Copy(paths.JobsFile, paths.JobsFile + $".damaged-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
                return new();
            }
        }
    }

    public void SaveJobs(IEnumerable<SyncJob> jobs) => WriteAtomic(paths.JobsFile, JsonSerializer.Serialize(jobs.ToList(), Json));

    public AppSettings LoadSettings()
    {
        lock (_lock)
        {
            try
            {
                return File.Exists(paths.SettingsFile)
                    ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(paths.SettingsFile), Json) ?? new()
                    : new();
            }
            catch (JsonException) { return new(); }
        }
    }

    public void SaveSettings(AppSettings settings) => WriteAtomic(paths.SettingsFile, JsonSerializer.Serialize(settings, Json));

    private void WriteAtomic(string file, string content)
    {
        lock (_lock)
        {
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, content);
            File.Move(tmp, file, overwrite: true);
        }
    }
}
