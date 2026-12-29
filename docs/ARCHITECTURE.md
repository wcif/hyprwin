# Architecture and feasibility

## The basic constraint

Hyprland *is* the compositor: every pixel and every input event goes through it. On Windows that is DWM,
which cannot be replaced or extended. HyprWin is an ordinary program that asks other programs' windows to
move. Almost every limit below follows from that.

## What Windows allows

"Measured" means tried on another process's window on Windows Server 2025 (build 26100, same base as
Windows 11 24H2) from CI.

| Hyprland feature | On Windows | Basis |
|---|---|---|
| Tiling, focus, floating | Works with `SetWindowPos` and WinEvents | Measured, in the end-to-end test |
| Border colour | `DWMWA_BORDER_COLOR` works on other processes' windows, but needs Windows 11 and has no width setting | Measured |
| Border width, gradients | Our own windows beneath the target, drawn by Windows' compositor | Implemented |
| Rounding | Only on Windows 11 and only Windows' own radii (`DWMWA_WINDOW_CORNER_PREFERENCE`): default, small, none. `rounding = 10` cannot be honoured exactly | Setting it: measured. Radii: [docs][corners] |
| Opacity, fading | Works by making the window layered. Some apps may misrender. A window that is closing cannot fade out, because it is gone when we hear of it | Implemented |
| Hiding windows (workspaces) | `DWMWA_CLOAK` is refused with `E_ACCESSDENIED`. `SW_HIDE` works. | Measured / documented |
| Native virtual desktops | `MoveWindowToDesktop` is refused with `E_ACCESSDENIED` for windows we do not own, and there is no documented way to switch desktops | Measured, [docs][vdesk] |
| Animation | We cannot transform another program's window, but can move it every frame. See below | Measured |
| Blur behind other apps | A blurred surface of ours beneath a translucent window. All four known methods show a solid colour without a GPU | Implemented, not seen working |
| SUPER shortcuts | A low-level keyboard hook can take them all except `Win+L` and `Ctrl+Alt+Del` | [PowerToys issue][winl] |
| Elevated windows | A normal process may not move them or see keys typed into them. HyprWin leaves them floating | Documented (UIPI). Not tested |

[corners]: https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/apply-rounded-corners
[vdesk]: https://learn.microsoft.com/en-us/archive/blogs/winsdk/virtual-desktop-switching-in-windows-10
[winl]: https://lightrun.com/answers/microsoft-powertoys-lowlevel_keyboard_event_datah-doesnt-seem-to-swallow-keyboard-events
[hook]: https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc

## Structure

```
src/HyprWin.Core/          no Windows dependency, unit tested on any OS
  Layouts/                 ILayout, DwindleLayout, MasterLayout, OrderedLayout, GridLayout, LayoutState
  Animation.cs             curves, gradients
  Workspaces.cs            which workspace is on which monitor
  Geometry.cs              gaps, "which window is to the left?"
  WindowClassifier.cs      tile, float or ignore
  Config.cs                every setting and its default
  BarConfig.cs, Fuzzy.cs   bar settings, launcher search
  LuaConfig.cs             runs init.lua; prelude.lua is its Lua side
  Commands.cs, Keys.cs     names of commands and keys
src/HyprWin/               the Windows program
  Program.cs               lifecycle, hidden message window, emergency hotkeys
  WindowManagement/        WindowManager: events and commands in, window positions out, animation. Session: crash recovery
  Input/                   keyboard and mouse hooks
  Rendering/               border windows, frame clock, error banner
  Win32/                   P/Invoke declarations, window queries, opacity, taskbar
  Ipc/                     named pipe server, and the client behind "hyprwin msg"
  UI/                      bar, launcher (WPF), tray icon
  Logging/
tests/HyprWin.Tests/       unit tests
tests/HyprWin.DesktopTests/ real windows on a private Win32 desktop, isolated session file
tests/HyprWin.Smoke/       end-to-end test: opens windows, presses keys, checks positions
```


```
WinEvents ──────────┐
display changes ────┤                       ┌─> SetWindowPos (async)
keyboard hook ──────┼─> WindowManager ──────┤
  (own thread)      │     │      ▲          └─> border windows
init.lua, IPC ──────┘     ▼      │
                        ILayout: windows + area -> boxes
```

## Decisions

**One thread owns all state.** Events, commands and layout run on the main thread, so there are no locks.
The keyboard hook has its own thread because [Windows silently removes a hook][hook] that takes longer than
its timeout (at most one second), and later a slow Lua callback must not delay typing.

**A hung app must not hang us.** Moves use `SWP_ASYNCWINDOWPOS`, and no message is ever sent to another
program and waited for.

**State is compared, not tracked.** Windows events arrive late, twice or out of order. Show, hide, minimize
and cloak events all lead to one function, `Sync`, that looks at the window as it is now and corrects our state.

**Apps that move themselves are corrected three times, then left alone.** Many apps restore their old
position just after opening. Fighting without a limit would loop with apps that enforce a minimum size, so
such a window may overlap its neighbour.

**Commands are strings with an argument** (`movefocus`, `left`). Shortcuts, Lua, the bar
and IPC share `WindowManager.Execute`.

**Shell windows are protected in one place.** `WindowClassifier` rejects them before any user rule, and
commands only act on windows that passed it. `close` sends `WM_CLOSE`, it never ends a process.

**Restoring.** The original placement of each window is saved before it is first tiled, and restored on
pause, quit and unhandled exceptions. A recovery entry can also hold the original normal placement in
Win32 workspace coordinates. Recovery checks the HWND, process id and window class. A successful restore
clears pending effects while retaining layout metadata. This is best effort because the target app controls
when it processes an asynchronous request.

**Workspaces are our own, and hide windows with `SW_HIDE`.** Native virtual desktops are out (see the table).
komorebi and GlazeWM can also cloak through an undocumented shell interface, which can break with any Windows
update. It could become an option, but not the only way.

**Recovery journal.** `session.json` lists hidden workspace and group members and is written
*before* they are hidden. The next start or `--restore` repairs an interrupted session.
The file also keeps windows on their workspace over a pause or restart.

**Layouts and groups.** A minimized or cloaked tile retains a suspended leaf. Its sibling gets the free
space until it returns. One member per group owns a leaf. Switching members replaces the handle at that
leaf. Detaching or closing the selected member promotes a sibling. Group membership and slot order
are saved separately. A saved tree is rebuilt from validated postorder pairs only when all live handles
match. Duplicate handles, missing leaves, invalid ratios and overly deep saved trees cause a fresh layout.
Ordinary layout edits use a delayed save. Hides always use the synchronous recovery path.

**Drag previews.** For same-workspace drops HyprWin computes the predicted frame with a copy of the
layout, including suspended windows, monitor scale and gaps. The preview changes when the target or
drop zone changes. A composition failure disables the affected visual while tiling continues.

**After showing or hiding, HyprWin waits a moment before it draws conclusions.** `ShowWindowAsync` returns before the
app has reacted, and in between a window that we just asked to appear looks like one that the user closed to the
tray. 250 ms after the last change, `Settle` compares everything once more.

**Input and motion.** The interaction model follows Hyprland’s [mouse binds](https://wiki.hypr.land/configuring/core/binds/devices/mouse/),
[nearest-corner resizing](https://wiki.hypr.land/configuring/layouts/dwindle-layout/) and
[per-animation curves](https://wiki.hypr.land/configuring/core/animations/).
The [mouse hook](https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelmouseproc) shares the
keyboard thread. It passes ordinary movement straight through. A concurrent set of eligible windows
limits gestures to managed targets, with a separate desktop wheel path. The manager samples hover every
25 ms, samples an active drag at frame cadence and applies the release coordinates even between frames.
A reload replaces the binding map and invalidates queued callbacks from the old Lua state.

**Recovery.** Layer changes start opaque. Only windows that accepted HyprWin’s style enter the recovery
record as layered. A failed write prevents fading. If a workspace switch would hide windows without a
record, the manager requests shutdown and restores placements. Tests force this failure on a private desktop.

**A bad config never replaces a good one.** init.lua runs in a fresh Lua state, and only a complete success is
applied. Errors carry the user's file and line. A Lua debug hook stops code that runs longer than two seconds.

**Lua: NLua.** It wraps the real Lua 5.4 and is still updated. MoonSharp is pure C#, but implements Lua 5.2
and its last release is years old. Hyprland itself has [configured in Lua since 0.55](https://wiki.hypr.land/Configuring/Start/)
with `hl.bind` and `hl.config`. HyprWin keeps the simpler `bind()` / `config = {}` form from the project
brief. Unknown settings will warn and not fail, so that configs survive version changes.

**Animations move the real windows.** The alternative was to animate a live DWM thumbnail in an overlay and move the
window once. On a virtual machine without a GPU, stepping real windows reached this many positions per second, with
the compositor at 57 to 61 Hz:

| | Moving | Resizing |
|---|---|---|
| Notepad | 57 | 57 |
| Explorer | 59 | 48 |
| Edge | 55 | 46 |

That is close enough to the compositor, and avoids what thumbnails bring: stretched content while resizing, and a
second picture of each window to keep in step. A window only gets its next step when it has reached the last one, so
a slow app skips steps and does not fall behind. A window that grows gets its final size with the first step and then
only slides (`Rect.Glide`). With a new size every frame, Explorer had no time to redraw and showed smeared leftovers of
its old content almost until the end. The price: when only a split moves, the window that grows does so at once.

**Animations never hold up decisions.** Layout, focus and workspaces change at once. An animation only delays when a
window arrives, so commands can be given faster than windows move.

**Borders use `Windows.UI.Composition`,** the public API on top of DirectComposition. It draws anti-aliased shapes and
gradients on the GPU and runs colour animations inside the compositor. It comes with the Windows SDK, so it adds no
third-party dependency, and it sets the minimum version to Windows 10 1809.

**Opacity needs the same care as hiding.** A window left transparent after a crash is as lost as a hidden one, so
`session.json` records it for recovery on the next start. Changing a window style waits for the app, so that happens on a
background thread.

**The bar and launcher use WPF on a thread of their own.** Text, rounded shapes and input fields are what WPF is good
at, and it is part of .NET. The window manager sends the UI thread a snapshot when something changed, and clicks come
back as commands, so slow drawing cannot delay window management, and an error there cannot stop it.

**The bar is a Windows "app bar",** the documented way to reserve space at the edge of a screen, so all programs
respect it. Explorer frees the space when HyprWin dies.

**The main thread never waits for another thread while it manages windows.** It has a COM apartment, and while such a
thread waits, Windows delivers window events to it, in the middle of whatever it was doing.

**IPC is a named pipe with lines of text and JSON,** so any language can use it without a library. It is only open to
programs of the same user at the same privilege level.
