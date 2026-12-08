using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncBridge.Core.Locations;
using SyncBridge.Core.Rclone;

namespace SyncBridge.Desktop.ViewModels;

public sealed record DriveOption(string Name, string Display, bool Connected, bool Removable = false);

/// <summary>Edits one side of a job: a folder, a folder on an external drive, or a cloud folder.</summary>
public partial class LocationEditorViewModel : ObservableObject
{
    private readonly RcloneHost _rclone;

    public LocationEditorViewModel(string title, RcloneHost rclone, string location, IReadOnlyList<CloudAccount> accounts)
    {
        _title = title;
        _rclone = rclone;
        foreach (var a in accounts) Accounts.Add(a);

        var spec = string.IsNullOrWhiteSpace(location) ? LocationSpec.Folder("") : LocationSpec.Parse(location);
        switch (spec.Kind)
        {
            case LocationKind.ExternalDrive:
                _kind = LocationKind.ExternalDrive;
                _subPath = spec.Path;
                RefreshDrives(spec.DriveName);
                break;
            case LocationKind.Cloud:
                _kind = LocationKind.Cloud;
                _cloudPath = spec.Path;
                _selectedAccount = Accounts.FirstOrDefault(a => a.Name == spec.Account)
                                   ?? (spec.Account is null ? null : AddMissingAccount(spec.Account));
                RefreshDrives(null);
                break;
            default:
                _folderPath = spec.Path;
                RefreshDrives(null);
                break;
        }
    }

    public IPickers? Pickers { get; set; }

    /// <summary>Raised when the person picks a folder, so the job name can be suggested.</summary>
    public event Action<string>? FolderPicked;

    [ObservableProperty] private string _title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolder), nameof(IsDrive), nameof(IsCloud))]
    private LocationKind _kind;

    partial void OnKindChanged(LocationKind value)
    {
        if (value == LocationKind.ExternalDrive && SelectedDrive is null)
        {
            if (Drives.Count == 0) RefreshDrives(null);
            // Only preselect a drive that is clearly removable; internal disks must be picked on purpose.
            SelectedDrive = Drives.FirstOrDefault(d => d.Connected && d.Removable);
        }
        if (value == LocationKind.Cloud && SelectedAccount is null && Accounts.Count == 1) SelectedAccount = Accounts[0];
        OnPropertyChanged(nameof(DriveHint));
        OnPropertyChanged(nameof(HasDriveHint));
    }

    public bool IsFolder { get => Kind == LocationKind.Folder; set { if (value) Kind = LocationKind.Folder; } }
    public bool IsDrive { get => Kind == LocationKind.ExternalDrive; set { if (value) Kind = LocationKind.ExternalDrive; } }
    public bool IsCloud { get => Kind == LocationKind.Cloud; set { if (value) Kind = LocationKind.Cloud; } }

    // ------------------------------------------------------------------ folder

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriveHint), nameof(HasDriveHint))]
    private string _folderPath = "";

    /// <summary>Suggests the external-drive option when a folder is on a removable drive.</summary>
    public string? DriveHint
    {
        get
        {
            if (Kind != LocationKind.Folder || string.IsNullOrWhiteSpace(FolderPath)) return null;
            try
            {
                var found = DriveLocator.DriveFor(FolderPath);
                if (found is null) return null;
                return $"This folder is on the drive “{found.Value.Drive.Name}”. If it is an external drive, choose " +
                       "“External drive” so the job still works when the drive gets a different letter.";
            }
            catch (Exception) { return null; }
        }
    }

    public bool HasDriveHint => DriveHint is not null;

    [RelayCommand]
    private async Task BrowseFolder()
    {
        if (Pickers is null) return;
        var path = await Pickers.PickFolderAsync($"Choose the {Title.ToLowerInvariant()} folder", Directory.Exists(FolderPath) ? FolderPath : null);
        if (path is null) return;
        FolderPath = path;
        FolderPicked?.Invoke(path);
    }

    [RelayCommand]
    private void UseExternalDrive()
    {
        var found = DriveLocator.DriveFor(FolderPath);
        if (found is null) return;
        RefreshDrives(found.Value.Drive.Name);
        SubPath = found.Value.SubPath;
        Kind = LocationKind.ExternalDrive;
    }

    // ------------------------------------------------------------------ external drive

    public ObservableCollection<DriveOption> Drives { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriveStatus))]
    private DriveOption? _selectedDrive;

    [ObservableProperty] private string _subPath = "";

    public bool NoDrives => Drives.Count == 0;

    public string DriveStatus => SelectedDrive is null
        ? (Drives.Count == 0 ? "No external drive is connected. Plug it in and press Refresh." : "Choose a drive.")
        : SelectedDrive.Connected
            ? "Connected. The job finds this drive by its name, whatever letter it gets."
            : "Not connected right now. The job runs when it is plugged in.";

    [RelayCommand]
    private void RefreshDrivesList() => RefreshDrives(SelectedDrive?.Name);

    private void RefreshDrives(string? keepName)
    {
        Drives.Clear();
        foreach (var d in DriveLocator.ListDrives().OrderByDescending(d => d.IsRemovable))
            Drives.Add(new DriveOption(d.Name, d.Display, true, d.IsRemovable));
        if (keepName is not null && Drives.All(d => !d.Name.Equals(keepName, StringComparison.OrdinalIgnoreCase)))
            Drives.Add(new DriveOption(keepName, $"{keepName}  (not connected)", false));
        SelectedDrive = keepName is null
            ? Drives.FirstOrDefault(d => d.Connected && d.Removable && Kind == LocationKind.ExternalDrive)
            : Drives.FirstOrDefault(d => d.Name.Equals(keepName, StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(NoDrives));
        OnPropertyChanged(nameof(DriveStatus));
    }

    [RelayCommand]
    private async Task BrowseOnDrive()
    {
        if (Pickers is null || SelectedDrive is null) return;
        var root = DriveLocator.FindDriveRoot(SelectedDrive.Name);
        if (root is null)
        {
            await Pickers.ConfirmAsync("Drive not connected", $"Plug in “{SelectedDrive.Name}” to browse its folders, or type the folder path.", "OK", null);
            return;
        }
        var start = Path.Combine(root, SubPath.Replace('/', Path.DirectorySeparatorChar));
        var picked = await Pickers.PickFolderAsync("Choose a folder on " + SelectedDrive.Name, Directory.Exists(start) ? start : root);
        if (picked is null) return;
        var full = Path.GetFullPath(picked);
        var rootFull = Path.GetFullPath(root);
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            await Pickers.ConfirmAsync("Different drive", $"That folder is not on “{SelectedDrive.Name}”. Pick a folder on that drive.", "OK", null);
            return;
        }
        SubPath = full[rootFull.Length..].Replace('\\', '/').Trim('/');
        FolderPicked?.Invoke(full);
    }

    // ------------------------------------------------------------------ cloud

    public ObservableCollection<CloudAccount> Accounts { get; } = new();

    [ObservableProperty] private CloudAccount? _selectedAccount;
    [ObservableProperty] private string _cloudPath = "";

    public bool NoAccounts => Accounts.Count == 0;
    public bool RcloneMissing => !_rclone.IsAvailable;

    private CloudAccount AddMissingAccount(string name)
    {
        var a = new CloudAccount(name, "");
        Accounts.Add(a);
        return a;
    }

    public void SetAccounts(IReadOnlyList<CloudAccount> accounts)
    {
        var keep = SelectedAccount?.Name;
        Accounts.Clear();
        foreach (var a in accounts) Accounts.Add(a);
        SelectedAccount = Accounts.FirstOrDefault(a => a.Name == keep) ?? (Accounts.Count == 1 ? Accounts[0] : null);
        OnPropertyChanged(nameof(NoAccounts));
        OnPropertyChanged(nameof(RcloneMissing));
    }

    [RelayCommand]
    private async Task BrowseCloud()
    {
        if (Pickers is null || SelectedAccount is null) return;
        var picked = await Pickers.PickCloudFolderAsync(new CloudFolderPickerViewModel(_rclone, SelectedAccount, CloudPath));
        if (picked is not null)
        {
            CloudPath = picked;
            if (picked.Length > 0) FolderPicked?.Invoke(picked);
        }
    }

    [RelayCommand]
    private async Task ManageAccounts()
    {
        if (Pickers is not null) await Pickers.OpenCloudAccountsAsync();
    }

    // ------------------------------------------------------------------ result

    /// <summary>The location as saved in the job, or null with an error message.</summary>
    public (LocationSpec? Spec, string? Error) Build()
    {
        switch (Kind)
        {
            case LocationKind.ExternalDrive:
                if (SelectedDrive is null) return (null, $"{Title}: choose an external drive.");
                return (LocationSpec.OnDrive(SelectedDrive.Name, SubPath), null);
            case LocationKind.Cloud:
                if (RcloneMissing) return (null, $"{Title}: cloud folders need rclone. Open Cloud accounts to set it up.");
                if (SelectedAccount is null) return (null, $"{Title}: choose a cloud account.");
                return (LocationSpec.InCloud(SelectedAccount.Name, CloudPath), null);
            default:
                if (string.IsNullOrWhiteSpace(FolderPath)) return (null, $"{Title}: choose a folder.");
                if (!Path.IsPathFullyQualified(FolderPath)) return (null, $"{Title}: enter a full folder path, such as {(OperatingSystem.IsWindows() ? @"D:\Photos" : "/Users/me/Photos")}.");
                return (LocationSpec.Folder(FolderPath), null);
        }
    }
}
