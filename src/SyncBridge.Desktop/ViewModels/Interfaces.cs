namespace SyncBridge.Desktop.ViewModels;

/// <summary>Windows and message boxes the main window can open.</summary>
public interface IDialogs
{
    Task<bool> EditJobAsync(JobEditorViewModel editor);
    Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string? cancelText = "Cancel");
    Task ShowCloudAccountsAsync(CloudAccountsViewModel accounts);
    Task ShowSettingsAsync(SettingsViewModel settings);
}

/// <summary>Pickers a dialog can show on behalf of its view model.</summary>
public interface IPickers
{
    Task<string?> PickFolderAsync(string title, string? startPath);
    Task<string?> PickFileAsync(string title, string? startPath = null);
    Task<string?> PickSaveFileAsync(string title, string suggestedName, string? startPath = null);
    Task<string?> PickCloudFolderAsync(CloudFolderPickerViewModel picker);
    Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string? cancelText = "Cancel");
    Task OpenCloudAccountsAsync();
}
