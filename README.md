# Drive Menu

A tray icon that brings back the Windows 7 taskbar "Computer" toolbar: click it and browse **drive → folder → subfolder → file** in a cascading menu, level by level, without opening Explorer.

Windows 11 removed taskbar toolbars and has no public API for adding them back, so this lives in the system tray instead.

## Features

- Left- or right-click the tray icon to open a cascading menu of all your drives, plus Desktop, Documents and Downloads.
- Folders open as submenus (filled in on demand, so it's quick even on big drives). Click a file to open it.
- **Open this folder** at the top of every submenu opens it in File Explorer.
- **Right-click any item** for the normal Windows context menu (Delete, Send to, Open with, Properties, plus whatever your installed programs add). The cascade stays open.
- **Shift + right-click** for a short menu instead: Open, Open file location, Delete (to Recycle Bin). Drives and key system folders only get Open and Open location, so you can't delete them by accident.
- Hidden and system files are skipped, and each folder lists at most 150 files (use *Open this folder* for the rest).
- Single instance, no console window, tiny (one `.cs` file, no dependencies).

## Requirements

Windows 10 or 11. Nothing to install: it is built with the C# compiler that ships with Windows (.NET Framework 4).

## Build and run

```powershell
powershell -ExecutionPolicy Bypass -File Build-DriveMenu.ps1
.\DriveMenu.exe
```

Use `-OutDir <folder>` to write the exe somewhere other than next to the script. The build script also creates `DriveMenu.ico` from the standard Windows hard-drive icon the first time it runs.

To rebuild after changing the code, exit Drive Menu first (tray icon → *Exit Drive Menu*), because Windows locks a running `.exe`.

## Start with Windows

Press `Win+R`, type `shell:startup`, and put a shortcut to `DriveMenu.exe` in that folder. Delete the shortcut to undo it.

## Keeping the icon visible

Windows 11 hides new tray icons in the `^` overflow. Open **Settings → Personalization → Taskbar → Other system tray icons** and switch **Drive Menu** on.

## Notes

- Right-clicking a menu item is normally treated by WinForms as a click, which closes the whole menu. The app cancels that close for right-clicks so the cascade stays open.
- The Windows context menu is hosted through the shell's `IContextMenu` interfaces, so it shows exactly what Explorer would, including shell extensions.

## Alternatives

Drive Menu is a small, single-purpose tool. Other options worth a look:

- [ExplorerPatcher](https://github.com/valinet/ExplorerPatcher) restores the Windows 10 taskbar on Windows 11, including right-click **Toolbars → New Toolbar**. It is the closest thing to the real Windows 7/10 toolbar, but it patches `explorer.exe`, so behaviour can depend on your Windows build, and Microsoft doesn't support modifying the taskbar this way.
- [Quick Access Popup](https://www.quickaccesspopup.com/) is a popup menu of your favourite folders and files (AutoHotkey-based), opened with a hotkey or mouse button. It is built around favourites you set up, rather than browsing a whole drive.
- [Folder Menu](https://sourceforge.net/app/folder-menu/) is another long-standing popup folder menu.
- System Tray Menu is a free Microsoft Store app that shows a folder's contents as a tray menu.

I have not tested these side by side, so check each one's own page for what it currently supports.

## License

[MIT](LICENSE)
