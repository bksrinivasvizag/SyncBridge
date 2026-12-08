using Avalonia.Controls;
using Avalonia.Platform.Storage;
using SyncBridge.Desktop.ViewModels;

namespace SyncBridge.Desktop.Views;

/// <summary>Folder, file and cloud pickers shown over a given window.</summary>
public sealed class WindowPickers(Window owner, JobEditorViewModel? editor = null) : IPickers
{
    public async Task<string?> PickFolderAsync(string title, string? startPath)
    {
        var sp = owner.StorageProvider;
        IStorageFolder? start = null;
        if (!string.IsNullOrEmpty(startPath) && Directory.Exists(startPath))
        {
            try { start = await sp.TryGetFolderFromPathAsync(startPath); }
            catch (Exception) { }
        }
        var result = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickFileAsync(string title, string? startPath = null)
    {
        IStorageFolder? start = null;
        if (!string.IsNullOrEmpty(startPath) && Directory.Exists(startPath))
        {
            try { start = await owner.StorageProvider.TryGetFolderFromPathAsync(startPath); }
            catch (Exception) { }
        }
        var result = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        return result.Count > 0 ? result[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickSaveFileAsync(string title, string suggestedName, string? startPath = null)
    {
        IStorageFolder? start = null;
        if (!string.IsNullOrEmpty(startPath) && Directory.Exists(startPath))
        {
            try { start = await owner.StorageProvider.TryGetFolderFromPathAsync(startPath); }
            catch (Exception) { }
        }
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            SuggestedStartLocation = start,
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("SyncBridge backup") { Patterns = ["*.json"] }],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickCloudFolderAsync(CloudFolderPickerViewModel picker)
    {
        var window = new CloudFolderPickerWindow { DataContext = picker };
        return await window.ShowDialog<string?>(owner);
    }

    public Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string? cancelText = "Cancel") =>
        MessageDialog.ShowAsync(owner, title, message, okText, cancelText);

    public async Task OpenCloudAccountsAsync()
    {
        if (owner.Owner is not Window main || main.DataContext is not MainWindowViewModel mainVm) return;
        var window = new CloudAccountsWindow { DataContext = new CloudAccountsViewModel(mainVm.Services) };
        await window.ShowDialog(owner);
        if (editor is not null) await editor.RefreshAccountsAsync();
    }
}
