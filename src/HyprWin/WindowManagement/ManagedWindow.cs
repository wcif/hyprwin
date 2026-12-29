using HyprWin.Core;
using HyprWin.Rendering;
using HyprWin.Win32;

namespace HyprWin.WindowManagement;

/// <summary>A window on its way from one place to another. Rectangles are frames, as the user sees them.</summary>
internal sealed class Motion
{
    public required Rect From, To;
    public required Animation Animation;
    public double Start;
    public (double X, double Y, double Width, double Height) Velocity;

    public Rect Sample(double now, out (double X, double Y, double Width, double Height) velocity)
    {
        velocity = default;
        double t = Math.Clamp((now - Start) / Animation.Duration, 0, 1);
        if (t == 1) return To;
        if (WorkspaceSlide && From.Width == To.Width && From.Height == To.Height)
        {
            double progress = Animation.Curve.At(t);
            return From.Moved((int)Math.Round((To.X - From.X) * progress), (int)Math.Round((To.Y - From.Y) * progress));
        }
        if (!Animation.Spring) return Rect.Glide(From, To, Animation.Curve.At(t));
        double scale = (double)Spring.Duration / Animation.Duration;
        double seconds = Spring.Duration * t / 1000;
        var x = Spring.Frame(From.X, To.X, Velocity.X / scale, seconds, Animation.Critical);
        var y = Spring.Frame(From.Y, To.Y, Velocity.Y / scale, seconds, Animation.Critical);
        var width = Spring.Frame(From.Width, To.Width, Velocity.Width / scale, seconds, Animation.Critical);
        var height = Spring.Frame(From.Height, To.Height, Velocity.Height / scale, seconds, Animation.Critical);
        velocity = (x.Velocity * scale, y.Velocity * scale, width.Velocity * scale, height.Velocity * scale);
        return new((int)Math.Round(x.Position), (int)Math.Round(y.Position),
            Math.Max(1, (int)Math.Round(width.Position)), Math.Max(1, (int)Math.Round(height.Position)));
    }
    public Rect? Sent; // the outer rectangle last asked for
    public Rect? Published; // last frame actually submitted to the thumbnail or client
    public double SentAt;
    public Ghost? Ghost;
    public bool Landing, Direct;
    public bool WorkspaceSlide, Opening;
    public bool SingleResize, Redrawn, DeferredPaint, PaintReady;
    public Motion? Exchange;
    private bool _acknowledged;

    public bool CanReveal(double now, bool atTarget, bool paintPending = false)
    {
        if (now - SentAt >= 120) return true;
        if (!atTarget || paintPending)
        {
            _acknowledged = false;
            return false;
        }
        // WM_WINDOWPOSCHANGED can precede WM_PAINT. Keep a changed size
        // covered through the next frame, without delaying ordinary moves.
        if (_acknowledged || (From.Width, From.Height) == (To.Width, To.Height)) return true;
        _acknowledged = true;
        return false;
    }
    // If a float is immediately tiled again, keep its real saved placement instead of a mid-animation frame.
    public Native.WINDOWPLACEMENT? ReturningFromTile;
}

internal sealed class Fade
{
    public required double From, To;
    public required Animation Animation;
    public double Start;
}

/// <summary>Whether we can control the window's opacity, see <see cref="Layered"/>. Refused is final.</summary>
internal enum LayerState { None, Pending, Ready, Refused }

internal sealed class ManagedWindow(nint hwnd, uint pid, WindowInfo info, Workspace workspace)
{
    public nint Hwnd { get; } = hwnd;
    public uint Pid { get; } = pid;
    public bool StillExists => Native.GetWindowThreadProcessId(Hwnd, out uint current) != 0 && current == Pid;
    public WindowInfo Info { get; } = info; // as it was when the window opened
    public required WindowRule Effects { get; set; }
    public string Title { get; set; } = info.Title;
    public Workspace Workspace { get; set; } = workspace;
    public bool Floating { get; set; }
    public Output? Pin { get; set; }
    public Rect? PseudoSize { get; set; }
    public Rect NaturalSize { get; set; } = Window.Frame(hwnd);
    public long FocusOrder { get; set; }
    public long? ActiveCloseAt { get; set; }

    /// <summary>Has a slot in the layout, possibly suspended while minimized or cloaked.</summary>
    public bool Parked { get; set; }
    public bool Tiled { get; set; }

    /// <summary>The app wants it on screen: not minimized, not closed to the tray. Stays true while its workspace is hidden.</summary>
    public bool Shown { get; set; }

    /// <summary>We hid it, because its workspace or tab is not visible.</summary>
    public bool HideObserved { get; set; }
    public bool ActivatedAfterHide { get; set; }
    public bool Hidden { get; set; }

    /// <summary>Windows does not let us control it (it runs as administrator), so it stays on screen on every workspace.</summary>
    public bool Sticky { get; set; }

    public WindowGroup? Group { get; set; }
    public bool OnScreen => Shown && (Sticky || (Workspace.Visible && (Group is null || Group.Active == this)));

    /// <summary>We made it cover the monitor. Apps that do so themselves (F11) are detected separately.</summary>
    public bool NativeFullscreen { get; set; }
    public bool Fullscreen { get; set; }

    /// <summary>Where the layout wants the window. Only meaningful while it is tiled or fullscreen.</summary>
    public Rect Target { get; set; }
    public Rect LayoutBox { get; set; } // before inner and outer gaps

    /// <summary>The last position we asked for.</summary>
    public Rect Requested { get; set; }

    /// <summary>How often we re-applied the current target after the app moved itself.</summary>
    public double VerifyAt { get; set; }
    public int Negotiations { get; set; }
    public int Corrections { get; set; }

    /// <summary>Placement from before we tiled the window; restored on an explicit return to floating.</summary>
    public Native.WINDOWPLACEMENT? Original { get; set; }

    /// <summary>The invisible resize border around the frame, as offsets of the outer rectangle. Cannot be asked for hidden windows.</summary>
    public Rect Margins { get; set; }

    // ---- Animation, see WindowManager.Animation.cs

    /// <summary>It was just opened, so it goes straight to its place and fades in there.</summary>
    public bool Opening { get; set; }
    public Motion? Motion
    {
        get;
        set
        {
            if (field?.Exchange is { } peer) peer.Exchange = null;
            // An interrupted covered resize may have suppressed the native repaint.
            if (field is { DeferredPaint: true, Redrawn: false } pending && StillExists) Redraw(pending);
            if (field?.Ghost != value?.Ghost) field?.Ghost?.Dispose();
            field = value;
        }
    }

    public void Redraw(Motion motion)
    {
        motion.Redrawn = true;
        uint flags = Native.RDW_INVALIDATE | Native.RDW_ALLCHILDREN | Native.RDW_NOERASE;
        if (motion.DeferredPaint) flags |= Native.RDW_FRAME;
        Native.TraceWrite?.Invoke(Info.Class == "CabinetWClass" ? "ExplorerRedraw" : "ResizeRedraw", Hwnd);
        Native.RedrawWindow(Hwnd, 0, 0, flags);
    }
    public Fade? Fade { get; set; }

    /// <summary>Hidden as far as we are concerned, but still fading out.</summary>
    public bool Leaving { get; set; }

    /// <summary>Where a floating window belongs while it slides away.</summary>
    public Rect? Rest { get; set; }

    // Written by the style worker. A pending request may have been refused by an already-layered app.
    public volatile bool OwnsLayer;
    public bool BorrowedAlpha; // Workspace slides only. Never remove the app's layered style.
    public LayerState Layer { get; set; }
    public Task LayerTask { get; set; } = Task.CompletedTask;
    public double Alpha { get; set; } = 1;
    public int Corners { get; set; }

    /// <summary>Where it is, or will be when the animation is done.</summary>
    public Rect Place => Motion?.To ?? (Tiled ? Target : Window.Frame(Hwnd));

    public BorderWindow Border { get; } = new();

    public override string ToString() => $"0x{Hwnd:X} {Info.Process} \"{Info.Title}\"";
}
