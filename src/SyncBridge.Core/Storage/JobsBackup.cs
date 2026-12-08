using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SyncBridge.Core.Models;

namespace SyncBridge.Core.Storage;

/// <summary>A saved copy of SyncBridge's jobs (and a few app settings). Never holds cloud sign-ins.</summary>
public sealed class JobsBackupFile
{
    public const string FormatName = "SyncBridge jobs backup";

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = 1;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public string Computer { get; set; } = Environment.MachineName;
    public string? AppVersion { get; set; }
    public List<SyncJob> Jobs { get; set; } = new();
    public AppSettings? Settings { get; set; }

    /// <summary>Cloud account names the jobs use; they must be added again (same names) after restoring elsewhere.</summary>
    public List<string> CloudAccounts { get; set; } = new();
}

/// <summary>Writes, finds and reads backups of the jobs.</summary>
public static class JobsBackup
{
    private const int KeepVersions = 10;
    private const string Prefix = "SyncBridge-jobs-";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Documents/SyncBridge Backups: outside the app's own folder, so it survives uninstalling.
    /// On macOS and Linux this is spelled out as ~/Documents, because .NET may report the home folder as
    /// "My Documents" there, and the Mac uninstaller saves its copy in ~/Documents/SyncBridge Backups.
    /// </summary>
    public static string DefaultFolder => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SyncBridge Backups")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "SyncBridge Backups");

    private static string SafeComputer => string.Concat(Environment.MachineName.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));

    /// <summary>Name for a backup saved by hand, e.g. SyncBridge-jobs-ANGEL-2026-11-24.json.</summary>
    public static string SuggestedFileName => $"{Prefix}{SafeComputer}-{DateTime.Now:yyyy-MM-dd}.json";

    public static JobsBackupFile Create(IEnumerable<SyncJob> jobs, AppSettings? settings)
    {
        var list = jobs.Select(j => j.Clone()).ToList();
        var accounts = list.SelectMany(j => new[] { j.Left, j.Right })
            .Select(l => Locations.LocationSpec.Parse(l))
            .Where(s => s.Kind == Locations.LocationKind.Cloud && !string.IsNullOrEmpty(s.Account))
            .Select(s => s.Account!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a).ToList();
        return new JobsBackupFile
        {
            Jobs = list,
            Settings = settings,
            CloudAccounts = accounts,
            AppVersion = typeof(JobsBackup).Assembly.GetName().Version?.ToString(3),
        };
    }

    public static void Save(string path, JobsBackupFile backup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(backup, Json));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>
    /// Reads a backup made by SyncBridge, or a plain jobs.json copied from the app's folder.
    /// Throws InvalidDataException with a readable message if the file is not a jobs backup.
    /// </summary>
    public static JobsBackupFile Read(string path)
    {
        var text = File.ReadAllText(path);
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var jobs = JsonSerializer.Deserialize<List<SyncJob>>(text, Json) ?? new();
                return new JobsBackupFile { Jobs = jobs, CreatedUtc = File.GetLastWriteTimeUtc(path), Computer = "?" };
            }
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("Format", out var f) && f.GetString() == JobsBackupFile.FormatName)
            {
                return JsonSerializer.Deserialize<JobsBackupFile>(text, Json) ?? throw new InvalidDataException("The backup is empty.");
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("This file is damaged or is not a SyncBridge backup: " + ex.Message);
        }
        throw new InvalidDataException("This file is not a SyncBridge jobs backup.");
    }

    /// <summary>
    /// Saves an automatic backup if the job definitions changed since the last one: a "latest" file plus a dated copy,
    /// keeping the newest dated copies. Returns the file written, or null if nothing changed.
    /// </summary>
    public static string? SaveAutomatic(string folder, IReadOnlyList<SyncJob> jobs, AppSettings? settings)
    {
        Directory.CreateDirectory(folder);
        var latest = Path.Combine(folder, $"{Prefix}{SafeComputer}-latest.json");
        var fingerprint = Fingerprint(jobs);
        if (File.Exists(latest))
        {
            try
            {
                if (Fingerprint(Read(latest).Jobs) == fingerprint) return null;
            }
            catch (Exception) { /* unreadable: write a fresh one */ }
        }

        var backup = Create(jobs, settings);
        Save(latest, backup);
        var dated = Path.Combine(folder, $"{Prefix}{SafeComputer}-{DateTime.Now:yyyy-MM-dd_HHmmss}.json");
        Save(dated, backup);

        foreach (var old in Directory.EnumerateFiles(folder, $"{Prefix}{SafeComputer}-????-??-??_??????.json")
                     .OrderByDescending(p => p, StringComparer.Ordinal).Skip(KeepVersions))
        {
            try { File.Delete(old); } catch (Exception) { }
        }
        return latest;
    }

    /// <summary>The newest automatic backup in the folder that holds at least one job (any computer), or null.</summary>
    public static (string Path, JobsBackupFile Backup)? FindLatest(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        (string, JobsBackupFile)? best = null;
        foreach (var file in Directory.EnumerateFiles(folder, Prefix + "*.json"))
        {
            try
            {
                var b = Read(file);
                if (b.Jobs.Count == 0) continue;
                if (best is null || b.CreatedUtc > best.Value.Item2.CreatedUtc) best = (file, b);
            }
            catch (Exception) { /* skip unreadable files */ }
        }
        return best;
    }

    /// <summary>
    /// Adds the backup's jobs to the current ones. A job with the same Id (the same job, restored) replaces the current one.
    /// </summary>
    public static (List<SyncJob> Jobs, int Added, int Replaced) Merge(IEnumerable<SyncJob> current, IEnumerable<SyncJob> restored)
    {
        var result = current.ToList();
        int added = 0, replaced = 0;
        foreach (var job in restored)
        {
            var copy = job.Clone();
            var i = result.FindIndex(j => j.Id == copy.Id);
            if (i >= 0) { result[i] = copy; replaced++; }
            else { result.Add(copy); added++; }
        }
        return (result, added, replaced);
    }

    /// <summary>Hash of what the jobs do, ignoring "last run" details, so routine syncs do not create new backups.</summary>
    internal static string Fingerprint(IEnumerable<SyncJob> jobs)
    {
        var defs = jobs.Select(j =>
        {
            var c = j.Clone();
            c.LastRunUtc = null;
            c.LastRunOk = false;
            c.LastResult = null;
            return c;
        }).ToList();
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(defs, Json));
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}
