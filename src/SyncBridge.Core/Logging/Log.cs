using SyncBridge.Core.Models;

namespace SyncBridge.Core;

public enum LogLevel { Detail, Info, Warning, Error }

public sealed record LogLine(DateTime Time, string JobId, string JobName, LogLevel Level, string Message)
{
    public string Text => $"{Time:HH:mm:ss}  {Message}";
}

public interface ILog
{
    void Write(SyncJob job, LogLevel level, string message);
}

public static class LogExtensions
{
    public static void Detail(this ILog log, SyncJob job, string m) => log.Write(job, LogLevel.Detail, m);
    public static void Info(this ILog log, SyncJob job, string m) => log.Write(job, LogLevel.Info, m);
    public static void Warn(this ILog log, SyncJob job, string m) => log.Write(job, LogLevel.Warning, m);
    public static void Error(this ILog log, SyncJob job, string m) => log.Write(job, LogLevel.Error, m);
}

/// <summary>Writes one log file per job per day, and forwards each line to listeners (the window).</summary>
public sealed class FileLog(string directory) : ILog
{
    private readonly object _lock = new();
    public event Action<LogLine>? LineWritten;

    public void Write(SyncJob job, LogLevel level, string message)
    {
        var line = new LogLine(DateTime.Now, job.Id, job.Name, level, message);
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(directory);
                var file = Path.Combine(directory, $"{Safe(job.Name)}-{job.Id}-{line.Time:yyyy-MM-dd}.log");
                var tag = level switch { LogLevel.Warning => "WARN ", LogLevel.Error => "ERROR", LogLevel.Detail => "     ", _ => "INFO " };
                File.AppendAllText(file, $"{line.Time:yyyy-MM-dd HH:mm:ss} {tag} {message}{Environment.NewLine}");
            }
        }
        catch (Exception) { /* logging must never break a sync */ }
        LineWritten?.Invoke(line);
    }

    /// <summary>Deletes log files older than the given number of days.</summary>
    public void Prune(int days)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var f in Directory.EnumerateFiles(directory, "*.log"))
        {
            try { if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-days)) File.Delete(f); }
            catch (Exception) { }
        }
    }

    private static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}

/// <summary>Sends log lines to the console (used by the command-line tool and tests).</summary>
public sealed class ConsoleLog(bool verbose) : ILog
{
    public void Write(SyncJob job, LogLevel level, string message)
    {
        if (level == LogLevel.Detail && !verbose) return;
        var prefix = level switch { LogLevel.Warning => "warning: ", LogLevel.Error => "error: ", _ => "" };
        Console.WriteLine(prefix + message);
    }
}
