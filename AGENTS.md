# HyprWin rules (read before every task)

## Goal
A Hyprland experience on Windows 10 22H2 (Windows 11 too) in C# / .NET 10.
Make the core correct and smooth. Add no features.

## Scope
Core: dwindle and master tiling, focus, swap, resize, Win+mouse drag and resize, float,
fullscreen, workspaces 1-10, scratchpad, monitors, window rules, config reload, gaps,
borders, animations, pause, quit, crash recovery.
Frozen (keep building and passing, nothing more): bar, launcher, tray, wallpaper, blur,
tab groups, grid/columns/rows/monocle, pin, pseudotile.

## Contract (each line needs an automated test or a written manual check)
1. A new window splits the focused tile: side by side if the tile is wider than tall.
2. Closing gives the space to the sibling. With focus-follows-mouse, prefer the window
   under the pointer after layout. Otherwise return focus to the previous window.
3. Layout slots never overlap and stay inside the work area with the configured gaps.
4. Keep the chosen split even if an app clips or exceeds its slot. No minimum-size
   retries, redistribution or auto-floating unless float_on_minimum_size is enabled.
   Only reserve one pixel per leaf where possible. bypass_size_limits is a separate
   opt-in for native track limits on final placement of responsive managed tiles.
5. Key bindings do what README.md says. Win+L stays with Windows.
6. Win+left drag moves a float or drops a tile (center = swap, edge = split).
   Win+right drag resizes from the nearest corner. Neither opens Start, clicks the app,
   captures a screenshot or flashes the display.
7. Leaving float or fullscreen restores the exact previous place.
8. Switching or moving workspaces never loses, shows or focuses the wrong window.
9. Unplugging a monitor moves its workspaces; plugging it back returns them.
10. Lock, sleep, resume and Explorer restart need no HyprWin restart.
11. Admin windows, UAC and fullscreen games cause no errors, holes or stuck keys.
12. Quit, pause and crash recovery keep current window positions and sizes. Show windows
    we hid, undo our opacity and decorations, remove the bar and restore the work area.
    Never replay a pre-session placement during cleanup or watchdog recovery.

## Lessons other window managers already paid for (handle each)
- Windows silently removes a slow low-level hook, often after sleep or lock.
  Keep callbacks trivial, detect missed input, reinstall.
  https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc
  https://github.com/RamonUnch/AltSnap/pull/771
- Sleep and wake send false display events: ignore, debounce, then reconcile.
  https://github.com/glzr-io/glazewm/pull/740
  https://github.com/glzr-io/glazewm/pull/1311
- Remember monitors by device id and verify before moving workspaces.
  https://github.com/glzr-io/glazewm/pull/1185
  https://github.com/LGUG2Z/komorebi/commit/9741b387
- Windows can vanish without events: reap dead and invisible ones.
  https://github.com/glzr-io/glazewm/pull/1220
  https://github.com/LGUG2Z/komorebi/commit/80b61189
- An Explorer restart leaves shell COM objects stale: recreate them.
  https://github.com/glzr-io/glazewm/pull/1273
- Trust focus events only from the real foreground window.
  https://github.com/glzr-io/glazewm/pull/725
  https://github.com/LGUG2Z/komorebi/commit/57b93a74
- App popups float or are ignored.
  https://github.com/glzr-io/glazewm/pull/941
  https://github.com/glzr-io/glazewm/pull/1051
- A killed window manager must not leave windows hidden: repair at next start.
  https://github.com/LGUG2Z/komorebi/commit/dc9b2e95

## Ghost animator (how motion becomes smooth)
Hide the real window, animate a live DWM thumbnail of it, move the real window once.
https://learn.microsoft.com/en-us/windows/win32/dwm/thumbnail-ovw
https://learn.microsoft.com/en-us/windows/desktop/api/dwmapi/nf-dwmapi-dwmregisterthumbnail
Read for design, do not copy:
https://github.com/cipheroute/komorebi
https://github.com/LGUG2Z/komorebi/blob/master/komorebi/src/animation/ghost.rs
- One click-through host per monitor: layered, transparent, no-activate, tool, topmost.
- Set the NonRudeHWND property before first show, or the shell treats it as fullscreen.
  https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-itaskbarlist2-markfullscreenwindow
- One thread owns hosts and borders; no locks shared with the window manager.
  https://github.com/LGUG2Z/komorebi/commit/aa353a71
- Stretch the full thumbnail to the destination. Verify all four edges on scaled displays.
  During a ghost resize, place the hidden client once at the start so it can repaint
  while the thumbnail moves. If the client owns its layer, resize once and redraw its children.
  https://github.com/LGUG2Z/komorebi/commit/1a36f398
- Every ghost lands on its own, with a timeout. None may stay on screen.
  https://github.com/LGUG2Z/komorebi/commit/365d705c
- Win+move and resize previews have a hollow outline with no dimming or backdrop.
  Keep the preview edges above the client while shrinking. Never promote the client itself.
  https://github.com/LGUG2Z/komorebi/commit/2560ee63
- An interrupted animation continues from its current position and speed.
- If hiding or thumbnails fail, move the real window as today.
- Registered thumbnails are 0 when idle. Closing is not animated.

## Default motion (from Hyprland's example config)
https://github.com/hyprwm/Hyprland/blob/main/example/hyprland.lua
- Move and open use a 300 ms critically damped spring, retimed from mass 1 and stiffness 238.12.
  Explicit keyboard and pointer resizes settle in 180 ms by default.
  Opening grows from 87%. The old damping 24.21 is opt-in.
- Workspaces slide one monitor width horizontally over 300 ms with bezier (0.5,0.5)(0.75,1).
  Wait up to 80 ms for the group, then publish the same displacement for each tile in one frame.
  Reversals keep the live thumbnails. Fade is optional.
  A fully opaque constant-alpha layer may join a slide. Journal its alpha for recovery
  and preserve the app's style. Leave translucent, color-key and per-pixel layers alone.
- Border color: 539 ms, bezier (0.23,1)(0.32,1).

## Safety
- No injection into processes, no patching DWM, no changed system files.
- Ask me before registry edits, scheduled tasks, certificates, elevation or installs.
- Never run HyprWin on my desktop without a watchdog that kills it after a time limit.
  Emergency: Ctrl+Alt+Shift+Q quits, Ctrl+Alt+Shift+P pauses.
- Test with windows you opened. Do not close or move mine without asking.

## Engineering
- Hook callbacks only queue and return. No call to another process may block.
- One thread owns window state. No allocations in the animation frame loop.
- A bug fix starts with a failing test. Warnings are errors.
- Say what you did not run. Never claim a check passed without its output.
- GlazeWM is GPL-3.0 and komorebi has its own license: learn behavior, never copy code.
- Open pull requests into core-1.0 of my fork, never into wcif's repo.

## Tokens
- One task per chat. Commit after each item and note it in docs/ISSUES.md.
- Search first; do not print large files whole.
- Run only the affected tests while working, the full suite once at the end.
- No web search unless blocked. Do not run long soaks in a chat: give me the command.
- Stop when the task is done. Do not start work that belongs to a later task.
