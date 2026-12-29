HyprWin is a tiling window manager for Windows 10 and 11, inspired by Hyprland.

## HyprWin 0.9.1 for Windows x64

Download **hyprwin.exe** for the standalone Daily build. It includes .NET and runs until you quit.
You can also use `HyprWin-Setup-0.9.1.exe` for a per-user installation or extract
`HyprWin-0.9.1-win-x64.zip` to run the portable folder. SHA-256 hashes are in `SHA256SUMS.txt`.
These builds are unsigned.

New configurations enable ghost animations, critical damping, sliding workspaces and bypassing native
size limits on final tile placement. Existing settings in `%USERPROFILE%\.config\hyprwin\init.lua` are preserved.

`Ctrl+Alt+Shift+P` pauses or resumes HyprWin. `Ctrl+Alt+Shift+Q` quits it. After a forced stop,
reopen HyprWin or run `hyprwin.exe --restore` to recover hidden windows. Recovery now runs without
a separate watchdog process.

## What it does

- Tiles windows automatically, with dwindle and master layouts, floating and fullscreen windows
- Ten workspaces and a scratchpad, shared between monitors as in Hyprland
- Configured in Lua, applied as soon as you save the file
- Animations, gradient borders, opacity
- Status bar with your own widgets, app launcher, control from scripts

See the [key bindings](https://github.com/masthierryi/hyprwin/blob/v0.9.1/README.md#keys)
and [configuration reference](https://github.com/masthierryi/hyprwin/blob/v0.9.1/docs/CONFIG.md).
