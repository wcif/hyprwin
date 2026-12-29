using System.ComponentModel;
using System.Diagnostics;
using HyprWin.Core;
using HyprWin.Core.Layouts;
using HyprWin.Logging;
using HyprWin.Win32;
using static HyprWin.Win32.Native;

namespace HyprWin.WindowManagement;

/// <summary>What shortcuts and scripts can do.</summary>
internal sealed unsafe partial class WindowManager
{
    public bool Execute(string command, string arg, nint target = 0)
    {
        if (!Running || _spaces.Outputs.Count == 0) return false;
        var selected = target == 0 ? Active() : _windows.GetValueOrDefault(target);
        if (target != 0 && (!Commands.CanTarget(command) || selected is not { OnScreen: true, Sticky: false }
            || !selected.StillExists || !IsWindowEnabled(target) || !Window.IsShown(target))) return false;
        EndGesture();
        Log.Debug($"Command: {command} {arg}");
        switch (command)
        {
            case "close":
                if (selected is { } c)
                {
                    bool active = GetForegroundWindow() == c.Hwnd;
                    if (PostMessage(c.Hwnd, WM_CLOSE, 0, 0) && active) c.ActiveCloseAt = Environment.TickCount64;
                }
                break;
            case "togglefloating": if (selected is { Sticky: false } f) ToggleFloating(f); break;
            case "movefocus": MoveFocus(Enum.Parse<Direction>(arg, ignoreCase: true)); break;
            case "movewindow": if (selected is { } m) MoveWindow(m, Enum.Parse<Direction>(arg, ignoreCase: true)); break;
            case "resize": if (selected is { } r) ResizeWindow(r, Enum.Parse<Direction>(arg, ignoreCase: true)); break;
            case "fullscreen": if (selected is { } s) ToggleFullscreen(s); break;
            case "togglesplit":
                if (selected is { Tiled: true, Workspace.Layout: DwindleLayout layout } tile && layout.ToggleSplit(tile.Hwnd))
                    _dirty.Add(tile.Workspace);
                break;
            case "swapsplit":
                if (selected is { Tiled: true, Workspace.Layout: DwindleLayout tree } swap && tree.SwapSplit(swap.Hwnd))
                    _dirty.Add(swap.Workspace);
                break;
            case "preselect":
                if ((selected?.Workspace ?? _spaces.Focused.Active).Layout is DwindleLayout d)
                    d.Preselect = Enum.TryParse<Direction>(arg, true, out var side) ? side : null;
                break;
            case "togglegroup" or "groupwindow" or "ungroup" or "changegroupactive":
                if (selected is null || !GroupCommand(selected, command, arg)) return false;
                break;
            case "focuswindow":
                if (_windows.GetValueOrDefault((nint)long.Parse(arg)) is not { Shown: true, Sticky: false } focus) return false;
                if (!focus.StillExists || !IsWindowEnabled(focus.Hwnd)) return false;
                SelectTab(focus);
                focus.Workspace.LastFocused = focus.Hwnd;
                if (!focus.OnScreen || _tabsChanged) SwitchTo(focus.Workspace);
                else Focus(focus);
                break;
            case "cycle": Cycle(selected, arg.ToLowerInvariant()); break;
            case "pin": if (selected is { Sticky: false, Fullscreen: false } pin && !pin.Workspace.IsSpecial) TogglePin(pin); break;
            case "centerwindow":
                if (selected is { Floating: true, Sticky: false, Fullscreen: false, Workspace.Output: { } screen } floating)
                {
                    var place = floating.Place;
                    var area = screen.WorkArea;
                    Nudge(floating, area.X + (area.Width - place.Width) / 2 - place.X,
                        area.Y + (area.Height - place.Height) / 2 - place.Y, 0, 0);
                }
                break;
            case "pseudo":
                if (selected is { Tiled: true } pseudo)
                {
                    pseudo.PseudoSize = pseudo.PseudoSize is null ? pseudo.NaturalSize : null;
                    _dirty.Add(pseudo.Workspace);
                }
                break;
            case "focusmonitor" or "movetomonitor" or "swapactiveworkspaces":
                if (_spaces.ResolveOutput(arg, command == "movetomonitor" ? selected?.Workspace.Output : null) is not { } output) return false;
                if (command == "focusmonitor") SwitchTo(output.Active);
                else if (command == "movetomonitor")
                {
                    if (selected is not { Sticky: false } moving) return false;
                    SendToWorkspace(moving, output.Active, true);
                }
                else
                {
                    _spaces.SwapActive(output);
                    _dirty.Add(output.Active);
                    _dirty.Add(_spaces.Focused.Active);
                    ShowAndHide(_spaces.Focused.Active);
                    _events.Enqueue(new("workspace", Workspace: _spaces.Focused.Active.Name));
                }
                break;
            case "layout": ChangeLayout(arg); break;
            case "workspace": SwitchTo(_spaces.Find(arg)); break;
            case "movetoworkspace": if (selected is { } t) SendToWorkspace(t, _spaces.Find(arg), follow: true); break;
            case "movetoworkspacesilent": if (selected is { } u) SendToWorkspace(u, _spaces.Find(arg), follow: false); break;
            case "togglespecialworkspace": ToggleSpecial(); break;
            case "wallpaper": SetWallpaperAsync(Environment.ExpandEnvironmentVariables(arg), null); break;
            case "exec": Exec(arg); break;
            default: Log.Warn($"Unknown command \"{command}\""); return false;
        }
        Finish();
        if (_keyboard && command is "movewindow" or "swapsplit" && selected is { Tiled: true, OnScreen: true }
            && GetForegroundWindow() == selected.Hwnd) WarpCursor(selected);
        return true;
    }

    private void TogglePin(ManagedWindow w)
    {
        if (!w.Floating) ToggleFloating(w);
        w.Pin = w.Pin is null ? w.Workspace.Output : null;
        ScheduleSave();
    }

    private void Cycle(ManagedWindow? current, string direction)
    {
        var workspace = current?.Workspace ?? _spaces.Focused.Active;
        var available = _windows.Values.Where(w => w.Workspace == workspace && w.OnScreen && !w.Sticky && IsWindowEnabled(w.Hwnd));
        if (direction == "last")
        {
            if (available.Where(w => w != current).MaxBy(w => w.FocusOrder) is { } last) Focus(last);
            return;
        }
        var order = workspace.Layout.Windows.Concat(available.Where(w => w.Floating).Select(w => w.Hwnd));
        var windows = order.Intersect(available.Select(w => w.Hwnd)).ToList();
        if (windows.Count == 0) return;
        int index = windows.IndexOf(current?.Hwnd ?? 0);
        if (index < 0) index = direction == "next" ? -1 : 0;
        Focus(_windows[windows[(index + (direction == "next" ? 1 : -1) + windows.Count) % windows.Count]]);
    }

    /// <summary>Commands only ever act on windows we manage, so never on the taskbar, desktop or other shell windows.</summary>
    private ManagedWindow? Active() => _windows.GetValueOrDefault(GetForegroundWindow()) is { OnScreen: true, Sticky: false, NativeFullscreen: false } w ? w : null;

    private void MoveFocus(Direction direction)
    {
        var active = Active();
        bool special = active is { Workspace.IsSpecial: true };
        var shown = _windows.Values.Where(w => w.OnScreen && w != active && w.Workspace.IsSpecial == special).ToList();
        nint? next = active is not null
            ? Geometry.Neighbor(active.Place, direction, shown.Select(w => (w.Hwnd, w.Place)))
            : shown.Find(w => w.Workspace == _spaces.Focused.Active)?.Hwnd;
        if (next is not { } hwnd)
        {
            if (!special && NeighborOutput(_spaces.Focused, direction) is { } output) SwitchTo(output.Active);
            return;
        }
        Focus(_windows[hwnd]);
    }

    private void WarpCursor(ManagedWindow w, Rect? destination = null)
    {
        if (!_keyboard || !_config.CursorWarping || !w.OnScreen || w.Sticky) return;
        var frame = destination ?? w.Place;
        if (frame.Width <= 0 || frame.Height <= 0 || !SetCursorPos(frame.X + frame.Width / 2, frame.Y + frame.Height / 2)) return;
        // The hover timer samples positions. Consume this move here, including any clipping by Windows.
        GetCursorPos(out _cursor);
        _cursorOutput = w.Workspace.Output;
        _hover.Warp(w.Hwnd, frame);
    }

    private void Focus(ManagedWindow w)
    {
        // Windows only lets the process that received the last input change the foreground window.
        SendKeys(0, ((ushort)0xE8, true));
        if (!SetForegroundWindow(w.Hwnd)) Log.Warn($"Windows refused to focus {w}");
        else WarpCursor(w);
        ScheduleStackCheck();
    }

    private void MoveWindow(ManagedWindow w, Direction direction)
    {
        if (w.Fullscreen) return;
        if (!w.Tiled)
        {
            var (x, y) = Step(w, direction);
            var destination = Nudge(w, x, y, 0, 0);
            AdoptOutput(w, destination);
            WarpCursor(w, destination);
            return;
        }
        nint? next = Geometry.Neighbor(w.Target, direction,
            _windows.Values.Where(o => o != w && o.Tiled && o.OnScreen && o.Workspace.IsSpecial == w.Workspace.IsSpecial).Select(o => (o.Hwnd, o.Target)));
        if (next is { } hwnd && _windows[hwnd].Workspace == w.Workspace)
        {
            w.Workspace.Layout.Swap(w.Hwnd, hwnd);
            if (GetForegroundWindow() == w.Hwnd)
            {
                w.Workspace.LastFocused = w.Hwnd;
                if (_config.FocusFollowsMouse && GetCursorPos(out var cursor))
                    _hover.Swap(w.Target, hwnd, cursor.X, cursor.Y);
            }
            _dirty.Add(w.Workspace);
        }
        else if (!w.Workspace.IsSpecial && NeighborOutput(w.Workspace.Output!, direction) is { } output)
        {
            MoveToWorkspace(w, output.Active, next ?? 0);
            _spaces.Focused = output;
        }
    }

    private Output? NeighborOutput(Output from, Direction direction)
    {
        var outputs = _spaces.Outputs;
        return Geometry.Neighbor(from.Bounds, direction, outputs.Select((o, i) => ((nint)i, o.Bounds)).Where(o => outputs[(int)o.Item1] != from)) is { } index
            ? outputs[(int)index] : null;
    }

    private void SendToWorkspace(ManagedWindow w, Workspace target, bool follow)
    {
        var source = w.Workspace;
        if (target == source || w.Sticky) return;
        w.Pin = null;
        MoveToWorkspace(w, target);
        target.LastFocused = w.Hwnd;
        if (follow) SwitchTo(target);
        else ShowAndHide(source);
    }

    private void ToggleSpecial()
    {
        if (!_spaces.Special.Visible)
        {
            SwitchTo(_spaces.Special);
            return;
        }
        _spaces.HideSpecial();
        _slide = (0, -1);
        ShowAndHide(_spaces.Focused.Active);
        _slide = default;
    }

    /// <summary>Moves the split next to a tiled window, or the right or bottom edge of a floating one.</summary>
    private void ResizeWindow(ManagedWindow w, Direction direction)
    {
        if (w.Fullscreen) return;
        var (x, y) = Step(w, direction);
        if (!w.Tiled)
        {
            Nudge(w, 0, 0, x, y);
            return;
        }
        if (w.PseudoSize is { } size)
        {
            w.PseudoSize = size with { Width = Math.Max(1, size.Width + x), Height = Math.Max(1, size.Height + y) };
            MarkResize(w.Workspace);
            return;
        }
        var layout = w.Workspace.Layout;
        if (x != 0 ? layout.MoveEdge(w.Hwnd, Direction.Right, x) || layout.MoveEdge(w.Hwnd, Direction.Left, x)
                   : layout.MoveEdge(w.Hwnd, Direction.Down, y) || layout.MoveEdge(w.Hwnd, Direction.Up, y))
            MarkResize(w.Workspace);
    }

    private (int X, int Y) Step(ManagedWindow w, Direction direction)
    {
        int step = OutputOf(w.Hwnd) is { } output ? Scaled(KeyboardStep, output) : KeyboardStep;
        return direction switch
        {
            Direction.Left => (-step, 0),
            Direction.Right => (step, 0),
            Direction.Up => (0, -step),
            _ => (0, step),
        };
    }

    private Rect Nudge(ManagedWindow w, int x, int y, int width, int height)
    {
        var from = Window.Frame(w.Hwnd);
        if (IsZoomed(w.Hwnd) || IsFullscreen(w)) return from;
        // Build on the previous destination, so rapid key repeats never lose a step.
        var r = w.Motion?.To ?? from;
        var target = new Rect(r.X + x, r.Y + y, Math.Max(1, r.Width + width), Math.Max(1, r.Height + height));
        UpdateMargins(w);
        if (AnimationFor("windows", w, resizing: width != 0 || height != 0) is { } animation) StartMotion(w, from, target, animation);
        else
        {
            w.Motion = null;
            Request(w, target);
        }
        return target;
    }

    private void ToggleFullscreen(ManagedWindow w)
    {
        if (!w.OnScreen || w.Sticky || OutputOf(w.Hwnd) is not { } output) return;
        w.Pin = null;
        w.Fullscreen = !w.Fullscreen;
        w.Corrections = 0;
        if (!w.Fullscreen) Taskbar.MarkFullscreen(w.Hwnd, false); // see TellTaskbar for the opposite
        if (w.Fullscreen)
        {
            PrepareToMove(w);
            SetWindowPos(w.Hwnd, 0, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS); // above floating windows
        }
        if (w.Tiled) _dirty.Add(w.Workspace);
        else if (w.Fullscreen)
        {
            w.Target = output.Bounds;
            MoveToTarget(w);
        }
        else Restore(w);
        ScheduleSave();
        UpdateOpacity(w);
        UpdateBorder(w);
        if (!w.Fullscreen) ScheduleStackCheck();
    }

    private void ChangeLayout(string arg)
    {
        var workspace = Active()?.Workspace ?? _spaces.Focused.Active;
        _spaces.SetLayout(workspace, Enum.TryParse<LayoutType>(arg, ignoreCase: true, out var type) ? type
            : workspace.LayoutType == LayoutType.Dwindle ? LayoutType.Master : LayoutType.Dwindle);
        _dirty.Add(workspace);
    }

    private void ToggleFloating(ManagedWindow w)
    {
        if (w.Sticky) return;
        if (w.Fullscreen) ToggleFullscreen(w);
        w.Pin = null;
        w.PseudoSize = null;
        w.Floating = !w.Floating;
        ScheduleStackCheck();
        ScheduleSave();
        if (w.Floating)
        {
            if (w.Tiled && w.Group == null)
            {
                // Keep the leaf and its ratios. Like a minimized tile it takes no space.
                w.Tiled = false;
                w.Parked = true;
                w.Workspace.Suspend(w.Hwnd, true);
                _dirty.Add(w.Workspace);
            }
            else Untile(w);
            if (w.OnScreen && !w.Hidden && w.Workspace.Output is { } output
                && w.Original is { ShowCmd: not SW_SHOWMAXIMIZED } original && w.NaturalSize is { Width: > 0, Height: > 0 }
                && !IsZoomed(w.Hwnd) && !IsFullscreen(w) && AnimationFor("windows", w) is { } animation)
            {
                var home = w.NaturalSize;
                if (OutputAt(home) is { } from && from != output)
                    home = home.Moved(output.WorkArea.X - from.WorkArea.X, output.WorkArea.Y - from.WorkArea.Y);
                UpdateMargins(w);
                StartMotion(w, Window.Frame(w.Hwnd), home.Reachable(output.WorkArea), animation);
                w.Motion!.ReturningFromTile = original;
                // Retain the placement until the final asynchronous move is observed.
            }
            else Restore(w);
        }
        else if (w.Shown)
        {
            if (w.Motion?.ReturningFromTile is { } original) w.Original = original;
            else w.NaturalSize = Window.Frame(w.Hwnd);
            Tile(w);
        }
        UpdateBorder(w);
    }

    private static void Exec(string command)
    {
        try
        {
            command = Environment.ExpandEnvironmentVariables(command);
            var (file, args) = File.Exists(command) || command.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? (command, "") : Commands.SplitCommandLine(command);
            using var _ = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
        }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException)
        {
            Log.Warn($"Cannot start \"{command}\": {e.Message}");
        }
    }
}
