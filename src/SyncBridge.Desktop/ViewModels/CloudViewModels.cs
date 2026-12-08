using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SyncBridge.Core.Rclone;
using SyncBridge.Desktop.Services;

namespace SyncBridge.Desktop.ViewModels;

/// <summary>Adds and removes cloud accounts (OneDrive, Google Drive, …) through rclone.</summary>
public partial class CloudAccountsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private CancellationTokenSource? _addCts;

    public CloudAccountsViewModel(AppServices services)
    {
        _services = services;
        _ = LoadAsync();
    }

    public IPickers? Pickers { get; set; }
    public ObservableCollection<CloudAccount> Accounts { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private CloudAccount? _selected;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddOneDriveCommand), nameof(AddGoogleDriveCommand), nameof(AddOtherCommand))]
    private bool _rcloneReady;
    [ObservableProperty] private string _rcloneStatus = "Looking for rclone…";
    [ObservableProperty] private string _newName = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddOneDriveCommand), nameof(AddGoogleDriveCommand), nameof(AddOtherCommand), nameof(RemoveCommand))]
    private bool _busy;

    [ObservableProperty] private string _output = "";

    public string InstallCommand => OperatingSystem.IsWindows() ? "winget install Rclone.Rclone"
        : OperatingSystem.IsMacOS() ? "brew install rclone" : "sudo apt install rclone";

    public bool NoAccounts => RcloneReady && Accounts.Count == 0;

    [RelayCommand]
    private async Task LoadAsync()
    {
        _services.Rclone.Refresh(_services.Settings.RclonePath);
        RcloneReady = _services.Rclone.IsAvailable;
        if (!RcloneReady)
        {
            RcloneStatus = "rclone is not installed. SyncBridge uses this free tool to reach OneDrive and Google Drive.";
            OnPropertyChanged(nameof(NoAccounts));
            return;
        }
        try
        {
            var version = await _services.Rclone.VersionAsync(CancellationToken.None);
            RcloneStatus = $"{version}, found at {_services.Rclone.ExePath}";
            var list = await _services.Rclone.ListAccountsAsync(CancellationToken.None);
            Accounts.Clear();
            foreach (var a in list) Accounts.Add(a);
        }
        catch (Exception ex)
        {
            RcloneStatus = "rclone found but not working: " + ex.Message;
            RcloneReady = false;
        }
        OnPropertyChanged(nameof(NoAccounts));
    }

    private bool CanAdd() => RcloneReady && !Busy;

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task AddOneDrive() => AddAsync("onedrive", "OneDrive", []);

    /// <summary>Optional own Google access key. rclone's shared key is being retired during 2026.</summary>
    [ObservableProperty] private string _googleClientId = "";
    [ObservableProperty] private string _googleClientSecret = "";

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private Task AddGoogleDrive()
    {
        var options = new List<string> { "scope=drive" };
        if (!string.IsNullOrWhiteSpace(GoogleClientId))
        {
            if (string.IsNullOrWhiteSpace(GoogleClientSecret))
            {
                Output = "Enter both the Google client ID and the client secret, or leave both empty.";
                return Task.CompletedTask;
            }
            options.Add("client_id=" + GoogleClientId.Trim());
            options.Add("client_secret=" + GoogleClientSecret.Trim());
        }
        return AddAsync("drive", "Google Drive", options.ToArray());
    }

    [RelayCommand]
    private void OpenGoogleKeyHelp() => Platform.Open("https://rclone.org/drive/#making-your-own-client-id");

    /// <summary>Opens rclone's own setup in a terminal for other services (Dropbox, S3, SFTP, …).</summary>
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void AddOther()
    {
        if (_services.Rclone.ExePath is null) return;
        Platform.OpenTerminal(_services.Rclone.ExePath, "config");
        Output = "rclone's setup opened in a terminal window. Follow its questions, then press Refresh here.";
    }

    private async Task AddAsync(string type, string label, string[] options)
    {
        var name = string.IsNullOrWhiteSpace(NewName) ? SuggestName(type == "drive" ? "gdrive" : "onedrive") : NewName.Trim();
        if (!Regex.IsMatch(name, "^[A-Za-z0-9_-]{1,40}$"))
        {
            Output = "Account names can use letters, numbers, - and _ only (no spaces).";
            return;
        }
        if (Accounts.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            Output = $"There is already an account called “{name}”. Choose another name.";
            return;
        }

        Busy = true;
        SignInUrl = null;
        _addCts = new CancellationTokenSource();
        Output = $"Adding {label} as “{name}”…\nYour web browser opens so you can sign in and allow access. " +
                 "Come back here when the browser says it is done.\n\n";
        try
        {
            var (ok, _) = await _services.Rclone.CreateAccountAsync(name, type, options,
                line => Dispatcher.UIThread.Post(() =>
                {
                    Output += line + "\n";
                    // rclone prints the local sign-in link; offer it in case no browser page opened.
                    var m = SignInLink.Match(line);
                    if (m.Success) SignInUrl = m.Value;
                }), _addCts.Token);
            Output += ok ? $"\n{label} account “{name}” added." : "\nThe account was not added. See the messages above.";
            await LoadAsync();
            NewName = "";
        }
        catch (OperationCanceledException)
        {
            Output += "\nCancelled.";
        }
        catch (Exception ex)
        {
            Output += "\n" + ex.Message;
        }
        finally
        {
            Busy = false;
            SignInUrl = null;
            _addCts = null;
        }
    }

    private static readonly Regex SignInLink = new(@"http://127\.0\.0\.1:\d+/auth\?state=[A-Za-z0-9_\-]+", RegexOptions.Compiled);

    /// <summary>The local sign-in link while a sign-in is waiting for the browser.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSignInUrl))]
    private string? _signInUrl;

    public bool HasSignInUrl => !string.IsNullOrEmpty(SignInUrl);

    [RelayCommand]
    private void OpenSignInPage()
    {
        if (!string.IsNullOrEmpty(SignInUrl)) Platform.Open(SignInUrl);
    }

    [RelayCommand]
    private void CancelAdd() => _addCts?.Cancel();

    private bool CanRemove() => Selected is not null && !Busy;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task Remove()
    {
        if (Selected is null || Pickers is null) return;
        var ok = await Pickers.ConfirmAsync("Remove account",
            $"Remove the account “{Selected.Name}” from this computer?\n\nNo files are deleted from {Selected.TypeDisplay}. " +
            "Jobs that use this account will stop working until you add it again with the same name.", "Remove");
        if (!ok) return;
        try
        {
            await _services.Rclone.DeleteAccountAsync(Selected.Name, CancellationToken.None);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            Output = ex.Message;
        }
    }

    [RelayCommand]
    private async Task LocateRclone()
    {
        if (Pickers is null) return;
        var file = await Pickers.PickFileAsync("Find the rclone program");
        if (file is null) return;
        _services.Settings.RclonePath = file;
        _services.SaveSettings();
        await _services.Rclone.RestartAsync();
        await LoadAsync();
    }

    [RelayCommand]
    private void OpenDownloadPage() => Platform.Open("https://rclone.org/downloads/");

    /// <summary>Runs the install command in a visible terminal, so the person sees and accepts it.</summary>
    [RelayCommand]
    private void InstallRclone()
    {
        try
        {
            if (OperatingSystem.IsWindows()) Platform.OpenTerminal("winget", "install", "--id", "Rclone.Rclone", "--exact");
            else if (OperatingSystem.IsMacOS() && (File.Exists("/opt/homebrew/bin/brew") || File.Exists("/usr/local/bin/brew")))
                Platform.OpenTerminal(File.Exists("/opt/homebrew/bin/brew") ? "/opt/homebrew/bin/brew" : "/usr/local/bin/brew", "install", "rclone");
            else
            {
                Platform.Open("https://rclone.org/downloads/");
                return;
            }
            Output = "Installing rclone in a terminal window. When it says it is done, press Refresh here.";
        }
        catch (Exception ex)
        {
            Output = "Could not start the installer: " + ex.Message + "\nUse the Download page button instead.";
        }
    }

    private string SuggestName(string baseName)
    {
        if (Accounts.All(a => !a.Name.Equals(baseName, StringComparison.OrdinalIgnoreCase))) return baseName;
        for (var i = 2; ; i++)
            if (Accounts.All(a => !a.Name.Equals(baseName + i, StringComparison.OrdinalIgnoreCase))) return baseName + i;
    }
}

/// <summary>Browses the folders of a cloud account.</summary>
public partial class CloudFolderPickerViewModel : ObservableObject
{
    private readonly RcloneHost _rclone;

    public CloudFolderPickerViewModel(RcloneHost rclone, CloudAccount account, string startPath)
    {
        _rclone = rclone;
        Account = account;
        _currentPath = startPath.Trim('/');
        _ = Load();
    }

    public CloudAccount Account { get; }
    public ObservableCollection<string> Folders { get; } = new();
    public event Action<string?>? CloseRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Breadcrumb), nameof(CanGoUp))]
    private string _currentPath;

    [ObservableProperty] private string? _selectedFolder;
    [ObservableProperty] private bool _loading;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _newFolderName = "";

    public string Breadcrumb => Account.Display + (CurrentPath.Length == 0 ? " › (top folder)" : " › " + CurrentPath.Replace("/", " › "));
    public bool CanGoUp => CurrentPath.Length > 0;

    [RelayCommand]
    private async Task Load()
    {
        Loading = true;
        Error = null;
        Folders.Clear();
        try
        {
            foreach (var f in await _rclone.ListFoldersAsync(Account.Name, CurrentPath, CancellationToken.None))
                if (!f.Equals(".syncdata", StringComparison.OrdinalIgnoreCase)) Folders.Add(f);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            Loading = false;
        }
    }

    [RelayCommand]
    private async Task Open(string? folder)
    {
        folder ??= SelectedFolder;
        if (folder is null) return;
        CurrentPath = CurrentPath.Length == 0 ? folder : CurrentPath + "/" + folder;
        await Load();
    }

    [RelayCommand]
    private async Task Up()
    {
        if (!CanGoUp) return;
        var i = CurrentPath.LastIndexOf('/');
        CurrentPath = i < 0 ? "" : CurrentPath[..i];
        await Load();
    }

    [RelayCommand]
    private async Task CreateFolder()
    {
        var name = NewFolderName.Trim();
        if (name.Length == 0 || name.Contains('/') || name.Contains('\\')) return;
        try
        {
            await _rclone.MkdirAsync($"{Account.Name}:{CurrentPath}", name, CancellationToken.None);
            NewFolderName = "";
            await Open(name);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    [RelayCommand]
    private void Choose() => CloseRequested?.Invoke(SelectedFolder is null ? CurrentPath
        : CurrentPath.Length == 0 ? SelectedFolder : CurrentPath + "/" + SelectedFolder);

    [RelayCommand]
    private void ChooseCurrent() => CloseRequested?.Invoke(CurrentPath);

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);
}
