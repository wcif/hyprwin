# Roadmap

## 0.9

Six layouts, Dwindle drop previews, tab groups, floating snap and pinning, pseudotiling, workspace history
and monitor commands. Recovery checks identities and records placements. The private desktop suite starts
a second client process to exercise real WinEvents, verifies tab recovery and checks the pipe protocol.
The CI workflow also builds a portable release. See [behavior and compatibility](PARITY.md).

## 0.8

Modifier drags, wheel navigation, vertical resizing in master stacks, manual Dwindle splits,
customizable opening motion and an option to keep native keyboard shortcuts.
Private desktop tests exercise real windows on Windows 10, including recovery failures and interrupted motion.

## Done

**1. Foundation:** lifecycle, window enumeration and events, positioning, logging, crash and exit restore.

**2. Window manager:** automatic tiling, dwindle, floating, focus, gaps, borders, DPI-scaled sizes.
Brought forward because the program is unusable without them: a built-in keymap, one layout per monitor,
and mouse swap and resize.

**3. Lua:** `init.lua`, settings, shortcuts, window rules, events, functions, reload on save, error banner.

**4. Input:** fullscreen, resizing and moving with the keyboard, master layout, layout switching, focus follows
mouse, split options. Floating windows now stay above tiled ones.

**5. Workspaces:** ten and more, special workspace, window assignments, layout and gaps per workspace, workspaces
shared between monitors, assignments that survive a restart, recovery of hidden windows after a crash.

**6. Visuals:** window, workspace, fade and border animations with custom curves, gradient borders, opacity, corner
sizes, experimental blur.

**7. Advanced:** named-pipe IPC, status bar with custom widgets, app launcher, tray icon, wallpaper, per-monitor
settings.

**Installer:** for the current user, with .NET included and an option to start with Windows.

### Not yet tested on real hardware

CI has one monitor at 100% scaling and runs as administrator. Please try, with `--debug`:

- two or more monitors, different scaling per monitor, plugging and unplugging. Which workspace goes where is
  covered by unit tests, but moving the actual windows is not
- windows running as administrator while HyprWin does not
- UWP apps (Settings, Calculator), games, fullscreen video
- Windows 10 global shortcuts, Explorer integration and installer on an interactive desktop
- `blur = true`, which needs a GPU

### Known limits

- The title bar stays visible in fullscreen (`Win+F`). An app's own fullscreen (usually `F11`) hides it.
- Vertical split positions in master reset when a window joins or leaves the layout.
- Tool palettes that belong to a window stay on screen when its workspace is hidden.
- Windows of programs running as administrator stay visible on every workspace.
- The bar does not show the icons of the Windows tray, because there is no documented way to get them. They stay on
  the taskbar.
- Minimized and cloaked slots survive while managed. Actual virtual desktop switches still need hardware testing.
- A window that closes disappears at once. Windows controls how maximized windows restore.
- Workspaces slide only a short way, because real windows would show up on the next monitor.
- After HyprWin was killed, corners changed by `rounding` stay that way until the app restarts.

## Ideas

Not planned in detail: a desktop overlay for widgets, app icons in the launcher, volume and network widgets, a
signed setup program, automatic updates.
