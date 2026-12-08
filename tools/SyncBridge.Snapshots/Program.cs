using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using SyncBridge.Core.Locations;
using SyncBridge.Core.Models;
using SyncBridge.Desktop;
using SyncBridge.Desktop.Services;
using SyncBridge.Desktop.ViewModels;
using SyncBridge.Desktop.Views;

// Usage: SyncBridge.Snapshots <output folder>
// Uses a throwaway data folder (SYNCBRIDGE_DATA) and sample folders, so real jobs are never touched.
var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : "snapshots");
Directory.CreateDirectory(outDir);
var work = Path.Combine(Path.GetTempPath(), "syncbridge-snapshots");
if (Directory.Exists(work)) Directory.Delete(work, true);
Environment.SetEnvironmentVariable("SYNCBRIDGE_DATA", Path.Combine(work, "data"));

// Sample folders.
var photos = Path.Combine(work, "Photos");
var backup = Path.Combine(work, "Backup", "Photos");
var docs = Path.Combine(work, "Documents");
var docsCopy = Path.Combine(work, "Laptop", "Documents");
void Make(string root, string rel, string content, int minutesAgo)
{
    var p = Path.Combine(root, rel);
    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
    File.WriteAllText(p, content);
    File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-minutesAgo));
}
for (var i = 1; i <= 14; i++) Make(photos, $"2026/Trip/IMG_{1000 + i}.jpg", new string('x', 1000 * i), 600);
Make(photos, "2026/Family/birthday.mp4", new string('v', 250_000), 300);
Make(photos, "Thumbs.db", "skip", 10);
Directory.CreateDirectory(backup);
Make(backup, "2026/Trip/IMG_1001.jpg", new string('x', 1000), 600);
Make(backup, "old/removed.jpg", "old", 900);
Make(docs, "Notes/plan.txt", "plan v2", 5);
Make(docs, "Budget.xlsx", new string('b', 30_000), 50);
Directory.CreateDirectory(docsCopy);
Make(docsCopy, "Notes/plan.txt", "plan v1", 120);
Make(docsCopy, "Letters/thanks.docx", new string('d', 12_000), 80);

AppBuilder.Configure<App>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .WithInterFont()
    .SetupWithoutStarting();

var services = new AppServices();
// Keep sample-job backups out of the real Documents folder.
services.Settings.BackupFolder = Path.Combine(work, "backups");
services.Store.SaveJobs(
[
    new SyncJob { Name = "Photos to backup drive", Left = photos, Right = backup, Mode = SyncMode.Mirror, AutoOnDriveConnect = true, AutoEveryMinutes = 120 },
    new SyncJob { Name = "Documents (laptop)", Left = docs, Right = docsCopy, Mode = SyncMode.TwoWay, AutoOnChange = true },
    new SyncJob { Name = "Radio to Google Drive", Left = docs, Right = LocationSpec.InCloud("gdrive", "Backups/Radio").ToString(), Mode = SyncMode.Backup },
]);
var main = new MainWindowViewModel(services);

async Task Snap(Window w, string name, ThemeVariant theme)
{
    Application.Current!.RequestedThemeVariant = theme;
    w.Show();
    for (var i = 0; i < 6; i++)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        await Task.Delay(40);
    }
    var frame = w.CaptureRenderedFrame();
    var file = Path.Combine(outDir, name + ".png");
    frame?.Save(file);
    Console.WriteLine("wrote " + file);
}

async Task Pump(Func<bool> until, int timeoutMs = 15000)
{
    var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
    while (!until() && DateTime.UtcNow < deadline) await Task.Delay(50);
}

// The headless dispatcher runs on this thread, so pump it here and do the work inside it.
using var watchdog = new Timer(_ => { Console.WriteLine("timed out"); Environment.Exit(2); }, null, TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
var finished = new CancellationTokenSource();
Exception? failure = null;
Dispatcher.UIThread.Post(async () =>
{
  try
  {
    var window = new MainWindow { DataContext = main, Width = 1180, Height = 760 };

    // 1. Main window, job selected, nothing run yet.
    main.SelectedJob = main.Jobs[0];
    await Snap(window, "1-main-light", ThemeVariant.Light);

    // 2. After Analyze (preview).
    var analyze = main.RunAsync(main.Jobs[0], analyzeOnly: true, autoReason: null);
    await Pump(() => analyze.IsCompleted);
    await Snap(window, "2-analyzed-light", ThemeVariant.Light);

    // 2a. Folder view: tick logic check, then a picture with one folder ticked and one file unticked.
    {
        var vm = main.Jobs[0];
        Console.WriteLine("folder view totals: " + vm.TreeTotals);
        Console.WriteLine("top level: " + string.Join(" | ", vm.TreeRoots.Select(n => $"{n.Name} [{n.Detail}]")));
        var year = vm.TreeRoots.First(n => n.Name == "2026");
        year.IsChecked = true;
        Console.WriteLine($"tick '2026': ticked = {string.Join(", ", ChangeTreeNode.Ticked(vm.TreeRoots).Select(n => n.Path))}");
        year.IsExpanded = true;
        var trip = year.Children.First(n => n.Name == "Trip");
        trip.IsExpanded = true;
        Console.WriteLine($"children ticked after opening: {year.Children.All(c => c.IsChecked == true)}, trip files ticked: {trip.Children.Count(c => c.IsChecked == true)}");
        trip.Children[0].IsChecked = false;
        Console.WriteLine($"untick one file: '2026' is now {(year.IsChecked is null ? "partly ticked" : year.IsChecked.ToString())}, " +
                          $"ticked = {string.Join(", ", ChangeTreeNode.Ticked(vm.TreeRoots).Select(n => n.Path).Take(4))} …");
        Console.WriteLine("tick summary: " + vm.TickSummary);
        await Snap(window, "2a-folders-light", ThemeVariant.Light);
        vm.ClearTicksCommand.Execute(null);
        Console.WriteLine("after Clear ticks: " + ChangeTreeNode.Ticked(vm.TreeRoots).Count + " ticked");
    }

    // 2b. List view: two rows selected and skipped for this time.
    main.Jobs[0].IsListView = true;
    main.Jobs[0].ChangeSelection.Select(1);
    main.Jobs[0].ChangeSelection.Select(2);
    main.Jobs[0].SkipSelectedCommand.Execute(null);
    main.Jobs[0].ChangeSelection.Clear();
    main.Jobs[0].ChangeSelection.Select(4);
    await Snap(window, "2b-skip-and-exclude-light", ThemeVariant.Light);
    main.Jobs[0].IsTreeView = true;

    // 3. Two-way sync run for real, dark theme.
    main.SelectedJob = main.Jobs[1];
    var sync = main.RunAsync(main.Jobs[1], analyzeOnly: false, autoReason: "snapshot");
    await Pump(() => sync.IsCompleted);
    await Snap(window, "3-synced-dark", ThemeVariant.Dark);
    Console.WriteLine("two-way result: " + main.Jobs[1].StatusText);
    Console.WriteLine("laptop plan.txt now: " + File.ReadAllText(Path.Combine(docsCopy, "Notes", "plan.txt")));
    Console.WriteLine("docs thanks.docx copied back: " + File.Exists(Path.Combine(docs, "Letters", "thanks.docx")));

    // 4. Cloud job without rclone: clear error, nothing touched.
    main.SelectedJob = main.Jobs[2];
    var cloud = main.RunAsync(main.Jobs[2], analyzeOnly: false, autoReason: "snapshot");
    await Pump(() => cloud.IsCompleted);
    await Snap(window, "4-cloud-error-light", ThemeVariant.Light);

    // 5. Job editor (existing two-way job).
    var editor = new JobEditorViewModel(main, main.Jobs[1].Model, isNew: false);
    editor.ExcludeNote = "Added: /Videos/Raw footage";
    var editorWindow = new JobEditorWindow { DataContext = editor, Width = 920, Height = 1300 };
    await Snap(editorWindow, "5-editor-light", ThemeVariant.Light);
    editorWindow.Close();

    // 6. New job editor with the right side switched to an external drive, dark.
    var fresh = new JobEditorViewModel(main, new SyncJob(), isNew: true);
    fresh.Right.IsDrive = true;
    fresh.Left.IsCloud = true;
    var freshWindow = new JobEditorWindow { DataContext = fresh, Width = 920, Height = 900 };
    await Snap(freshWindow, "6-editor-new-dark", ThemeVariant.Dark);
    freshWindow.Close();

    // 7. Cloud accounts window.
    var accounts = new CloudAccountsViewModel(services);
    await Pump(() => false, 500);
    accounts.Busy = true;
    accounts.SignInUrl = "http://127.0.0.1:53682/auth?state=Ab3dEfGh1jKlMnOpQrStUv";
    var accountsWindow = new CloudAccountsWindow { DataContext = accounts };
    await Snap(accountsWindow, "7-cloud-accounts-light", ThemeVariant.Light);
    accountsWindow.Close();

    // 8. Settings.
    var settingsWindow = new SettingsWindow { DataContext = new SettingsViewModel(main) };
    await Snap(settingsWindow, "8-settings-light", ThemeVariant.Light);
    settingsWindow.Close();

    // Check: a new installation (no jobs) restores the latest automatic backup when offered.
    {
        var freshData = Path.Combine(work, "fresh-install");
        Environment.SetEnvironmentVariable("SYNCBRIDGE_DATA", freshData);
        var freshServices = new AppServices();
        freshServices.Settings.BackupFolder = Path.Combine(work, "backups"); // holds the 3 sample jobs backed up above
        var freshMain = new MainWindowViewModel(freshServices) { Dialogs = new AlwaysYesDialogs() };
        Console.WriteLine($"fresh install starts with {freshMain.Jobs.Count} jobs");
        await freshMain.OfferRestoreIfEmptyAsync();
        var saved = freshServices.Store.LoadJobs();
        Console.WriteLine($"after the restore offer: {freshMain.Jobs.Count} jobs on screen, {saved.Count} saved to jobs.json: " +
                          string.Join(", ", saved.Select(j => j.Name)));
        await freshServices.DisposeAsync();
        Environment.SetEnvironmentVariable("SYNCBRIDGE_DATA", Path.Combine(work, "data"));
    }

    // 9. Empty state.
    var emptyMain = new MainWindowViewModel(services);
    foreach (var j in emptyMain.Jobs.ToList()) emptyMain.Jobs.Remove(j);
    emptyMain.SelectedJob = null;
    var emptyWindow = new MainWindow { DataContext = emptyMain, Width = 1180, Height = 700 };
    await Snap(emptyWindow, "9-empty-dark", ThemeVariant.Dark);
  }
  catch (Exception ex) { failure = ex; }
  finally { finished.Cancel(); }
});
Dispatcher.UIThread.MainLoop(finished.Token);
services.DisposeAsync().AsTask().Wait(3000);
if (failure is not null)
{
    Console.WriteLine("FAILED: " + failure);
    return 1;
}
return 0;

/// <summary>Stand-in for the windows: answers every question with yes (used by the restore check).</summary>
sealed class AlwaysYesDialogs : IDialogs
{
    public Task<bool> EditJobAsync(JobEditorViewModel editor) => Task.FromResult(false);
    public Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string? cancelText = "Cancel")
    {
        Console.WriteLine($"  [dialog] {title}: {message.Split('\n')[0]}");
        return Task.FromResult(true);
    }
    public Task ShowCloudAccountsAsync(CloudAccountsViewModel accounts) => Task.CompletedTask;
    public Task ShowSettingsAsync(SettingsViewModel settings) => Task.CompletedTask;
}
