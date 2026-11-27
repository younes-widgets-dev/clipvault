# ClipVault

A lightweight Windows clipboard history app. Everything you copy is saved automatically and stays saved even after you close or restart the laptop.

## Download

Get the latest `ClipVault.exe` from the [latest release](../../releases/tag/latest) (Assets -> ClipVault.exe). No installation needed: one portable file, no .NET required.

## Features

- Saves every copy automatically: text, images, and copied file paths
- Persistent: history is stored on disk (`%AppData%\ClipVault`) and survives restarts and shutdowns
- Press **Ctrl+Shift+V** anywhere to open your history, Enter or double-click to copy an item back
- Search through everything you copied
- Pin important items so they are never auto-deleted
- Runs quietly in the system tray, low RAM
- Optional "Run at Windows startup" toggle in the tray menu
- Right-to-left preview for Arabic text

## Usage

1. Put `ClipVault.exe` anywhere (e.g. Desktop or Documents) and run it.
2. It sits in the system tray (next to the clock) and records everything you copy.
3. Press **Ctrl+Shift+V** or double-click the tray icon to open the history.
4. Right-click the tray icon for options: startup toggle, clear unpinned history, exit.

## Notes

- Unsigned app: Windows SmartScreen may warn on first run. Click "More info" -> "Run anyway".
- History keeps the latest 500 unpinned items; pinned items are kept forever.

## Settings (v2)

Full control over the app: tray icon -> Settings, or the Settings button in the history window.

- Theme: Dark or Light
- Accent color for buttons (8 colors)
- Window opacity (50-100%)
- Font size (8-20)
- Window width/height in pixels and list width in pixels
- Always on top
- Remember window position (it reopens exactly where you left it)
- History limit (50-5000 items)
- Show/hide timestamps
- Run at Windows startup

All settings are saved in `%AppData%\ClipVault\settings.json` and apply instantly.
