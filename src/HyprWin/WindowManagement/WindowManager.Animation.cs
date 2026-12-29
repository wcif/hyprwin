using HyprWin.Core;
using HyprWin.Logging;
using HyprWin.Rendering;
using HyprWin.Win32;
using static HyprWin.Win32.Native;

namespace HyprWin.WindowManagement;

/// <summary>
/// Moves and fades the real windows, one step per frame of the compositor. All decisions are made before: an
/// animation only delays when a window gets where the rest of the window manager already considers it to be.
/// </summary>
internal sealed unsafe partial class WindowManager
{
    /// <summary>A window that has not followed the last step gets the next one after this long, in ms.</summary>
    private const int SlowWindow = 100;

    public const uint FrameMessage = WM_APP + 10, LayeredMessage = WM_APP + 11;

    private (int X, int Y) _slide; // the direction in which new workspaces come in

    // ---- Starting -----------------------------------------------------------------------------

    internal const int ResizeDuration = 180;
    private static readonly Animation ResizeLanding = Config.DefaultAnimations["windows"] with { Duration = ResizeDuration };

    /// <summary>The settings for an animation of a window, with the global speed applied, or null if it should not happen.</summary>
    private Animation? AnimationFor(string name, ManagedWindow w, bool resizing = false)
    {
        var animation = _config.AnimationRules[name];
        if (!animation.Enabled || !(_config.Animations ?? _systemAnimations)) return null;
        if (w.Effects.NoAnimation) return null;
        if (resizing && animation == Config.DefaultAnimations["windows"]) animation = ResizeLanding;
        if (_config.AnimationSpeed == 1) return animation;
        return animation with { Duration = Math.Max(1, (int)(animation.Duration / _config.AnimationSpeed)) };
    }

    /// <summary>Brings a window to its target. False if Windows does not allow us to move it.</summary>
    private bool MoveToTarget(ManagedWindow w, bool resizing = false, Rect? placement = null)
    {
        if (w.Leaving) return true;
        if (_gesture is { Drag.Started: true } gesture && w == gesture.Window) return true;
        var to = placement ?? w.Target;
        if (w.Motion?.To == to && AnimationFor("windows", w) is not null) return true;
        bool opening = w.Opening;
        w.Opening = false;
        var animation = AnimationFor(opening ? "open" : "windows", w, resizing && !opening);
        if (w.Hidden || !w.OnScreen || IsZoomed(w.Hwnd) || IsFullscreen(w) || animation is null)
        {
            w.Motion = null;
            return Position(w, to);
        }
        if (opening)
        {
            var initial = to.Centered(animation.StartScale);
            if (initial == to) return Position(w, to);
            UpdateMargins(w);
            StartMotion(w, initial, to, animation, opening: true);
            return true;
        }
        var from = Window.Frame(w.Hwnd);
        // An older asynchronous request can still be in flight, even when we see the new target already.
        if (from == to && w.Motion is null) return true;
        UpdateMargins(w);
        StartMotion(w, from, to, animation);
        return true;
    }

    private void StartMotion(ManagedWindow w, Rect from, Rect to, Animation animation, bool workspace = false, bool opening = false)
    {
        double start = Now;
        (double, double, double, double) velocity = default;
        var previous = w.Motion;
        // Reverse from the last submitted slide frame, even if session I/O delayed this command.
        if (workspace && previous is { WorkspaceSlide: true, Published: { } frame }) from = frame;
        else if (previous is { Published: { } held } && (previous.Exchange != null || previous.DeferredPaint && !previous.PaintReady))
            from = held;
        else if (previous != null) from = previous.Sample(start, out velocity);
        var ghost = w.Motion?.Ghost;
        if (ghost != null && ghost.Screen != w.Workspace.Output?.Bounds)
        {
            ghost.Dispose();
            ghost = null;
        }
        w.Motion = new Motion { From = from, To = to, Animation = animation, Start = start, Velocity = velocity, Ghost = ghost, WorkspaceSlide = workspace, Opening = opening };
        w.Motion.SingleResize = !workspace && (_config.AnimationBackend == AnimationBackend.Ghost || w.Info.Class == "CabinetWClass")
            && (opening || from.Width != to.Width || from.Height != to.Height);
        // Only workspace slides should be clipped at the monitor boundary.
        if (!workspace && OutputAt(from) != w.Workspace.Output) w.Motion.Direct = true;
        if (previous != null) w.Motion.Published = previous.Published;
        PrepareGhost(w, w.Motion);
        if (!workspace)
        {
            w.Requested = to;
            if (!w.Tiled || to == w.Target) w.Corrections = 0;
        }
        StartFrames();
        if (previous != null) _clock.RequestFrame();
    }

    private void StartFade(ManagedWindow w, double to, Animation? animation)
    {
        if (animation is null || w.Layer is LayerState.None or LayerState.Refused)
        {
            w.Fade = null;
            SetAlpha(w, to);
            return;
        }
        w.Fade = new Fade { From = w.Alpha, To = to, Animation = animation, Start = Now };
        StartFrames();
    }

    private static bool CanSlide(ManagedWindow w) => w.Layer == LayerState.Ready
        && (!w.BorrowedAlpha || Layered.SimpleAlpha(w.Hwnd, w.Motion?.Ghost?.Hidden == true ? (byte)0 : Byte(w.Alpha)));

    /// <summary>Shows a window whose workspace became visible.</summary>
    private void Appear(ManagedWindow w)
    {
        bool interrupted = w.Leaving; // it was still on its way out
        // A slide translates the displayed window, including a native minimum
        // that exceeded its slot. Never animate that discrepancy as a resize.
        var home = interrupted && w.Motion is { WorkspaceSlide: true } ? Window.Frame(w.Hwnd) : Home(w);
        w.Hidden = w.Leaving = false;
        w.Rest = null;
        bool movable = !IsZoomed(w.Hwnd) && !IsFullscreen(w);
        if (!CanSlide(w) || AnimationFor("workspaces", w) is not { } animation)
        {
            w.Motion = null;
            w.Fade = null;
            SetAlpha(w, OpacityOf(w));
            if (movable && Window.Frame(w.Hwnd) != home) Request(w, home);
            ShowWindowAsync(w.Hwnd, SW_SHOWNA);
            return;
        }
        var (x, y) = SlideDistance(w, animation);
        var from = interrupted ? Window.Frame(w.Hwnd) : home.Moved(x, y);
        if (!interrupted)
        {
            SetAlpha(w, 0);
            if (movable && Window.Frame(w.Hwnd) != home) Request(w, home);
            ShowWindowAsync(w.Hwnd, SW_SHOWNA);
        }
        // The real window stays at home during a slide. Its thumbnail may still be halfway out.
        if (movable && (from != home || interrupted && w.Motion is { WorkspaceSlide: true }))
            StartMotion(w, from, home, animation, workspace: true);
        else w.Motion = null;
        StartFade(w, OpacityOf(w), animation);
    }

    /// <summary>Hides a window whose workspace is no longer visible.</summary>
    private void Leave(ManagedWindow w)
    {
        if (w.Group is not null || !CanSlide(w) || AnimationFor("workspaces", w) is not { } animation)
        {
            w.Motion = null;
            w.Fade = null;
            HideNow(w);
            return;
        }
        var home = Home(w);
        w.Leaving = true;
        if (!IsZoomed(w.Hwnd) && !IsFullscreen(w))
        {
            if (!w.Tiled) w.Rest = home;
            var (x, y) = SlideDistance(w, animation);
            var visible = Window.Frame(w.Hwnd);
            if (x != 0 || y != 0) StartMotion(w, visible, visible.Moved(-x, -y), animation, workspace: true);
            else w.Motion = null;
        }
        StartFade(w, 0, animation);
    }

    private void HideNow(ManagedWindow w)
    {
        w.Leaving = false;
        w.Border.Hide();
        if (!ShowWindowAsync(w.Hwnd, SW_HIDE))
        {
            w.Fade = null;
            SetAlpha(w, 1);
            Refused(w);
            return;
        }
        if (w.Rest is { } rest && Window.Frame(w.Hwnd) != rest) Request(w, rest);
        w.Rest = null;
    }

    /// <summary>Where the window is when nothing is animating it.</summary>
    private Rect Home(ManagedWindow w)
    {
        if (w.Tiled && !w.Fullscreen && !_config.FloatOnMinimumSize && w.Corrections == MaxCorrections)
            return Window.Frame(w.Hwnd);
        if (w.Tiled || w.Fullscreen) return w.Target;
        var outer = Window.OuterRect(w.Hwnd);
        var home = w.Rest ?? w.Motion?.To ?? new Rect(outer.X - w.Margins.X, outer.Y - w.Margins.Y, outer.Width - w.Margins.Width, outer.Height - w.Margins.Height);
        // Its workspace may have moved to another monitor while it was hidden.
        if (OutputAt(home) is { } from && w.Workspace.Output is { } to && !w.Sticky)
            home = home.Moved(to.WorkArea.X - from.WorkArea.X, to.WorkArea.Y - from.WorkArea.Y).Reachable(to.WorkArea);
        return home;
    }

    private (int X, int Y) SlideDistance(ManagedWindow w, Animation animation)
    {
        // The monitor host clips the image. The actual window stays on its own display.
        int distance = animation.Slide ? w.Workspace.Output?.Bounds.Width ?? 0 : 0;
        return (_slide.X * distance, _slide.Y * distance);
    }

    // ---- Running ------------------------------------------------------------------------------

    /// <summary>
    /// The clock follows the monitor, but it stands still while nothing on screen changes, such as when all windows
    /// that fade in are still transparent. The timer gets it going again.
    /// </summary>
    private double _lastFrame;

    private void StartFrames()
    {
        _clock.Start();
        SetTimer(_messageWindow, FrameTimer, 16, 0);
    }

    private void StopFrames()
    {
        _clock.Stop();
        KillTimer(_messageWindow, FrameTimer);
    }

    private static double Now => System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    public void OnFrameMessage()
    {
        _clock.FrameHandled();
        OnFrame();
    }

    // A slide may need a number of DWM registrations on one host. Hold only
    // that transition until all are ready or the bounded fallback deadline.
    private double _waitingSlide;

    private void StartReadySlides(double now)
    {
        if (_waitingSlide == 0) return;
        if (now - _waitingSlide < 80)
        {
            foreach (var w in _windows.Values)
                if (w.Motion is { WorkspaceSlide: true, Ghost: { Ready: false, Failed: false } } m && m.Start == _waitingSlide)
                    return;
        }
        foreach (var w in _windows.Values)
        {
            if (w.Motion is not { WorkspaceSlide: true } m || m.Start != _waitingSlide) continue;
            m.Start = now;
            if (w.Fade is { } fade) fade.Start = now;
        }
        _waitingSlide = 0;
    }

    private void OnFrame()
    {
        if (!Running) return;
        double start = Now;
        _lastFrame = start;
        if (_gesture is not null)
        {
            if (GetCursorPos(out var cursor)) TrackGesture(cursor);
            else EndGesture();
        }
        StartReadySlides(start);
        bool active = _gesture is not null || _waitingSlide != 0;
        VisualThread.BeginFrame();
        try
        {
            foreach (var w in _windows.Values)
            {
                if (w.Motion is null && w.Fade is null) continue;
                if (_waitingSlide != 0 && w.Motion is { WorkspaceSlide: true } slide && slide.Start == _waitingSlide) continue;
                if (w.Motion is not null) StepMotion(w, w.Motion, start);
                if (w.Fade is not null) StepFade(w, w.Fade, start);
                if (w.Motion == null && w.Fade == null) UpdateBorder(w);
                else w.Border.Move(w.Motion?.Published ?? Window.Frame(w.Hwnd), (float)Math.Min(1, w.Alpha / OpacityOf(w)));
                active |= w.Motion is not null || w.Fade is not null;
            }
        }
        finally { VisualThread.EndFrame(); }
        if (!active) StopFrames();
        if (Now - start > 30) Log.Debug($"Slow frame: {Now - start:0} ms");
        if (_dirty.Count > 0 || _events.Count > 0 || _tabsChanged) Finish();
    }

    private void PrepareGhost(ManagedWindow w, Motion motion)
    {
        if ((!motion.WorkspaceSlide && _config.AnimationBackend != AnimationBackend.Ghost) || motion.Direct || motion.Ghost != null || w.Layer != LayerState.Ready
            || !w.OwnsLayer && !(motion.WorkspaceSlide && w.BorrowedAlpha)
            || w.Workspace.Output is not { } output || motion.From == motion.To) return;
        motion.Ghost = new Ghost(w.Hwnd, w.Pid, output.Bounds, _clock);
        motion.Ghost.Publish(motion.From, motion.Opening ? (byte)0 : Byte(w.Alpha));
        motion.Published = motion.From;
    }

    private static bool Painted(ManagedWindow w, Motion motion, double now)
    {
        bool arrived = Window.OuterRect(w.Hwnd) == Outer(w, motion.To);
        if (motion.SingleResize && !motion.Redrawn && (arrived || now - motion.SentAt >= 120))
        {
            w.Redraw(motion);
            if (arrived && now - motion.SentAt < 120) return false;
        }
        return motion.CanReveal(now, arrived, GetUpdateRect(w.Hwnd, 0, 0)
            || motion.DeferredPaint && arrived && Window.ChildPaintPending(w.Hwnd));
    }

    private void Land(ManagedWindow w, Motion motion, double now)
    {
        if (!motion.Landing)
        {
            motion.Landing = true;
            motion.Published = motion.To;
            motion.SentAt = now;
            if (!w.Leaving && !motion.WorkspaceSlide && !(motion.SingleResize && motion.Sent != null) && !Request(w, motion.To))
            {
                Refused(w);
                return;
            }
        }
        if (!w.Leaving && (motion.SingleResize || motion.Ghost is { Hidden: true }) && !Painted(w, motion, now))
        {
            motion.Ghost?.Publish(motion.To, Byte(motion.WorkspaceSlide ? OpacityOf(w) : w.Alpha));
            return;
        }
        if (motion.WorkspaceSlide && motion.Ghost is { Hidden: true }) w.Alpha = w.Leaving ? 0 : OpacityOf(w);
        w.Motion = null;
        SetAlpha(w, motion.WorkspaceSlide && !w.Leaving ? OpacityOf(w) : w.Alpha);
        if (motion.ReturningFromTile != null) ScheduleSave();
        TellTaskbar(w);
    }

    private void StepMotion(ManagedWindow w, Motion motion, double now)
    {
        double elapsed = now - motion.Start;
        if (!w.StillExists) { w.Motion = null; return; }
        if (motion.Landing || elapsed >= motion.Animation.Duration)
        {
            Land(w, motion, now);
            return;
        }

        // A slow style worker can outlive the thumbnail budget. Give new windows
        // time to acquire the journalled layer before falling back to a visible move.
        double startupBudget = motion.SingleResize ? 160 : 33;
        if (_config.AnimationBackend == AnimationBackend.Ghost && w.Layer == LayerState.Pending && elapsed < startupBudget) return;
        PrepareGhost(w, motion);
        if (motion.Ghost is { } ghost)
        {
            if (!motion.WorkspaceSlide && !ghost.Ready && !ghost.Failed && elapsed < startupBudget) return;
            byte opacity = Byte(motion.WorkspaceSlide ? OpacityOf(w) : w.Alpha);
            if (ghost.Hide(motion.WorkspaceSlide && w.Leaving ? (byte)0 : opacity))
            {
                // Give the source the entire motion to repaint at its final size.
                // Explorer paints its folder view separately from the top-level frame.
                if (motion.SingleResize)
                {
                    if (motion.Sent == null)
                    {
                        (motion.Sent, motion.SentAt) = (Outer(w, motion.To), now);
                        if (!Request(w, motion.To)) { Refused(w); return; }
                    }
                    if (!motion.PaintReady && (motion.Opening || motion.DeferredPaint || !motion.Redrawn))
                    {
                        motion.PaintReady = Painted(w, motion, now);
                        if (!motion.PaintReady && (motion.Opening || motion.DeferredPaint)) return;
                    }
                    if (motion.Exchange is { } peer)
                    {
                        // The second ready folder releases both for the next batched
                        // frame. A failed or interrupted peer cannot hold up landing.
                        if (!peer.PaintReady && peer.Ghost is { Failed: false } && elapsed < startupBudget) return;
                        motion.Exchange = peer.Exchange = null;
                        if (peer.PaintReady) motion.Start = peer.Start = now;
                    }
                    if (motion.DeferredPaint && motion.Start == now) return;
                }
                var frame = motion.Sample(now, out _);
                motion.Published = frame;
                ghost.Publish(frame, opacity);
                return;
            }
            ghost.Dispose();
            motion.Ghost = null;
            motion.Direct = true;
        }
        // Without clipping, degrade workspace slides to a fade on the current monitor.
        if (motion.WorkspaceSlide) return;
        motion.Direct = true;
        if (motion.SingleResize)
        {
            IdleTrace.Event(w.Info.Class == "CabinetWClass" ? "ExplorerFallback" : "ResizeFallback", w.Hwnd, (uint)w.Layer);
            Land(w, motion, now);
            return;
        }
        motion.Opening = false;
        // Requests are queued in the app. One that is slow to redraw must skip steps, not work through a backlog.
        if (motion.Sent is { } sent && Window.OuterRect(w.Hwnd) != sent && now - motion.SentAt < SlowWindow) return;
        var next = motion.Sample(now, out _);
        motion.Published = next;
        (motion.Sent, motion.SentAt) = (Outer(w, next), now);
        if (!Request(w, next)) Refused(w);
    }

    private void StepFade(ManagedWindow w, Fade fade, double now)
    {
        if (w.Layer == LayerState.Pending)
        {
            // A stalled style worker must not keep the frame clock running forever.
            if (now - fade.Start >= 500)
            {
                w.Alpha = fade.To;
                w.Fade = null;
                if (w.Leaving) HideNow(w);
            }
            return;
        }
        if (w.Motion is { SingleResize: true, Opening: true, Redrawn: false }) return;
        double time = (now - fade.Start) / fade.Animation.Duration;
        if (w.Motion is not { WorkspaceSlide: true, Ghost: not null })
            SetAlpha(w, Math.Clamp(double.Lerp(fade.From, fade.To, fade.Animation.Curve.At(time)), 0, 1));
        if (time < 1) return;
        w.Fade = null;
        if (!w.Leaving) return;
        w.Motion = null;
        HideNow(w);
        UpdateLayer(w);
        StartSettling();
    }

    // ---- Opacity ------------------------------------------------------------------------------

    private double OpacityOf(ManagedWindow w) =>
        w.BorrowedAlpha || w.Fullscreen || w.NativeFullscreen ? 1
        : w.Effects.Opacity
            ?? (w.Hwnd == _active ? _config.ActiveOpacity : _config.InactiveOpacity);

    private void UpdateOpacity(ManagedWindow w)
    {
        if (!w.OnScreen) return;
        double opacity = OpacityOf(w);
        if ((w.Fade?.To ?? w.Alpha) != opacity) StartFade(w, opacity, AnimationFor("fade", w));
    }

    /// <summary>Gives the window the layered style if any setting needs it, or takes it away again.</summary>
    private void UpdateLayer(ManagedWindow w)
    {
        if (w.Sticky || w.NativeFullscreen) return;
        bool rule = w.Effects.Opacity < 1;
        bool wanted = rule || _config.ActiveOpacity < 1 || _config.InactiveOpacity < 1
            || AnimationFor("windows", w) is not null || AnimationFor("open", w) is not null
            || AnimationFor("fade", w) is not null || AnimationFor("workspaces", w) is not null;
        if (wanted && w.Layer == LayerState.None)
        {
            w.Layer = LayerState.Pending;
            // Start opaque. Only the manager can fade after journalling a successful style change.
            w.LayerTask = w.LayerTask.ContinueWith(_ =>
            {
                w.OwnsLayer = w.StillExists && Layered.Add(w.Hwnd, 255);
                MainThread.Post(() => OnLayered(w));
            });
        }
        else if (!wanted && w.Layer == LayerState.Ready && !w.Leaving)
        {
            RemoveLayer(w);
        }
    }

    private static void RemoveLayer(ManagedWindow w)
    {
        if (w.BorrowedAlpha)
        {
            if (w.StillExists && Layered.SimpleAlpha(w.Hwnd, 0))
                SetLayeredWindowAttributes(w.Hwnd, 0, 255, LWA_ALPHA);
            w.BorrowedAlpha = false;
        }
        (w.Layer, w.Fade, w.Alpha) = (LayerState.None, null, 1);
        w.LayerTask = w.LayerTask.ContinueWith(_ =>
        {
            if (w.OwnsLayer && w.StillExists) Layered.Remove(w.Hwnd);
            w.OwnsLayer = w.OwnsLayer && w.StillExists && (GetWindowLong(w.Hwnd, GWL_EXSTYLE) & WS_EX_LAYERED) != 0;
        });
    }

    private void OnLayered(ManagedWindow w)
    {
        if (_windows.GetValueOrDefault(w.Hwnd) != w || w.Layer != LayerState.Pending) return;
        w.BorrowedAlpha = !w.OwnsLayer && w.StillExists && Layered.SimpleAlpha(w.Hwnd, 255);
        if (w.BorrowedAlpha) (w.Alpha, w.Fade) = (1, null);
        if ((!w.OwnsLayer && !w.BorrowedAlpha) || !SaveSession())
        {
            w.BorrowedAlpha = false;
            if (w.OwnsLayer) RemoveLayer(w);
            (w.Layer, w.Fade, w.Alpha) = (LayerState.Refused, null, 1);
            Log.Debug($"{w} cannot be made translucent");
            return;
        }
        w.Layer = LayerState.Ready;
        UpdateLayer(w); // a reload may have disabled animations while the worker was running
        if (w.Layer == LayerState.Ready) SetAlpha(w, w.Alpha);
    }

    private static void SetAlpha(ManagedWindow w, double alpha)
    {
        if (w.Layer is LayerState.None or LayerState.Refused) return;
        if (w.BorrowedAlpha)
        {
            if (alpha is not (0 or 1)) return;
            if (alpha != w.Alpha && w.Motion?.Ghost?.Hidden != true && Layered.SimpleAlpha(w.Hwnd, Byte(w.Alpha)))
                SetLayeredWindowAttributes(w.Hwnd, 0, Byte(alpha), LWA_ALPHA);
            w.Alpha = alpha;
            return;
        }
        if (w.Layer == LayerState.Ready && w.Motion?.Ghost?.Hidden != true)
        {
            byte wanted = Byte(alpha);
            if (wanted != Byte(w.Alpha) || !GetLayeredWindowAttributes(w.Hwnd, out _, out var actual, out var flags)
                || (flags & LWA_ALPHA) == 0 || actual != wanted)
                SetLayeredWindowAttributes(w.Hwnd, 0, wanted, LWA_ALPHA);
        }
        w.Alpha = alpha;
    }

    private static byte Byte(double alpha) => (byte)Math.Round(alpha * 255);

    // ---- Corners ------------------------------------------------------------------------------

    private static readonly bool IsWindows11 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    /// <summary>Windows 11 rounds windows by 8px, by 4px, or not at all. Windows 10 cannot round them.</summary>
    private int CornerRadius => !IsWindows11 ? 0 : _config.Rounding switch { null or > 5 => 8, 0 => 0, _ => 4 };

    private void UpdateCorners(ManagedWindow w, bool restore = false)
    {
        if (!IsWindows11) return;
        const int Default = 0, None = 1, Round = 2, Small = 3;
        int wanted = restore || _config.Rounding is null ? Default : CornerRadius switch { 0 => None, 4 => Small, _ => Round };
        if (wanted == w.Corners) return;
        w.Corners = wanted;
        TraceWrite?.Invoke("Corners", w.Hwnd);
        DwmSetWindowAttribute(w.Hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, wanted, sizeof(int));
    }
}
