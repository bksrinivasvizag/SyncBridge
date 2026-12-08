using System.Text.Json;
using SyncBridge.Core.Filters;
using SyncBridge.Core.Locations;
using SyncBridge.Core.Rclone;

namespace SyncBridge.Tests;

public class FilterAndLocationTests
{
    [Theory]
    [InlineData("Thumbs.db", true)]
    [InlineData("Photos/2024/Thumbs.db", true)]
    [InlineData("Photos/thumbs.DB", true)]
    [InlineData("$RECYCLE.BIN/x/y.txt", true)]
    [InlineData("Docs/~$report.docx", true)]
    [InlineData("Docs/report.docx", false)]
    [InlineData("AppData/Local/x.txt", true)]
    [InlineData("Users/AppData/x.txt", false)] // anchored rule only matches at the root
    [InlineData("Projects/app/bin/x.dll", true)]
    [InlineData("Projects/app/src/x.cs", false)]
    [InlineData("video.tmp", true)]
    [InlineData(".syncdata/history/a.txt", true)]
    [InlineData("big.iso.syncpart", true)]
    public void Excludes(string path, bool excluded)
    {
        var f = new FilterSet(FilterSet.DefaultExcludes.Concat(["path /AppData", "/Projects/*/bin", "*.tmp"]));
        Assert.Equal(excluded, f.IsExcluded(path));
    }

    [Fact]
    public void Double_star_crosses_folders()
    {
        var f = new FilterSet(["/Media/**/cache"]);
        Assert.True(f.IsExcluded("Media/a/b/cache/file.bin"));
        Assert.False(f.IsExcluded("Other/cache/file.bin"));
    }

    [Fact]
    public void Location_strings_round_trip()
    {
        var drive = LocationSpec.OnDrive("My Passport", "Backups/PC D");
        var parsed = LocationSpec.Parse(drive.ToString());
        Assert.Equal(LocationKind.ExternalDrive, parsed.Kind);
        Assert.Equal("My Passport", parsed.DriveName);
        Assert.Equal("Backups/PC D", parsed.Path);

        var cloud = LocationSpec.Parse("cloud://gdrive/Backups/Radio");
        Assert.Equal(LocationKind.Cloud, cloud.Kind);
        Assert.Equal("gdrive", cloud.Account);
        Assert.Equal("Backups/Radio", cloud.Path);

        var top = LocationSpec.Parse(LocationSpec.InCloud("onedrive", "").ToString());
        Assert.Equal("onedrive", top.Account);
        Assert.Equal("", top.Path);
    }

    [Fact]
    public void Bare_drive_letter_means_whole_drive()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(@"D:\", LocationSpec.Parse("D:").Path);
        Assert.Equal(@"D:\Data", LocationSpec.Parse(@"D:\Data\").Path);
    }

    [Fact]
    public void Rclone_listing_with_nanosecond_times_parses()
    {
        const string json = """
            {"list":[{"Path":"a/b.txt","Name":"b.txt","Size":12,"MimeType":"text/plain","ModTime":"2017-05-31T16:15:57.034468261+01:00","IsDir":false}]}
            """;
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.GetProperty("list").Deserialize<List<RcloneItem>>()!;
        var item = Assert.Single(items);
        Assert.Equal("a/b.txt", item.Path);
        Assert.Equal(new DateTime(2017, 5, 31, 15, 15, 57, DateTimeKind.Utc), item.ModTime.UtcDateTime.AddTicks(-(item.ModTime.UtcDateTime.Ticks % TimeSpan.TicksPerSecond)));
    }
}
