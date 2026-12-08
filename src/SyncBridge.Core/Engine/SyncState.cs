using System.IO.Compression;
using System.Text.Json;
using SyncBridge.Core.Models;

namespace SyncBridge.Core.Engine;

/// <summary>What both sides of one file looked like the last time they were in sync.</summary>
public sealed record StateEntry(long LeftSize, DateTime LeftMtimeUtc, long RightSize, DateTime RightMtimeUtc)
{
    public static StateEntry From(FileEntry left, FileEntry right) =>
        new(left.Size, left.MtimeUtc, right.Size, right.MtimeUtc);
}

/// <summary>
/// The job's memory of the last successful sync. Two-way sync needs it to tell
/// "deleted on the left" apart from "new on the right".
/// </summary>
public sealed class SyncState
{
    public Dictionary<string, StateEntry> Entries { get; init; } = new(PathKey.Comparer);

    /// <summary>The left and right locations this state belongs to. A state for other locations is ignored.</summary>
    public string Left { get; init; } = "";
    public string Right { get; init; } = "";
    public SyncMode Mode { get; init; }
    public DateTime SavedUtc { get; set; }
}

/// <summary>Stores one compressed state file per job.</summary>
public sealed class StateStore(string directory)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private string PathFor(string jobId) => Path.Combine(directory, jobId + ".state.json.gz");

    /// <summary>Loads the state, or returns an empty one if there is none or it was made for different locations or another mode.</summary>
    public SyncState Load(SyncJob job)
    {
        var file = PathFor(job.Id);
        if (!File.Exists(file)) return New(job);
        try
        {
            using var fs = File.OpenRead(file);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            var dto = JsonSerializer.Deserialize<StateDto>(gz, Json);
            if (dto is null || dto.Left != job.Left || dto.Right != job.Right || dto.Mode != job.Mode)
                return New(job);
            var entries = new Dictionary<string, StateEntry>(dto.Entries.Count, PathKey.Comparer);
            foreach (var (k, v) in dto.Entries) entries[k] = v;
            return new SyncState { Entries = entries, Left = dto.Left, Right = dto.Right, Mode = dto.Mode, SavedUtc = dto.SavedUtc };
        }
        catch (Exception)
        {
            // A damaged state file only means the next run behaves like a first run (no deletions propagate).
            return New(job);
        }
    }

    public void Save(SyncJob job, SyncState state)
    {
        Directory.CreateDirectory(directory);
        var file = PathFor(job.Id);
        var tmp = file + ".tmp";
        state.SavedUtc = DateTime.UtcNow;
        var dto = new StateDto
        {
            Left = state.Left,
            Right = state.Right,
            Mode = state.Mode,
            SavedUtc = state.SavedUtc,
            Entries = new Dictionary<string, StateEntry>(state.Entries),
        };
        using (var fs = File.Create(tmp))
        using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
            JsonSerializer.Serialize(gz, dto, Json);
        File.Move(tmp, file, overwrite: true);
    }

    public void Delete(string jobId)
    {
        var file = PathFor(jobId);
        if (File.Exists(file)) File.Delete(file);
    }

    private static SyncState New(SyncJob job) => new() { Left = job.Left, Right = job.Right, Mode = job.Mode };

    private sealed class StateDto
    {
        public string Left { get; set; } = "";
        public string Right { get; set; } = "";
        public SyncMode Mode { get; set; }
        public DateTime SavedUtc { get; set; }
        public Dictionary<string, StateEntry> Entries { get; set; } = new();
    }
}
