using System.Text.Json;
using System.Text.Json.Serialization;
using SyncBridge.Core.Locations;
using SyncBridge.Core.Models;
using SyncBridge.Core.Storage;

namespace SyncBridge.Tests;

public sealed class JobsBackupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "syncbridge-backup", Guid.NewGuid().ToString("N")[..8]);

    public JobsBackupTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (Exception) { }
    }

    private static List<SyncJob> SampleJobs() =>
    [
        new SyncJob { Id = "aaa", Name = "Photos to Scandisk", Left = @"D:\Photos", Right = LocationSpec.OnDrive("Scandisk", "Backup").ToString(), Mode = SyncMode.Backup },
        new SyncJob { Id = "bbb", Name = "Shared with Mac", Left = @"D:\Shared", Right = LocationSpec.InCloud("onedrive", "Shared").ToString(), Mode = SyncMode.TwoWay },
    ];

    [Fact]
    public void Backup_round_trip_keeps_jobs_and_lists_cloud_accounts()
    {
        var path = Path.Combine(_dir, "manual.json");
        JobsBackup.Save(path, JobsBackup.Create(SampleJobs(), new AppSettings { LogDays = 7 }));

        var back = JobsBackup.Read(path);
        Assert.Equal(2, back.Jobs.Count);
        Assert.Equal("Photos to Scandisk", back.Jobs[0].Name);
        Assert.Equal(SyncMode.TwoWay, back.Jobs[1].Mode);
        Assert.Equal(["onedrive"], back.CloudAccounts);
        Assert.Equal(7, back.Settings!.LogDays);
        Assert.DoesNotContain("token", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_plain_jobs_json_copied_from_the_app_folder_can_be_restored()
    {
        var path = Path.Combine(_dir, "SyncBridge-jobs-before-uninstall-2026-11-24_120000.json");
        var json = JsonSerializer.Serialize(SampleJobs(), new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } });
        File.WriteAllText(path, json);
        var back = JobsBackup.Read(path);
        Assert.Equal(2, back.Jobs.Count);
    }

    [Fact]
    public void Other_files_are_refused_with_a_clear_message()
    {
        var path = Path.Combine(_dir, "notes.json");
        File.WriteAllText(path, """{"hello":"world"}""");
        var ex = Assert.Throws<InvalidDataException>(() => JobsBackup.Read(path));
        Assert.Contains("not a SyncBridge", ex.Message);
    }

    [Fact]
    public void Automatic_backup_only_writes_when_jobs_really_change()
    {
        var jobs = SampleJobs();
        Assert.NotNull(JobsBackup.SaveAutomatic(_dir, jobs, null));
        var count = Directory.GetFiles(_dir).Length;
        Assert.Equal(2, count); // latest + one dated copy

        // A sync only updates "last run" details: no new backup.
        jobs[0].LastRunUtc = DateTime.UtcNow;
        jobs[0].LastResult = "Copied 3 files";
        Assert.Null(JobsBackup.SaveAutomatic(_dir, jobs, null));

        // Editing a job does make one.
        jobs[1].Excludes.Add("*.tmp");
        Assert.NotNull(JobsBackup.SaveAutomatic(_dir, jobs, null));
        Assert.Contains("*.tmp", JobsBackup.Read(Directory.GetFiles(_dir, "*-latest.json").Single()).Jobs[1].Excludes);
    }

    [Fact]
    public void Automatic_backup_keeps_only_the_newest_ten_versions()
    {
        var computer = string.Concat(Environment.MachineName.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'));
        for (var i = 0; i < 12; i++)
            JobsBackup.Save(Path.Combine(_dir, $"SyncBridge-jobs-{computer}-2020-01-{i + 1:00}_120000.json"), JobsBackup.Create(SampleJobs(), null));
        JobsBackup.SaveAutomatic(_dir, [new SyncJob { Name = "new" }], null);
        Assert.Equal(10, Directory.GetFiles(_dir, $"SyncBridge-jobs-{computer}-????-??-??_??????.json").Length);
        Assert.False(File.Exists(Path.Combine(_dir, $"SyncBridge-jobs-{computer}-2020-01-01_120000.json")), "oldest removed");
    }

    [Fact]
    public void Finds_the_newest_backup_that_has_jobs()
    {
        var older = JobsBackup.Create(SampleJobs(), null);
        older.CreatedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        JobsBackup.Save(Path.Combine(_dir, "SyncBridge-jobs-PC-2026-01-01_000000.json"), older);
        var empty = JobsBackup.Create([], null);
        JobsBackup.Save(Path.Combine(_dir, "SyncBridge-jobs-PC-latest.json"), empty);

        var found = JobsBackup.FindLatest(_dir);
        Assert.NotNull(found);
        Assert.Equal(2, found!.Value.Backup.Jobs.Count);
        Assert.Null(JobsBackup.FindLatest(Path.Combine(_dir, "missing")));
    }

    [Fact]
    public void Restore_adds_new_jobs_and_replaces_the_same_job()
    {
        var current = new List<SyncJob> { new() { Id = "aaa", Name = "Old name" }, new() { Id = "zzz", Name = "Only here" } };
        var (merged, added, replaced) = JobsBackup.Merge(current, SampleJobs());
        Assert.Equal(1, added);
        Assert.Equal(1, replaced);
        Assert.Equal(3, merged.Count);
        Assert.Equal("Photos to Scandisk", merged.Single(j => j.Id == "aaa").Name);
        Assert.Contains(merged, j => j.Id == "zzz");
    }
}
