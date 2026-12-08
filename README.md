# SyncBridge

## Download SyncBridge 0.2.0

| Computer | Download |
|---|---|
| **Windows** (installer) | [SyncBridge-Setup-0.2.0.exe](https://github.com/bksrinivasvizag/SyncBridge/releases/download/v0.2.0/SyncBridge-Setup-0.2.0.exe) |
| **Windows** (portable, no install) | [SyncBridge-windows-x64.zip](https://github.com/bksrinivasvizag/SyncBridge/releases/download/v0.2.0/SyncBridge-windows-x64.zip) |
| **Mac with Apple chip** (M1 and newer) | [SyncBridge-0.2.0-macos-arm64.dmg](https://github.com/bksrinivasvizag/SyncBridge/releases/download/v0.2.0/SyncBridge-0.2.0-macos-arm64.dmg) |

Newer versions are on the [Releases page](https://github.com/bksrinivasvizag/SyncBridge/releases/latest). The Windows setup file is not code-signed; see **Install and uninstall** below.

A desktop app for Windows and macOS that keeps folders in sync with an **external hard disk**,
**OneDrive**, **Google Drive** or another folder. Modelled on how GoodSync works: jobs, a preview before
anything changes, safe two-way sync, automatic runs, a history of every file it replaces or deletes, and a
backup of your jobs so a new installation can get them back.

## What it does

| | |
|---|---|
| **Job types** | **Backup** (copy new and changed files, never delete at the destination), **Mirror** (make the destination an exact copy), **Two-way sync** (changes and deletions go both ways) |
| **Where** | Folders on this computer or network, **external drives** (found by the drive's name, so a new drive letter does not break the job), **OneDrive** and **Google Drive** (plus Dropbox, S3, SFTP and others through rclone) |
| **Preview** | *Analyze* shows every file and folder in a folder tree, with the left and right side next to each other (size, date) and what will happen in between, or as a list of changes only. Nothing is touched until you sync |
| **Excluding** | Tick folders or files in the preview to leave them out for good or just this time; or add rules in the job (by name such as `*.tmp`, by path such as `/AppData`, or from ready-made groups) |
| **Automatic** | When files change, every N minutes, when the external drive is plugged in, when the app starts. Runs from the tray; can start when you sign in |
| **Safety** | Replaced and deleted files go to `.syncdata/history/<date>` on that side and are kept for 30 days (configurable). A run that would delete an unusual share of files stops and asks. A folder that disappeared since the last sync (unplugged drive) stops the run instead of deleting the other side. Folders that cannot be read are skipped, never treated as deleted |
| **Conflicts** | Two-way jobs: newer wins (default), left wins, right wins, or skip and show |
| **Jobs backup** | A copy of your jobs is saved outside the app whenever they change; a new installation offers to restore it |

## Install and uninstall

### Windows

**Install:** run `SyncBridge-Setup-<version>.exe`. On the first screen choose **Install for me only** (no admin
password) or **Install for all users** (Windows asks for permission). It adds SyncBridge to the Start menu and can
start it when you sign in.

**Update:** run a newer setup and **pick the same choice as before** (all users or just me). It closes a running
SyncBridge, replaces the program and keeps your jobs, settings and earlier choices. Picking the other option installs
a second copy next to the first; if that happens, uninstall the one you do not use (Settings → Apps).

**Uninstall:** Settings → Apps → Installed apps → SyncBridge → Uninstall. It closes SyncBridge, removes the program,
its shortcuts and its start-at-sign-in entry, then asks whether to also delete your jobs, settings and logs
(default: keep them). If you choose to delete them, a copy of your jobs is saved first in
**Documents › SyncBridge Backups**, and a new installation offers to restore it. It never deletes your synced files,
their `.syncdata` history folders, or your cloud accounts.

The setup file is not code-signed. On a PC that downloads it from the internet, Windows may show
"Windows protected your PC"; choose **More info → Run anyway**.

rclone is installed separately (Cloud accounts → **Install rclone**). To remove it as well:
`winget uninstall Rclone.Rclone`.

**Portable alternative:** `dist\SyncBridge-windows-x64\SyncBridge.exe` is a single file that runs without
installing. To remove it, quit it from the tray, turn off *Start when I sign in* in Settings first if you used it,
and delete the file (and `%LOCALAPPDATA%\SyncBridge` for its settings).

### macOS (Apple Silicon)

**Install:** open `SyncBridge-<version>-macos-arm64.dmg` and drag **SyncBridge** onto **Applications**.
The app is not notarized by Apple, so on a Mac that downloaded it macOS blocks the first open: open it once,
then go to **System Settings → Privacy & Security** and click **Open Anyway**. Updating works the same way
(drag the new one over the old one); jobs and settings are kept.

**Permissions:** the first time a job touches an external drive, a network drive, or your Documents, Desktop or
Downloads folder, macOS asks whether SyncBridge may access it. Click **Allow**; until you do, that job waits.
If you clicked Don't Allow, turn it on in **System Settings → Privacy & Security → Files and Folders**.
Because the app is not signed with an Apple Developer ID, macOS may ask again after each SyncBridge update.

**Uninstall:** double-click **Uninstall SyncBridge** in the same disk image. It quits the app, removes the
start-at-sign-in entry, moves the app to the Trash, and asks whether to delete your jobs and settings
(`~/Library/Application Support/SyncBridge`). If you say yes, a copy of your jobs is saved first in
**Documents › SyncBridge Backups**; if that copy cannot be made, nothing is deleted.

## Analyze: the preview

Press **Analyze** to see what a sync would do. Nothing is changed. The **Changes** tab shows it in one of two ways
(**Show as**):

**Folders (all files)**, the default, is a folder tree of every file and folder on both sides:

* A totals line, for example
  `Total: 1,240 files in 86 folders (3.2 GB) · left 1,200, right 1,180 · 22 changes · 434 excluded by rules`.
* Columns **Name | Left | what happens | Right** (for Backup and Mirror jobs: **From** and **To**), with both
  paths in the header. Each file shows its size and modified date on each side, or `—` where it does not exist;
  in between: **Copy**, **Update**, **Delete**, **Conflict**, **In sync**, **Kept** (on one side only and left as
  it is) or **Excluded**. Each folder shows how many files it holds on each side and a summary of its changes.
  Rest the mouse on a row for the full path and the reason.
* **Changes only** hides files that are already in sync.
* A folder's contents load when you open it. A folder with more than 2,000 files shows the first 2,000; tick
  the folder to include the rest.
* Items left out by skip rules are shown grey, so you can see what the rules leave out.

**List of changes** is a flat list of just the files that will change.

After a sync the same tab shows what was done.

## Excluding files and folders

There are three ways to leave things out of a job.

**1. Tick them in the folder view** (after Analyze):

* Tick folders or files. Ticking a folder ticks everything inside it; unticking one item inside leaves the folder
  partly ticked.
* **Exclude ticked**: always leave them out. SyncBridge shows the rules it will add and asks first, then
  analyzes again.
* **Skip ticked this time**: leave their changes out of the next sync only. They stay pending for the sync after.
  **Undo skips** puts them back.
* **Clear ticks**, **Collapse all**.

**2. Select them in the list of changes** (Ctrl+click or Shift+click for several; right-click works too):
**Skip this time**, **Exclude file**, **Exclude folder** (the folder the file is in), **Exclude file type**
(every file with that extension, such as `*.mp4`).

**3. Edit the job's skip list** (**Edit → Skip these files and folders**):

* **Add folder…** / **Add file…**: browse to it and the rule is added for you.
* **Add common…**: ready-made groups: temporary files, Windows system files, Mac system files, video-editing
  caches (Adobe Media Cache, Peak Files, Auto-Save), cache folders, programming folders (`node_modules`, `.git`).
* Or type rules, one per line:

| Rule | Leaves out |
|---|---|
| `Thumbs.db`, `*.tmp`, `~$*` | files or folders with that name, in every folder |
| `/AppData`, `/Videos/Raw footage` | that path, starting from the job's top folder |
| `/Projects/*/bin` | `*` matches part of one name |
| `/Media/**/cache` | `**` matches any number of folders |
| `path /AppData` | GoodSync-style lines work too |

Matching ignores letter case and the way accented letters are stored (Windows and macOS store them differently).
Excluding never deletes anything: files already copied stay where they are. In a Mirror job an excluded folder at
the destination is protected (not removed); in a Two-way job it is left alone on both sides. The job view shows
how many rules a job has (*Skips 13 rules: …*), and Analyze shows how many items they left out.

## Backing up your jobs

SyncBridge saves a copy of all your jobs in **Documents › SyncBridge Backups** every time you add, change or delete a
job (the latest copy plus the 10 previous versions; a sync on its own does not make a new copy). That folder is
outside SyncBridge's own folder, so it survives uninstalling. In **Settings → Jobs backup** you can:

* **Back up now…**: save the jobs anywhere, for example a USB drive or OneDrive, to move them to another computer.
* **Restore from backup…**: bring jobs back. Jobs you have are kept; a job that is in the backup too is replaced.
* **Change folder…**: keep the automatic copies somewhere safer, such as a OneDrive folder, so they survive a
  broken computer and the PC and Mac can restore each other's jobs.
* Turn automatic backups off.

When SyncBridge starts with no jobs (a new installation) and finds a backup, it offers to restore it. Backups hold
job settings only, never cloud sign-ins: after restoring on another computer, add the cloud accounts again with the
same names (for example `onedrive`). A restored job's first sync works like any first sync: it copies what is
missing and deletes nothing.

## OneDrive and Google Drive

SyncBridge talks to cloud storage through [rclone](https://rclone.org), a free, widely used tool that handles
sign-in, uploads and retries. Your password is entered only on Microsoft's or Google's own sign-in page.

1. Install rclone: open **Cloud accounts** and press **Install rclone**, or run
   ```powershell
   winget install Rclone.Rclone
   ```
   (macOS: `brew install rclone`, or download from rclone.org.) Then press **Refresh**.
2. In **Cloud accounts** leave the name empty (it becomes `onedrive` or `gdrive`) and press **Add OneDrive** or
   **Add Google Drive**. Your browser opens on the sign-in page; sign in and allow access. If no page opens, press
   **Open sign-in page**. The account appears in the list once it is checked to work. A sign-in that is cancelled
   or fails leaves nothing behind.
3. In a job, choose **OneDrive / Google Drive** for one side, pick the account, and **Browse…** to a folder.

To sync a folder between the PC and a Mac, add the same cloud account on both, with the same name, and give each
a Two-way job with the same cloud folder.

Accounts are stored in rclone's own config file, so they also work with the `rclone` command.

**OneDrive:** personal Microsoft accounts also show Microsoft's hidden system drives (`ODCMetadataArchive`,
`Bundles_…`) to apps; SyncBridge picks your real drive, named **OneDrive**, automatically.

**Google Drive:** rclone says its shared Google access key "is being retired and will stop working during 2026".
Create your own free key in Google Cloud (<https://rclone.org/drive/#making-your-own-client-id>, about 10 minutes),
then in **Cloud accounts** open **Google Drive: use your own Google access key**, paste the client ID and secret,
and press **Add Google Drive**. With Google Workspace, an *internal* key is the simplest.

## External hard disks

Choose **External drive** and pick the drive from the list. The job remembers the drive by its **name**
(volume label on Windows, the name under `/Volumes` on macOS), so it still works when Windows gives the drive a
different letter. Tick *When the external drive is plugged in* and the backup runs by itself each time you
connect it. While the drive is unplugged, scheduled runs are skipped quietly.

On Windows the list shows every drive except the system drive (USB disks often report themselves as internal);
on macOS it shows writable volumes only, so opened app disk images and Recovery are left out.

Tip: give each backup drive a distinct name (right-click it in Explorer → *Rename*), and use **Eject** before
unplugging it.

## Where things are stored

| | Windows | macOS |
|---|---|---|
| Jobs, settings, sync state, logs | `%LOCALAPPDATA%\SyncBridge` | `~/Library/Application Support/SyncBridge` |
| Automatic jobs backups | `Documents\SyncBridge Backups` (changeable in Settings) | `~/Documents/SyncBridge Backups` |
| Saved old versions | `.syncdata\history` inside each synced folder | same |
| Cloud accounts (rclone) | `%APPDATA%\rclone\rclone.conf` | `~/.config/rclone/rclone.conf` |

Set the environment variable `SYNCBRIDGE_DATA` to use a different data folder (handy for testing).

## How the sync decides (two-way)

For each file SyncBridge compares the left side, the right side, and what both looked like after the last
successful sync (the "state", kept per job):

* changed on one side only → copied to the other side
* deleted on one side, unchanged on the other → deleted on the other side (moved to history)
* changed on both sides → conflict, resolved by the job's conflict rule; the losing version goes to history
* changed on one side, deleted on the other → the change wins and is copied back
* first sync (no state yet) → nothing is deleted; files are only copied

A file counts as changed when its size or modified time differs from that record; times within 2 seconds count as
equal (FAT/exFAT drives and cloud services round times). File contents are not read, which keeps scans fast.
Changing a job's folders or mode resets its state, so the next run behaves like a first sync. A file skipped
"this time" keeps its old record, so the next run still sees it as changed.

## Command-line options

| Option | What it does |
|---|---|
| `--minimized` | Start in the tray without opening the window (used by start at sign-in) |
| `--quit` | Close a running SyncBridge that was started from the same folder, cleanly (used by the installers) |
| `--list-drives` | Print the drives the External drive option offers, then exit (for troubleshooting) |

## Building

Needs the .NET 8 SDK. On Windows also Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

| Build | Command | Must run on |
|---|---|---|
| Windows installer → `dist\SyncBridge-Setup-<version>.exe` | `powershell -ExecutionPolicy Bypass -File build\build-installer.ps1` | Windows |
| Windows portable exe → `dist\SyncBridge-windows-x64\` | `powershell -ExecutionPolicy Bypass -File build\publish-windows.ps1` | Windows |
| Mac app and disk image → `dist/*.dmg` | `sh build/publish-mac.sh` (Intel: `sh build/publish-mac.sh osx-x64`) | a Mac |
| Mac build from Windows, packaged on a Mac over SSH (no .NET on the Mac); the `.dmg` is copied back to `dist\`, and `-Install` also installs it in the Mac's Applications | `powershell -ExecutionPolicy Bypass -File build\mac-remote-test.ps1 -Mac user@host -Key <ssh key> [-Install]` | Windows + a Mac |
| App icon (`.png` and `.ico`) | `powershell -ExecutionPolicy Bypass -File build\make-icon.ps1` | Windows |
| Run from source while developing | `dotnet run --project src\SyncBridge.Desktop` | either |
| Tests | `dotnet test` (set `SYNCBRIDGE_REQUIRE_RCLONE=1` to make sure the cloud tests really run) | either |
| Screenshots of the windows, without a screen | `dotnet run --project tools\SyncBridge.Snapshots -- <output folder>` | either |

The version number comes from `Directory.Build.props`.

## Project layout

```
src/SyncBridge.Core         sync engine: scanning, planning, running, filters, locations, folder view,
                            jobs backup, rclone bridge
src/SyncBridge.Desktop      Avalonia desktop app (Windows + macOS): windows, tray, automatic runs
tests/SyncBridge.Tests      unit and end-to-end tests of the engine (dotnet test)
tools/SyncBridge.Snapshots  renders the windows to PNG files without a screen, for checking layouts
build/                      publish scripts, Windows installer (installer/SyncBridge.iss), icon generator
build/mac/                  Mac uninstaller and the Mac install helper used by mac-remote-test.ps1 -Install
```

## Tested so far

* Windows 11: install (for me / for all users), upgrade over a running copy, uninstall, start at sign-in entry.
* macOS 27 on Apple Silicon: building the app and disk image, installing from it, launching, one copy at a time,
  quitting (Cmd+Q and `--quit`), drive detection, permission prompts.
* Sync on both: backup to an external drive by name, two-way between folders, automatic runs on file changes,
  history, accented file names; PC ↔ Mac through OneDrive (new files, edits, deletions, a 3 MB photo arrived
  identical).
* Engine: 74 automated tests, including the cloud path through real rclone.

## Not done yet

* Direct PC-to-PC / PC-to-Mac connection without a shared folder or cloud (planned: a small built-in agent)
* Renamed or moved files are handled as delete + copy (safe, but re-uploads the file)
* Empty folders are not copied; only folders that contain files (and the folder view shows only those)
* Notifications outside the app window (status is shown in the window and the tray tooltip)
* Not yet tried: Intel Macs, start at sign-in on macOS, the menu-bar icon (needs a look at the Mac's screen),
  and actually running either uninstaller's "back up jobs, then delete" step
* Code signing (Windows certificate, Apple Developer ID) so downloads open without security warnings
