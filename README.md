<div align="center">

<img src="docs/images/banner.svg" alt="Three monitors on a desk. A red wall keeps the mouse pointer off the locked monitor on the right; holding Ctrl lets it through." width="100%">

# Lock Monitor

**Keep your mouse pointer off a monitor until you actually want to go there.**

A small Windows tray tool for multi-monitor setups. Pick a screen and its edge becomes a wall.<br>
Hold <kbd>Ctrl</kbd> to cross over, stay as long as you like, leave whenever you want.<br>
It also switches monitors off without pulling the cable, and puts your windows back when a monitor returns.

[![Latest release](https://img.shields.io/github/v/release/gomble/Lock-Monitor?style=flat-square&label=release)](https://github.com/gomble/Lock-Monitor/releases/latest)
![Windows 10 | 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=flat-square)
![.NET Framework 4.8](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=flat-square)
![No installer](https://img.shields.io/badge/installer-none-2EA44F?style=flat-square)
![Single exe, about 80 KB](https://img.shields.io/badge/exe-~80%20KB-6E7781?style=flat-square)

[Download](https://github.com/gomble/Lock-Monitor/releases/latest) ·
[How it works](#how-it-works) ·
[Getting started](#getting-started) ·
[Usage](#usage) ·
[Configuration](#configuration) ·
[Under the hood](#under-the-hood) ·
[Known limitations](#known-limitations)

</div>

---

## Why

With three or four screens, the pointer keeps drifting onto the one you rarely use: the laptop panel next to
the dock, a dashboard, a presentation screen, the monitor with a video running. Then you go looking for it, or
you click something there by accident.

Lock Monitor turns the border of that screen into a wall. You can still get there with one key, but never by
accident.

## Features

- **Hard edge.** The pointer stops at the border and slides along it, as if the desktop ended there.
- **Hold to cross.** Hold <kbd>Ctrl</kbd> (or another modifier of your choice) to move onto a locked monitor.
- **Stay and leave freely.** Once you're on a locked monitor, release the key and keep working. Leaving is always allowed.
- **Handles Windows 11's _Ease cursor movement between displays_.** Jumps across the empty area next to an offset monitor are blocked too.
- **Any layout.** Lock one or several monitors. At least one always stays free.
- **Remembers the physical monitor.** Screens are identified by model and port, so the lock survives reboots, rearranging and docking.
- **Pixel-exact with mixed scaling.** Per-monitor DPI aware, so 100 % and 150 % screens side by side are no problem.
- **Switch monitors off.** Take a screen off the desktop from the tray menu, as if you had pulled the cable. It gets no
  signal and goes to standby. Switched back on, it returns at the same position, resolution and refresh rate.
- **Windows return to their monitor.** When a monitor comes back (redocking the laptop, switching a screen back on, a
  monitor waking up from standby), the windows Windows pushed off it go back to where they were, maximized ones
  included. Windows on the other monitors stay where they are.
- **One-click updates.** Lock Monitor checks GitHub for new releases once a day and updates itself from the tray menu.
- **Lightweight.** One small exe, no installer, no service. It runs on .NET Framework 4.8, which ships with Windows.

## How it works

| | Without the key | Holding <kbd>Ctrl</kbd> |
|---|:---:|:---:|
| Moving **onto** a locked monitor | ⛔ blocked, the pointer stops at the edge | ✅ |
| Moving around **on** a locked monitor you're already on | ✅ | ✅ |
| **Leaving** a locked monitor | ✅ | ✅ |

The key is only read, never captured: <kbd>Ctrl</kbd> keeps working normally in every application.

## Getting started

### Requirements

- Windows 10 (1903 or later) or Windows 11
- .NET Framework 4.8, already included in those Windows versions

### Download

Get the zip from the **[latest release](https://github.com/gomble/Lock-Monitor/releases/latest)** and extract it to a
fixed local folder, for example `%LOCALAPPDATA%\Programs\LockMonitor`. No installation needed.

> [!NOTE]
> The exe is not code-signed. Windows SmartScreen may show *Windows protected your PC*: click **More info**,
> then **Run anyway**. If Windows blocks the downloaded zip, right-click it, open **Properties** and tick
> **Unblock** before extracting.

### Build from source

You need the [.NET SDK](https://dotnet.microsoft.com/download) 8 or newer, or Visual Studio 2022.

```powershell
git clone https://github.com/gomble/Lock-Monitor.git
cd Lock-Monitor
dotnet build -c Release
```

The result is `bin\Release\net48\LockMonitor.exe` (plus `LockMonitor.exe.config`).

### First run

1. Start `LockMonitor.exe`. A monitor icon appears in the notification area of the taskbar
   (click the <kbd>^</kbd> arrow if it is hidden).
2. Right-click the icon and tick the screen to lock under **Gesperrte Monitore** (locked monitors).
   **Monitore identifizieren** (identify monitors) shows a large number on every screen so you know which is which.
3. That's it. Hold <kbd>Ctrl</kbd> whenever you want to move onto the locked screen.

> [!TIP]
> For autostart, copy the exe to a fixed local folder such as `%LOCALAPPDATA%\Programs\LockMonitor` first
> (not a synced folder like OneDrive), start it from there and enable **Mit Windows starten** (start with Windows).

## Usage

### Tray icon

| Icon | State |
|:---:|---|
| <img src="docs/images/icon-locked.png" width="32" alt="Red icon with a closed padlock"> | Lock active |
| <img src="docs/images/icon-off.png" width="32" alt="Green icon with an open padlock"> | Lock switched off. Double-click the icon to toggle. |
| <img src="docs/images/icon-idle.png" width="32" alt="Grey icon"> | Nothing to do: no monitor selected, or the locked monitor is not connected |

### Tray menu

> [!NOTE]
> The user interface is in German. Each entry is listed with its English meaning.

| Menu entry | Meaning |
|---|---|
| **Sperre aktiv** | Lock enabled. Master switch, same as double-clicking the icon. |
| **Gesperrte Monitore** | Locked monitors. Tick one or more screens. Numbers count from left to right and can differ from the numbers in the Windows display settings. |
| **Monitore identifizieren** | Identify monitors. Shows each screen's number for three seconds. |
| **Monitore ein-/ausschalten** | Switch monitors on/off. Ticked screens are on. Untick one to switch it off; screens that are off are listed as **aus** (off). The primary display can't be switched off, same as in the Windows settings. |
| **Fenster auf ihren Monitor zurückholen** | Bring windows back to their monitor (on by default). |
| **Zum Wechseln gedrückt halten** | Hold to cross. Choose the key: **Strg** (Ctrl, default), **Strg rechts** (right Ctrl), **Umschalt** (Shift) or **Strg + Umschalt** (Ctrl + Shift). |
| **Mit Windows starten** | Start with Windows |
| **Nach Updates suchen** | Check for updates. Reads **Update auf … installieren** (install update …) when a new version is available. |
| **Beenden** | Exit |

Only modifier keys can be chosen, on purpose: a held letter would type into the active window, releasing
<kbd>Alt</kbd> on its own opens menu bars, and releasing <kbd>Win</kbd> opens the Start menu.

### Switching a monitor off

Switching off does the same as **Disconnect this display** in the Windows display settings: the screen leaves the
desktop, its windows move to the other screens, and the monitor drops into standby because it no longer gets a signal.
Windows remembers this, so the screen stays off after a restart until you switch it back on.

To switch it back on, tick it again in the menu. Without Lock Monitor, any of these works too:

- <kbd>Win</kbd>+<kbd>P</kbd> → **Extend**
- **Settings → System → Display**, select the screen → **Extend desktop to this display**

### Windows back on their monitor

Lock Monitor notes every two seconds where each window is, separately for every combination of connected monitors.
When a monitor returns, it waits until Windows has finished rearranging (about 2.5 seconds), then moves each window that
belongs on that monitor back to its old position and state: normal, snapped, maximized or minimized. Windows that
Windows minimized on disconnect are opened again. The window you are working in keeps the focus.

Windows 11 has a similar option, *Remember window locations based on monitor connection*. Both can stay on: Lock
Monitor only moves windows that are still on the wrong monitor once Windows is done.

### Updating

Click **Nach Updates suchen**. If a newer release exists, Lock Monitor shows its version and asks before doing
anything. It then downloads the new `LockMonitor.exe` from the GitHub release, checks it, swaps it in and restarts.
Settings and autostart stay as they are. The restart usually takes a few seconds. The first start of a new exe can take
up to about 15 seconds while Windows security checks the file; the old version keeps running until then.

A minute after starting, and then once a day, Lock Monitor looks for a new release by itself. It only tells you about it
(a notification and the menu entry **Update auf … installieren**) and never installs without your click. This is an
anonymous HTTPS request to `api.github.com`. Set `update_check=0` in the settings to turn it off; the menu entry keeps
working.

> [!NOTE]
> Versions before 1.2.0 have no updater. Install 1.2.0 by hand once; later versions are one click.

## Configuration

Everything is configured from the tray menu and saved automatically to `%APPDATA%\LockMonitor\settings.ini`.
The file is plain text if you prefer to edit it:

| Key | Values | Meaning |
|---|---|---|
| `hold_key` | `Ctrl`, `RCtrl`, `Shift`, `CtrlShift` | Key to hold to move onto a locked monitor |
| `locked` | device path | One line per locked monitor |
| `restore_windows` | `1`, `0` | Bring windows back to their monitor |
| `update_check` | `1`, `0` | Look for a new release once a day |
| `off` | written by Lock Monitor | Position, resolution, refresh rate, rotation and scaling of a monitor switched off from the menu, so it comes back the same way |

```ini
hold_key=Ctrl
locked=\\?\DISPLAY#ABC1234#5&1a2b3c4d&0&UID4352#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}
restore_windows=1
update_check=1
```

Lines starting with `#` are comments.

To see every monitor with its name, device path, physical coordinates and DPI, run:

```powershell
.\LockMonitor.exe --list | Out-String
```

```text
1: DELL U2723QE  \\.\DISPLAY2  X=-2560 Y=0  2560x1440  DPI=96
   Key: \\?\DISPLAY#ABC1234#5&1a2b3c4d&0&UID4352#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}
2: Integrierter Bildschirm  \\.\DISPLAY1  X=0 Y=0  3840x2160  DPI=144  (Hauptbildschirm)
   Key: \\?\DISPLAY#DEF5678#5&1a2b3c4d&0&UID4353#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}
-: LG HDR 4K  (ausgeschaltet)
   Key: \\?\DISPLAY#GHI9012#5&1a2b3c4d&0&UID4354#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}
```

_Hauptbildschirm_ marks the primary display, _Integrierter Bildschirm_ the built-in laptop screen and
_ausgeschaltet_ a connected monitor that is switched off. Errors, if any, are written to `%APPDATA%\LockMonitor\lockmonitor.log`.

## Under the hood

```mermaid
flowchart TD
    A(["Mouse moves"]) --> B{"Lands on a<br/>locked monitor?"}
    B -- no --> OK(["Move"])
    B -- yes --> C{"Already allowed<br/>on that monitor?"}
    C -- yes --> OK
    C -- no --> D{"Hold key<br/>pressed?"}
    D -- yes --> OK
    D -- no --> X(["Block and slide<br/>along the edge"])
```

- **Low-level mouse hook.** A `WH_MOUSE_LL` hook runs on its own high-priority thread. For every move it works out
  which monitor the pointer will land on. If that is a locked monitor and the hold key is up (`GetAsyncKeyState`),
  the move is dropped and the pointer is placed at the edge of its current monitor, so it slides along the border.
- **Gap prediction.** With _Ease cursor movement between displays_, Windows moves the pointer across the empty area
  next to an offset monitor. The hook then sees a point outside every monitor, determines which monitor lies beyond
  the crossed edge and treats the move as entering it. Jumps to free monitors keep working.
- **Entitlement.** Lock Monitor remembers the last position the pointer was allowed to be at. Being on a locked
  monitor only counts if the pointer got there legitimately: with the key held, or because it was already there when
  the lock was switched on. Any other route, such as another app calling `SetCursorPos`, is undone on the next mouse event.
- **Safety net.** A poller (about every 15 ms) catches whatever gets past the hook, for example input over elevated
  windows. If Windows silently removes the hook, which it does with hooks that respond too slowly, it is reinstalled.
- **Physical pixels everywhere.** The app is per-monitor DPI aware (v2) through its manifest, so hook coordinates,
  cursor position and monitor bounds all use the same physical pixels.
- **Stable monitor identity.** Monitors are stored by their device interface path, which identifies the physical
  monitor and the port it is connected to.
- **Switching off and on.** Uses the Windows display configuration API (`QueryDisplayConfig` / `SetDisplayConfig`),
  the same mechanism as the display settings. Switching off removes the monitor's display path. Switching on restores
  the saved source mode (position and resolution) together with refresh rate, rotation and scaling, and validates the
  result before applying it. Without saved values, it uses Windows' own stored configuration for that set of monitors.
- **Window positions.** Snapshots are taken per set of connected monitors and only while the arrangement is stable, so
  a snapshot never contains the positions Windows produced while rearranging. A window is moved back only if its
  monitor has just returned, or if it was on that monitor right before the change and Windows pushed it away. All moves
  are sent asynchronously and without activation, and windows of hung programs are skipped.
- **Updates.** The new exe is downloaded next to the running one and must match the SHA-256 digest GitHub publishes for
  the release asset, the expected size, and the assembly name and version of the release. Only then is the running exe
  renamed to `.old` (Windows allows that for a running program) and the new one moved into its place, with rollback if
  that fails. The new process waits for the old one to exit and removes `.old`. The digest proves the download is
  intact; it comes from the same GitHub release, so it doesn't replace a code signature.

<details>
<summary><b>Project structure</b></summary>

```text
src/
├── Program.cs       Entry point, single-instance check, --list
├── TrayApp.cs       Tray icon, menu, reaction to display changes
├── CursorGuard.cs   Mouse hook, polling safety net, entitlement
├── DisplayConfig.cs Switching monitors off and on (display configuration API)
├── WindowKeeper.cs  Window snapshots and moving windows back to their monitor
├── Updater.cs       Update check and self-update from GitHub releases
├── Monitors.cs      Monitor enumeration and geometry (pure arithmetic)
├── Settings.cs      settings.ini, hold keys, autostart, log
├── Ui.cs            Tray icons (drawn at runtime), identify overlay
└── Native.cs        Win32 P/Invoke declarations
app.manifest         Per-monitor DPI awareness (v2)
```

</details>

## Known limitations

- **A monitor in the middle.** If the locked monitor sits between two others, the one behind it can only be reached
  by crossing the locked one, so you need the key for that too.
- **Moving windows with the keyboard.** <kbd>Win</kbd>+<kbd>Shift</kbd>+<kbd>←</kbd>/<kbd>→</kbd> still moves windows
  onto a locked monitor. Only the pointer is locked.
- **Elevated windows.** Over windows running as administrator, a non-elevated hook may not see mouse input. The safety
  net then pulls the pointer back, but it can show up on the locked monitor for a split second.
- **Pointer location on Ctrl.** If _Show location of pointer when I press the CTRL key_ or PowerToys _Find My Mouse_ is
  enabled, its animation appears every time you cross. Choose **Strg rechts** (right Ctrl) or **Umschalt** (Shift) instead.
- **The primary display can't be switched off.** Make another screen the main display in the Windows settings first.
- **Monitors that vanish in standby.** Some monitors (often DisplayPort) disconnect completely when they go to standby.
  Windows no longer sees them, so they can't be switched on by software. The menu then shows them as _nicht erkannt_
  (not detected). Press the monitor's power button, or use <kbd>Win</kbd>+<kbd>P</kbd> → **Extend**.
- **Window positions live in memory.** They are kept while Lock Monitor runs, through sleep and hibernation, but not
  across a restart of Lock Monitor or Windows.
- **Elevated windows can't be moved back.** Windows doesn't let a normal program move windows of programs running as
  administrator.
- **Updates need write access to Lock Monitor's folder.** In a protected folder such as `C:\Program Files`, the updater
  offers to open the release page instead. Keep the exe in a folder of your own, for example
  `%LOCALAPPDATA%\Programs\LockMonitor`.
