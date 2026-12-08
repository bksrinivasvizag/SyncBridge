using SyncBridge.Core.Rclone;

namespace SyncBridge.Tests;

/// <summary>How SyncBridge answers rclone's account-setup questions.</summary>
public class RcloneSetupTests
{
    // The drive list Microsoft returned for a real personal OneDrive account (IDs shortened).
    private static readonly (string Value, string Help)[] PersonalDrives =
    [
        ("b!VKph1", "AEEE102E-CFF8-4E2A-89C6-03841FF83500 (personal)"),
        ("b!VKph2", "2974e5ed-d5e3-4e02-ab10-ae3d0d18680d (personal)"),
        ("4B05001", "Bundles_b896e2bb7ca3447691823a44c4ad6ad7 (personal)"),
        ("b!VKph3", "C022FB8E-9907-45F9-BF47-A403283F090E (personal)"),
        ("4B05002", "OneDrive (personal)"),
        ("b!VKph4", "ODCMetadataArchive (personal)"),
    ];

    [Fact]
    public void Picks_the_drive_named_OneDrive_not_the_first_system_drive()
    {
        Assert.Equal("4B05002", RcloneHost.PickDrive(PersonalDrives, "b!VKph1"));
    }

    [Fact]
    public void Business_drive_with_another_name_beats_system_drives()
    {
        (string, string)[] drives = [("x1", "ODCMetadataArchive (business)"), ("x2", "Documents (business)")];
        Assert.Equal("x2", RcloneHost.PickDrive(drives, "x1"));
    }

    [Fact]
    public void Only_system_drives_falls_back_to_rclone_default()
    {
        (string, string)[] drives = [("x1", "ODCMetadataArchive (personal)"), ("x2", "Bundles_abc (personal)")];
        Assert.Equal("x2", RcloneHost.PickDrive(drives, "x2"));
    }

    [Fact]
    public void Parses_a_drive_question_and_answers_it()
    {
        const string json = """
            {"State":"*oauth-done,choose_type_done,,","Option":{"Name":"config_driveid","Help":"Select drive you want to use",
             "Default":"b!VKph1","Examples":[{"Value":"b!VKph1","Help":"ODCMetadataArchive (personal)"},
             {"Value":"4B05002","Help":"OneDrive (personal)"}],"Required":false},"Error":""}
            """;
        var q = RcloneHost.ParseQuestion(json)!;
        Assert.Equal("config_driveid", q.OptionName);
        Assert.Equal(2, q.Examples.Count);
        Assert.Equal("4B05002", RcloneHost.ChooseAnswer(q));
    }

    [Fact]
    public void Yes_no_questions_take_rclone_default()
    {
        var q = RcloneHost.ParseQuestion("""{"State":"s1","Option":{"Name":"config_drive_ok","Default":true,"Required":false},"Error":""}""")!;
        Assert.Equal("true", RcloneHost.ChooseAnswer(q));
    }

    [Fact]
    public void Required_question_without_default_cannot_be_answered()
    {
        var q = RcloneHost.ParseQuestion("""{"State":"s1","Option":{"Name":"client_secret","Default":null,"Required":true},"Error":""}""")!;
        Assert.Null(RcloneHost.ChooseAnswer(q));
    }
}
