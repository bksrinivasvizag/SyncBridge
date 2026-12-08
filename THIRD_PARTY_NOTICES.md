# Third-party notices

SyncBridge is released under the MIT License (see [LICENSE](LICENSE)). It builds on the open-source components below. Each keeps its own license, and the MIT License of this project does not replace them.

Included in the SyncBridge program files (the Windows and macOS builds are self-contained):

- **.NET runtime and libraries** (MIT), https://github.com/dotnet/runtime.
- **Avalonia** (MIT), https://avaloniaui.net. The user interface framework, with the packages it depends on, including **SkiaSharp** and **HarfBuzzSharp** (MIT) and the native **Skia** (BSD-3-Clause) and **HarfBuzz** (MIT) libraries they carry.
- **Avalonia.Fonts.Inter**, which includes the **Inter** typeface (SIL Open Font License 1.1), https://rsms.me/inter/.
- **CommunityToolkit.Mvvm** (MIT), https://github.com/CommunityToolkit/dotnet.

Not included, used only if the person installs it:

- **rclone** (MIT), https://rclone.org. SyncBridge talks to cloud storage (OneDrive, Google Drive and others) through rclone, which is installed separately (**Cloud accounts → Install rclone**, `winget install Rclone.Rclone`, or `brew install rclone`). It is a separate program with its own license and is not part of the SyncBridge downloads.

Build tool only:

- **Inno Setup** (Inno Setup License), https://jrsoftware.org/isinfo.php. Makes the Windows installer.
