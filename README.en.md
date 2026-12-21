# QuickLauncher

[简体中文](README.md) | **English**

A lightweight Windows desktop utility that opens your applications, files, folders, and websites together.

Version **1.0.3** supports Windows 10/11 with .NET Framework 4.7 or later. macOS and Linux ports are not available yet. The interface supports Simplified Chinese and English.

## Download and installation

Download from the [Releases page](https://github.com/WalterLyle/quick-launcher/releases/latest):

- **Installer:** `QuickLauncher-1.0.3-windows-setup.exe`. Installs for the current user without administrator access and provides a Start menu entry, an optional desktop shortcut, and an uninstaller.
- **Portable (no installation):** `QuickLauncher-1.0.3-windows-portable.zip`. Extract and run `QuickLauncher.exe`. Keep `portable.flag` beside the executable so updates use the portable package.

Starting with v1.0.2, both editions store lists, plans and settings in the current Windows user's `%LOCALAPPDATA%\QuickLauncher\items.xml` (normally on drive C). Switching editions or extracting a fresh copy uses the same data. If the shared file does not exist, the portable edition automatically copies its old `data\items.xml`, preserving all plans, delays and preferences and leaving the original file intact. An existing shared file takes priority and is never overwritten or automatically merged with an old list. Neither download includes a personal launch list. Uninstalling the installed edition preserves your list. Moving the portable program folder to another PC does not transfer settings; back up and copy the shared configuration separately.

Both editions share a single-instance restriction: exit the running launcher before starting another edition. The current release is not code-signed.

An **Update** button appears in the upper-right corner when a newer stable release is available. Click it to read the GitHub release notes, then choose **Update now** or **Later**. Confirming the update downloads the package, verifies SHA-256, updates and restarts automatically. Both editions preserve your list and settings. The installer upgrades the existing location; the portable edition replaces only application files and rolls back if replacement fails. After updating, the editor opens without automatically launching your items again. Failed downloads can be retried. The launcher checks once in the background each time it starts; check failures do not interrupt normal use.

## Usage

Start the installed edition from the Start menu or desktop. For the portable edition, run `QuickLauncher.exe` from the extracted folder. After building from source, run `dist\QuickLauncher.exe`.

Use **Switch to English / 切换回中文** in the bottom-left corner to change the interface language immediately, without restarting. The preference is saved alongside your list; changing languages preserves your items, selection and scroll position. Built-in controls in Windows file pickers follow the Windows display language.

Click **Advanced view** at the bottom left to show plan tabs and the **Delay (s)** column. **Back to simple view** hides these controls while continuing to use the same active plan and delays. The default window is 1120 × 692, approximately the golden ratio, and remains freely resizable.

- Start with **Plan 1**. The **＋** on the right adds and activates Plan 2, Plan 3, and so on. Clicking a tab immediately selects that plan for editing and launching. Plans, the active selection, and the view mode are saved automatically. Automatic startup uses the last selected plan too.
- Double-click a plan tab, or right-click and choose **Rename plan**, to give it a unique name of 1–40 characters. Names are saved automatically. **Delete plan** removes its launch entries and keeps original files. Deleting the active plan selects a neighbor; deleting the last one leaves a blank plan.
- Double-click a delay cell or select entries and choose **Set delay…** from the context menu. The dark, rounded dialog accepts whole seconds from 0 to 86400, with presets for immediate launch, 5, 10, and 30 seconds. Numbers above 86400 are automatically capped at 86400. Other invalid input shows an inline message and disables Save. Multiple entries can be edited together. All new entries default to 0 seconds and can be adjusted manually.
- All delays use one clock starting when you click Open. Two entries set to 10 seconds send requests in list order starting at second 10, without waiting another 10 seconds between them. Requests do not wait for applications to finish loading. **Cancel launch** stops pending requests and leaves already launched apps running.
- Entries sort automatically by increasing delay, preserving the current order within equal delays. Dragging is allowed only within the same delay group; dragging across groups keeps the usual cursor and insertion line, then leaves the order unchanged and explains the delay conflict after release.

Existing lists load as Plan 1, retaining their order, zero delays, language and automatic-open preferences. Configuration and backup locations are unchanged. Older versions can read the active plan's paths, but cannot use plans or delays; editing and saving with an older version overwrites the new settings, so keep a configuration backup before downgrading.

1. Drag `.lnk` shortcuts, files, or folders from File Explorer into the list, or use **添加文件** (Add files) / **添加文件夹** (Add folder). To add a website, click **添加网站** (Add website) and enter its address, such as `www.example.com`. Addresses without a scheme use `https://`. No local shortcut file is created. For a local HTML page, enter a URL such as file:///C:/pages/home.html. Consecutive pages with the same delay open together in list order in a new window of Chrome, Edge, Brave, Vivaldi or Chromium. If the default browser is unsupported, protocol handlers differ or the batch fails, pages open individually and the browser controls tab order.
2. Click **全部打开** (Open all) to send an open request for each entry and keep the launcher open.
3. Click **全部打开并退出本软件（Space）** (Open all and exit this launcher), or press Space in the main window, to open all entries and close the launcher when all requests succeed. Launched applications and documents remain open.

Running applications are skipped when they can be detected. This supports `.exe` entries and `.lnk` shortcuts targeting an `.exe`, matched by the full executable path. A skipped shortcut's arguments are not executed. If a process path cannot be read, the entry is opened as usual. Websites, files, and folders are opened normally; the launcher does not detect whether a browser tab, document, or folder window is already open.

Windows Shell handles shortcuts, preserving their targets, arguments, and working directories. Files use their default applications. A successful open request does not mean the target application has finished loading.

The list is saved automatically and restored on startup. Duplicate file paths are not added. Select entries and click **移除选中** (Remove selected), or press Delete, to remove them. **清空列表** (Clear list) only removes the saved entries; original files remain untouched. Both removal buttons are on the right side of the toolbar.

Hold a row for about 0.4 seconds, then drag it to the blue insertion line to reorder entries with the same delay. Drag near the top or bottom to scroll; press Esc to cancel. The new order is saved automatically and used to send launch requests from top to bottom. Hovering highlights the row and lifts its text slightly.

When an update is available, a blue dot appears at the bottom right of the system tray icon. Hover to see the available version; click the tray icon to open the window and use the update button.

If an entry cannot be opened, the launcher continues with the remaining entries, reports the failures, and stays open. Only one launcher instance can run per Windows session; starting it again attempts to show the existing window.

Run with normal user permissions. Running as administrator can prevent drag-and-drop from a normal File Explorer window.

Configuration and backup locations:

- Both editions: `%LOCALAPPDATA%\QuickLauncher\items.xml` and `items.xml.bak`.
- `portable.flag` and `--portable` select portable updates and no longer change the data location. Each Windows user has separate data.

## Development

The application uses C#, WinForms, and the .NET Framework 4.x compiler included with Windows. No Node.js, Python, .NET SDK, or third-party runtime dependencies are needed.

Run these commands from the project root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
$p = Start-Process .\dist\QuickLauncher.exe -ArgumentList '--self-test-background' -WindowStyle Hidden -Wait -PassThru
Get-Content .\tests\work\background-result.txt
```

This verifies plans, compatibility, delay sorting and timing, cancellation, and the tray update indicator without showing windows or launching real applications. The full `--self-test` includes visible UI and real launch checks; run it only when interactive testing is explicitly wanted and will not interrupt the user. Its report is `tests\work\result.txt`.

`src\Program.cs` contains the interface, list storage, and Shell launch logic. `tests\LauncherTests.cs` contains the self-tests.

The current 2D squirrel icon is `assets\QuickLauncher-dynamic.ico`. Its transparent source image is `assets\squirrel-dynamic.png`, and its generation prompts are recorded in `assets\DESIGN.md`. The build embeds the icon in the executable and window resources. After changing the source image, run `build-icon.ps1` to regenerate the multi-size ICO, then rebuild.

## Packaging and releases

Run `package-windows.ps1` locally to generate the Windows installer and portable ZIP. Building the installer requires the official Inno Setup 6 compiler; the application itself has no third-party runtime dependencies. To build only the portable ZIP:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\package-windows.ps1 -PortableOnly
```

GitHub Actions builds, tests, and packages commits to `main` and pull requests. Pushing a version tag matching `VERSION` publishes a GitHub Release after validation. See the [release procedure](docs/RELEASING.md) (Chinese).

## Privacy and license

QuickLauncher stores only the paths and URLs you add. It does not copy, move, or delete the original files. The source contains no telemetry or launch-list upload logic. Update checks contact this project's GitHub Releases API without uploading your list. Opening a website asks your default browser to visit that website.

`.gitignore` excludes personal lists, test output, build packages, downloaded tools, and common credential files. Release packages use an explicit file allowlist and do not include the developer's personal launch list.

This project is licensed under the [MIT License](LICENSE).

The interface embeds [Smiley Sans](https://github.com/atelier-anchor/smiley-sans) under the [SIL Open Font License 1.1](assets/fonts/OFL.txt); no font installation is required. Both download editions include the font license.
