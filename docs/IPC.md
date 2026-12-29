# Controlling HyprWin from scripts

`hyprwin msg <request>` sends a request to the running HyprWin and prints the answer as JSON. The exit code is 1 if
it is an error.

```powershell
hyprwin msg activewindow
hyprwin msg dispatch workspace 3
hyprwin msg dispatch layout grid
hyprwin msg dispatch workspace previous
hyprwin msg dispatch exec notepad.exe
(hyprwin msg windows | ConvertFrom-Json) | Where-Object workspace -eq "2"
```

| Request | Answer |
|---|---|
| `status` | `running` and `version`. Works while paused |
| `pause`, `resume` | Restore the desktop or resume managing it. Repeating either command is safe |
| `binds` | Current keyboard bindings with modifiers and virtual-key numbers. Program arguments for `exec` are omitted |
| `windows` | `hwnd`, `process`, `class`, `title`, `workspace`, `floating`, `fullscreen`, `pinned`, `pseudo`, `sticky`, `passthrough`, `group`, `groupActive`, `visible`, `minimized`, `focused`, `x`, `y`, `width`, `height` |
| `activewindow` | The same for the focused window, or `{}` |
| `workspaces` | Workspaces that are visible or have windows: `name`, `visible`, `focused`, `monitor`, `layout`, `preselect`, `windows` (a number) |
| `monitors` | `number`, `device`, `x`, `y`, `width`, `height`, `scale`, `workArea`, `workspace`, `previous`, `focused` |
| `dispatch <command> <argument>` | Runs a command from [CONFIG.md](CONFIG.md#shortcuts). `{"ok":true}` or `{"error":"..."}` |
| `dispatchwindow <hwnd> <command> [argument]` | Run an eligible window command against a specific visible managed window |
| `reload`, `quit` | Reloads the config, quits HyprWin. These also work while it is paused |
| `subscribe` | Stays connected and prints a line for every event |

`group` is an ordered array of decimal window handles, or null. `groupActive` identifies the selected tab.
`sticky` means Windows refused control of that window. `pinned` is a user-selected floating behavior.

```powershell
$active = hyprwin msg activewindow | ConvertFrom-Json
if ($active.hwnd) {
    hyprwin msg dispatchwindow $active.hwnd pseudo
    hyprwin msg dispatch focuswindow $active.hwnd
}
```

`dispatchwindow` accepts `pin`, `pseudo`, `centerwindow`, `togglefloating`, `fullscreen`, `movewindow`,
`resize`, `movetoworkspace`, `movetoworkspacesilent`, `movetomonitor`, `togglesplit`, `swapsplit`,
`togglegroup`, `groupwindow`, `ungroup` and `changegroupactive`. A command can have no effect when the
layout has no relevant split or the window is in the wrong mode. Use `dispatch focuswindow` to reveal a
hidden workspace or tab. Handles belong to the current Windows session and may be reused after a window closes.

Window events identify the handle and workspace. A workspace switch has null window fields.

```json
{"event":"focus","workspace":"2","process":"notepad.exe","class":"Notepad","title":"Untitled - Notepad","hwnd":124468}
{"event":"workspace","workspace":"2","process":null,"class":null,"title":null,"hwnd":null}
```

They are `window_open`, `window_close`, `focus` and `workspace`, the same as for `on()` in the config.

## Without the command line tool

Connect to the named pipe `\\.\pipe\hyprwin-<user name>`, write one line of UTF-8 with the request, and read one line
back. After `subscribe`, keep reading. One connection is good for one request. New fields may be added to answers.
Send the first line within five seconds. The limit is 16,384 UTF-16 code units before the newline.
Slow readers can be disconnected. Reconnect and query the current state before resuming event processing.

Only programs of the same user can connect. If HyprWin runs as administrator, they have to as well, because `exec`
would otherwise give them administrator rights.
