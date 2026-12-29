using HyprWin.Core;
using HyprWin.Core.Layouts;
using HyprWin.Rendering;
using HyprWin.Input;
using HyprWin.Win32;
using static HyprWin.Win32.Native;

namespace HyprWin.WindowManagement;

internal sealed partial class WindowManager
{
    private sealed record Gesture(ManagedWindow Window, PointerDrag Drag, bool Resize, int Minimum, Rect? Bounds);
    private Gesture? _gesture;
    private readonly List<Rect> _neighbors = [];

    // The drag itself uses SWP_NOZORDER. Don't raise the client over a protected foreground first.
    internal bool FocusForDrag(nint client, nint foreground) =>
        foreground != client && (foreground == 0 || _windows.ContainsKey(foreground)
            || (GetWindowLong(foreground, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0 && !_restricted(foreground));

    internal void OnPointer(InputHook.PointerEvent e)
    {
        if (!Running) return;
        if (e.Message == WM_CANCELMODE)
        {
            EndGesture();
            Finish();
            return;
        }
        if (e.Message == WM_MBUTTONDOWN)
        {
            Execute("togglegroup", "", e.Hwnd);
            return;
        }
        if (e.Message is WM_LBUTTONUP or WM_RBUTTONUP)
        {
            TrackGesture(e.At);
            EndGesture(e.At);
            Finish();
            return;
        }
        if (_dragged != 0) return;
        if (e.Message == WM_MOUSEWHEEL && e.Hwnd == 0)
        {
            if (_outputs.GetValueOrDefault(MonitorFromPoint(e.At, MONITOR_DEFAULTTONEAREST)) is { } desktop)
                ScrollWorkspace(desktop, e.Steps);
            return;
        }
        if (_windows.GetValueOrDefault(e.Hwnd) is not { OnScreen: true, Sticky: false, Fullscreen: false } w
            || !IsWindowEnabled(w.Hwnd) || IsZoomed(w.Hwnd) || IsFullscreen(w) || w.Workspace.Output is not { } output) return;

        EndGesture();
        _spaces.Focused = output;
        if (e.Message == WM_MOUSEWHEEL)
        {
            ScrollWorkspace(output, e.Steps);
            return;
        }

        if (FocusForDrag(w.Hwnd, GetForegroundWindow())) Focus(w);
        var frame = Window.Frame(w.Hwnd);
        var drag = new PointerDrag(frame, e.At.X, e.At.Y, Scaled(_config.DragThreshold, output));
        Rect? bounds = null;
        if (e.Message == WM_RBUTTONDOWN && w.Tiled && w.PseudoSize == null)
        {
            int left = frame.X, top = frame.Y, right = frame.Right, bottom = frame.Bottom;
            foreach (var o in _windows.Values)
            {
                if (!o.Tiled || !o.OnScreen || o.Workspace != w.Workspace || o == w) continue;
                left = Math.Min(left, o.Target.X);
                top = Math.Min(top, o.Target.Y);
                right = Math.Max(right, o.Target.Right);
                bottom = Math.Max(bottom, o.Target.Bottom);
            }
            bounds = new(left, top, right - left, bottom - top);
        }
        _gesture = new(w, drag, e.Message == WM_RBUTTONDOWN, 1, bounds);
        StartFrames();
    }

    private void ScrollWorkspace(Output output, int steps)
    {
        _spaces.Focused = output;
        var next = _spaces.FindRelative(steps);
        if (next != output.Active) SwitchTo(next);
        Finish();
    }

    internal void TrackGesture(POINT cursor)
    {
        if (_gesture is not { } gesture) return;
        var (w, drag, resize, minimum, bounds) = gesture;
        if (!w.OnScreen || !Window.IsShown(w.Hwnd) || IsZoomed(w.Hwnd) || _dragged != 0)
        {
            EndGesture();
            return;
        }
        bool first = !drag.Started;
        if (!drag.Advance(cursor.X, cursor.Y, out _, out _)) return;
        if (first)
        {
            if (!resize) w.Motion = null;
            UpdateMargins(w);
        }
        if (resize)
        {
            var outline = drag.Position(true, minimum, bounds);
            if (first) _preview.Show(0, outline, Scaled(3, w.Workspace.Output!), 0, 1, false, _config.ActiveBorder, null, null);
            else _preview.Move(outline, 1);
        }
        else
        {
            if (w.Tiled && _config.DropPreview) ShowDropPreview(w, cursor);
            var frame = drag.Position(false, minimum);
            if (!w.Tiled && _config.SnapDistance > 0 && OutputAt(frame) is { } output)
            {
                _neighbors.Clear();
                foreach (var o in _windows.Values)
                    if (o != w && o.OnScreen && !o.Sticky && !o.Fullscreen && o.Workspace.Output == output) _neighbors.Add(o.Place);
                frame = Geometry.Snap(frame, output.WorkArea, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_neighbors), Scaled(_config.SnapDistance, output),
                    2 * Scaled(_config.GapsIn, output));
            }
            Request(w, frame);
        }
    }

    private readonly BorderWindow _preview = new();
    private (ManagedWindow Over, Direction? Side)? _previewDrop;

    private Direction? DropSide(ManagedWindow over, POINT cursor) =>
        _config.DragSplit && over.Workspace.Layout is DwindleLayout ? Geometry.DropSide(over.Target, cursor.X, cursor.Y) : null;

    private void ShowDropPreview(ManagedWindow w, POINT cursor)
    {
        var space = w.Workspace;
        ManagedWindow? over = null;
        foreach (var o in _windows.Values)
            if (o != w && o.Tiled && o.OnScreen && o.Workspace == space && o.Target.Contains(cursor.X, cursor.Y))
            {
                over = o;
                break;
            }
        if (over is null)
        {
            _preview.Hide();
            _previewDrop = null;
            return;
        }
        var side = DropSide(over, cursor);
        if (_previewDrop == (over, side)) return;
        _previewDrop = (over, side);
        _preview.Hide();

        // Recompute only when crossing targets or zones. A copy keeps the live split ratios untouched.
        if (space.Layout.Capture().Restore(_config, space.Layout.Windows) is not { } copy) return;
        foreach (var suspended in space.Suspended) copy.Suspend(suspended, true);
        if (copy is DwindleLayout tree && side is { } edge) tree.MoveBeside(w.Hwnd, over.Hwnd, edge);
        else copy.Swap(w.Hwnd, over.Hwnd);
        var destination = Frames(space, copy).FirstOrDefault(pair => pair.Window == w).Frame;
        _preview.Show(0, destination, Scaled(3, space.Output!), 0, 1, false, _config.ActiveBorder, null, null);
    }

    private void CancelGesture()
    {
        _gesture = null;
        _previewDrop = null;
        _preview.Hide();
    }

    private void EndGesture(POINT? drop = null)
    {
        if (_gesture is not { } gesture) return;
        CancelGesture();
        var (w, drag, resize, minimum, _) = gesture;
        if (!drag.Started || !w.OnScreen) return;
        if (resize && drop is null) return;
        if (w.Tiled)
        {
            if (resize)
            {
                var (dx, dy) = drag.Delta;
                if (w.PseudoSize != null) w.PseudoSize = drag.Position(true, minimum);
                else drag.Resize(w.Workspace.Layout, w.Hwnd, dx, dy);
            }
            else if (drop is { } cursor) Drop(w, cursor);
            if (resize) MarkResize(w.Workspace);
            else _dirty.Add(w.Workspace);
        }
        else
        {
            var destination = drag.Position(resize, minimum);
            AdoptOutput(w, destination);
            if (!resize) return;
            var from = Window.Frame(w.Hwnd);
            if (from == destination) return;
            if (AnimationFor("windows", w, resizing: true) is { } animation) StartMotion(w, from, destination, animation);
            else Request(w, destination);
        }
    }
}
