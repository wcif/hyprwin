using System.Diagnostics;
using HyprWin.Core;
using HyprWin.Rendering;
using HyprWin.Win32;
using HyprWin.WindowManagement;
using static HyprWin.Win32.Native;

namespace HyprWin.DesktopTests;

internal static partial class Program
{
    private static Action<long>? _managerBytes;
    private static long _paint;

    private static void TestSlides(nint target)
    {
        nint a = Open("Slide A", 50), b = Open("Slide B", 100);
        nint c = Open("Slide C", 150, WS_EX_LAYERED);
        SetLayeredWindowAttributes(c, 0, 255, LWA_ALPHA);
        bool Opaque() => GetLayeredWindowAttributes(c, out _, out byte value, out uint flags) && value == 255 && flags == LWA_ALPHA;
        var config = new Config { Animations = false, AnimationBackend = AnimationBackend.Ghost, FocusFollowsMouse = false };
        var wm = _manager = new WindowManager(config, target, _ => { }, Journal);
        wm.Start();
        wm.Execute("movetoworkspacesilent", "2", b);
        Check("separate workspaces", () => IsWindowVisible(a) && !IsWindowVisible(b));
        wm.ApplyConfig(config with { Animations = true });
        Check("layered pair", () => Session.Load(Journal).Windows.Count(e => e.Layered) == 2 && Ghost.Count == 0);
        int removed = 0, revealed = 0, ready = 0, early = 0;
        // Simulate an app enforcing its own width after placement, like the review browser.
        var outer = Window.OuterRect(c);
        SetWindowPos(c, 0, 0, 0, outer.Width + 36, outer.Height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        var left = Window.Frame(a);
        var right = Window.Frame(c);
        Rect movedA = default, movedC = default;
        Ghost.TraceFrame = (hwnd, frame, _) =>
        {
            if (hwnd == a) movedA = frame;
            if (hwnd == c) movedC = frame;
        };
        int frames = 0, split = 0, together = 0, drift = 0;
        VisualThread.FrameBytes = _ =>
        {
            if (frames == 3)
            {
                together++;
                int dx = movedA.X - left.X;
                if (movedA != left.Moved(dx, 0) || movedC != right.Moved(dx, 0)) drift++;
            }
            else if (frames > 0 && Volatile.Read(ref revealed) == 0) split++;
            frames = 0;
        };
        TraceWrite = (name, hwnd) =>
        {
            if (hwnd != a && hwnd != b && hwnd != c) return;
            if (name == "ThumbnailReady" && Interlocked.Increment(ref ready) == 2) Thread.Sleep(45);
            if (name == "ThumbnailFrame")
            {
                frames++;
                if (Volatile.Read(ref ready) < 3) Interlocked.Increment(ref early);
            }
            if (name == "ThumbnailRemoved") Interlocked.Increment(ref removed);
            if (name == "Reveal") Interlocked.Increment(ref revealed);
        };
        try
        {
            var timer = Stopwatch.StartNew();
            wm.Execute("workspace", "2");
            Check("workspace in flight", () => timer.ElapsedMilliseconds >= 115);
            if (ready != 3 || early != 0 || Ghost.Count != 3)
                throw new Exception($"Workspace split up: {ready} ready, {early} early frames, {Ghost.Count} registered");
            wm.Execute("workspace", "1");
            timer.Restart();
            Check("reversal in flight", () => timer.ElapsedMilliseconds >= 50);
            if (removed != 0 || revealed != 0 || Ghost.Count != 3)
                throw new Exception($"Reversal exposed a client mid-slide ({revealed} reveals, {removed} removed, {Ghost.Count} left)");
            Check("reverse lands once per client", () => Ghost.Count == 0 && removed == 3 && revealed == 3 && Opaque()
                && IsWindowVisible(a) && !IsWindowVisible(b) && IsWindowVisible(c)
                && GetLayeredWindowAttributes(a, out _, out var alpha, out _) && alpha == 255);
            Console.WriteLine($"Workspace updates: {together} complete, {split} partial");
            if (drift != 0) throw new Exception($"Tile size or relative position changed in {drift} workspace frames");
            if (split > 0 || together == 0) throw new Exception("One slide frame reached the visual thread in pieces");
            wm.Execute("workspace", "2");
            Check("next slide finishes cleanly", () => !IsWindowVisible(a) && IsWindowVisible(b) && !IsWindowVisible(c) && Ghost.Count == 0);
            wm.Execute("workspace", "3");
            Check("empty workspace has no clients", () => !IsWindowVisible(a) && !IsWindowVisible(b) && !IsWindowVisible(c) && Ghost.Count == 0);
            int landed = 0, outlined = 0, premature = 0;
            TraceWrite = (name, hwnd) =>
            {
                int bit = hwnd == a ? 1 : hwnd == c ? 2 : 0;
                if (bit == 0) return;
                if (name == "Reveal") Interlocked.Or(ref landed, bit);
                if (name != "Border") return;
                if ((Volatile.Read(ref landed) & bit) == 0 || !IsWindowVisible(hwnd)
                    || !GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out _) || alpha == 0)
                    Interlocked.Increment(ref premature);
                else Interlocked.Or(ref outlined, bit);
            };
            wm.Execute("workspace", "1");
            Check("both destination borders return after reveal", () => Volatile.Read(ref outlined) == 3 && Ghost.Count == 0);
            Console.WriteLine($"Destination border draws before reveal: {premature}");
            if (premature != 0) throw new Exception("Destination borders appeared on the empty workspace");
            wm.Execute("workspace", "2");
            Check("borrowed layer hidden for recovery", () => !IsWindowVisible(c) && IsWindowVisible(b) && Ghost.Count == 0);
        }
        finally { TraceWrite = null; VisualThread.FrameBytes = null; Ghost.TraceFrame = null; }
        var recovery = Journal + ".slide";
        var session = Session.Load(Journal);
        (session with { Windows = session.Windows.Where(e => e.Hwnd == c).ToArray() }).Save(recovery);
        wm.Stop();
        Check("quit preserves the app layer", () => IsWindowVisible(c) && Opaque());
        SetLayeredWindowAttributes(c, 0, 0, LWA_ALPHA);
        Session.Recover(recovery);
        Check("crash recovery restores alpha without stripping the app layer", Opaque);
        File.Delete(recovery);
    }

    private static void ProfileMotion(nint target)
    {
        var resize = new Motion { From = new(0, 0, 500, 500), To = new(0, 0, 950, 500), Animation = Config.DefaultAnimations["windows"] };
        if (resize.CanReveal(0, true) || resize.CanReveal(16, true, paintPending: true)
            || resize.CanReveal(32, true) || !resize.CanReveal(48, true) || !resize.CanReveal(120, false, paintPending: true))
            throw new Exception("A resized source needs one repaint frame after acknowledgement, bounded by 120 ms");
        nint a = Open("Profile A", 50), b = Open("Profile B", 100);
        var config = new Config
        {
            Animations = true, AnimationBackend = AnimationBackend.Ghost, FocusFollowsMouse = false,
            SplitDirection = SplitDirection.Right, BorderSize = 2,
        };
        var wm = _manager = new WindowManager(config, target, _ => { }, Journal);
        wm.Start();
        var timer = Stopwatch.StartNew();
        Check("warm layered pair", () => timer.ElapsedMilliseconds > 1000 && Ghost.Count == 0
            && Session.Load(Journal).Windows.Count(e => e.Layered) == 2);
        if (Window.Frame(a).X > Window.Frame(b).X) (a, b) = (b, a);
        // Startup placement does not exercise all of the moving border's compositor bindings.
        for (int i = 0; i < 2; i++)
        {
            var to = Window.Frame(b);
            wm.Execute("swapsplit", "", a);
            Check("warm swap", () => Window.Frame(a) == to && Ghost.Count == 0);
        }
        var home = Window.Frame(a);
        wm.Execute("movewindow", "right", a);
        timer.Restart();
        Check("first keyboard move in flight", () => timer.ElapsedMilliseconds >= 80);
        while (PeekMessage(out var message, target, WindowManager.FrameMessage, WindowManager.FrameMessage, 1) != 0)
            DispatchMessage(message);
        wm.Execute("movewindow", "left", a);
        if (PeekMessage(out _, target, WindowManager.FrameMessage, WindowManager.FrameMessage, 0) == 0)
            throw new Exception("Queued reversal did not request an immediate frame");
        Check("keyboard reversal returned home", () => timer.ElapsedMilliseconds >= 650 && Window.Frame(a) == home && Ghost.Count == 0);
        int managerFrames = 0, visualFrames = 0, borders = 0, samples = 0;
        long managerBytes = 0, visualBytes = 0;
        double worstReady = 0, worstMove = 0;
        void Measure(string label, Action action, Func<bool> landed)
        {
            long ready = 0, firstMove = 0, reveal = 0, removed = 0, request = 0;
            _last = Window.OuterRect(a);
            Volatile.Write(ref _count, 0);
            Volatile.Write(ref _paint, 0);
            Volatile.Write(ref _sampleWindow, a);
            TraceWrite = (name, hwnd) =>
            {
                if (hwnd != a) return;
                long time = Stopwatch.GetTimestamp();
                switch (name)
                {
                    case "ThumbnailReady": Interlocked.CompareExchange(ref ready, time, 0); break;
                    case "ThumbnailFrame": Interlocked.CompareExchange(ref firstMove, time, 0); break;
                    case "SetWindowPos": Interlocked.Exchange(ref request, time); break;
                    case "Reveal": Interlocked.Exchange(ref reveal, time); break;
                    case "ThumbnailRemoved": Interlocked.Exchange(ref removed, time); break;
                    case "Border": Interlocked.Increment(ref borders); break;
                }
            };
            // Exclude registration, command dispatch and teardown. Count whole tick handlers
            // on each owning thread, including border drawing and thumbnail updates.
            long start = Stopwatch.GetTimestamp();
            int steadyEnd = (label == "resize" ? WindowManager.ResizeDuration : Config.DefaultAnimations["windows"].Duration) - 50;
            bool Steady()
            {
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                return ms >= 80 && ms <= steadyEnd;
            }
            _managerBytes = bytes => { if (Steady()) { managerFrames++; managerBytes += bytes; } };
            VisualThread.FrameBytes = bytes => { if (Steady()) { visualFrames++; visualBytes += bytes; } };
            start = Stopwatch.GetTimestamp();
            action();
            Check(label, () => Volatile.Read(ref _count) > 0 && Ghost.Count == 0 && landed()
                && (!GetLayeredWindowAttributes(a, out _, out byte alpha, out _) || alpha == 255));
            TraceWrite = null;
            _managerBytes = VisualThread.FrameBytes = null;
            Volatile.Write(ref _sampleWindow, 0);
            if (ready == 0)
            {
                Console.WriteLine($"Window fallback, {_count} real positions");
                return;
            }
            if (firstMove == 0 || request == 0 || reveal == 0 || removed == 0 || _count != 1)
                throw new Exception($"Incomplete ghost landing or extra real moves: {_count}");
            if (label == "resize" && request > firstMove)
                throw new Exception("The source starts repainting only after the live thumbnail has already moved");
            if (label == "resize" && Stopwatch.GetElapsedTime(start, request).TotalMilliseconds > 250)
                throw new Exception($"Divider release waited {Stopwatch.GetElapsedTime(start, request).TotalMilliseconds:F1} ms before the real resize");
            samples++;
            double Ms(long stamp) => Stopwatch.GetElapsedTime(start, stamp).TotalMilliseconds;
            worstReady = Math.Max(worstReady, Ms(ready));
            worstMove = Math.Max(worstMove, Ms(firstMove));
            string paint = _paint == 0 ? "none" : $"{Ms(_paint) - Ms(reveal):F2}";
            Console.WriteLine($"ms: ready {Ms(ready):F2}, first move {Ms(firstMove):F2}, request {Ms(request):F2}, reveal {Ms(reveal):F2}, removed {Ms(removed):F2}, paint minus reveal {paint}; real moves {_count}");
        }

        for (int i = 0; i < 4; i++)
        {
            var to = Window.Frame(b);
            Measure("swap", () => wm.Execute("swapsplit", "", a), () => Window.Frame(a) == to);
        }
        var left = Window.Frame(a);
        Measure("resize", () =>
        {
            wm.OnPointer(new(a, Center(left), WM_RBUTTONDOWN));
            wm.TrackGesture(Center(left.Moved(30, 0)));
            wm.OnPointer(new(0, Center(left.Moved(80, 0)), WM_RBUTTONUP));
        }, () => Window.Frame(a).Right == left.Right + 80);
        var expanded = Window.Frame(a);
        wm.Execute("resize", "right", a);
        timer.Restart();
        Check("reverse while moving", () => timer.ElapsedMilliseconds >= 140);
        if (Ghost.Count > 0)
        {
            // The interrupted resize must reuse its live registration.
            int live = Ghost.Count;
            wm.OnPointer(new(a, Center(expanded), WM_RBUTTONDOWN));
            wm.TrackGesture(Center(expanded.Moved(-80, 0)));
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 120; i++) wm.TrackGesture(Center(expanded.Moved(-80 - i % 10, 0)));
            long dragBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"Preview samples: 120, bytes: {dragBytes}");
            if (dragBytes != 0 || Ghost.Count != live) throw new Exception("Preview allocated or lost its cover");
            wm.OnPointer(new(0, Center(expanded.Moved(-80, 0)), WM_RBUTTONUP));
            Check("interrupted drag landed", () => Window.Frame(a).Right < expanded.Right && Ghost.Count == 0);
        }
        else Check("native resize landed", () => Window.Frame(a).Right > expanded.Right);
        Console.WriteLine($"Steady manager {managerFrames} frames, {managerBytes} bytes; visual {visualFrames} frames, {visualBytes} bytes; border draws {borders}; ghosts {samples}; worst ready {worstReady:F2} ms; worst first movement {worstMove:F2} ms; idle registrations {Ghost.Count}");
        if (worstMove > 33) throw new Exception("First moving thumbnail exceeded 33 ms");
        if (managerFrames == 0 || visualFrames == 0 || managerBytes != 0 || visualBytes != 0 || Ghost.Count != 0)
            throw new Exception("Steady frame profile failed");
        if (samples > 0)
        {
            nint opening = Open("Opening", 150);
            int requests = 0;
            bool hidden = false, frameBeforePlacement = false;
            TraceWrite = (name, hwnd) =>
            {
                if (hwnd != opening) return;
                if (name == "SetWindowPos")
                {
                    hidden = GetLayeredWindowAttributes(opening, out _, out var opacity, out _) && opacity == 0;
                    Interlocked.Increment(ref requests);
                }
                if (name == "ThumbnailFrame" && Volatile.Read(ref requests) == 0) frameBeforePlacement = true;
            };
            try
            {
                wm.ApplyConfig(config);
                Check("open landed opaque", () => Volatile.Read(ref requests) != 0 && Ghost.Count == 0
                    && GetLayeredWindowAttributes(opening, out _, out var alpha, out _) && alpha == 255);
            }
            finally { TraceWrite = null; }
            if (!hidden || requests != 1 || frameBeforePlacement)
                throw new Exception($"Open: hidden={hidden}, requests={requests}, moving before placement={frameBeforePlacement}");

            using var probe = new Ghost(a, (uint)Environment.ProcessId, wm.FocusedOutput()!.Place.Bounds);
            probe.Publish(Window.Frame(a), 255);
            Check("cover for delayed reveal", () => probe.Hide(255));
            bool lostCover = false;
            TraceWrite = (name, hwnd) =>
            {
                if (hwnd != a || name != "Alpha/Opaque") return;
                // Hold the manager just before restoring alpha and force a visual tick.
                VisualThread.Signal();
                lostCover = SpinWait.SpinUntil(() => Ghost.Count == 0, 120);
            };
            try { probe.Dispose(); }
            finally { TraceWrite = null; }
            if (lostCover) throw new Exception("Thumbnail removed before source reveal completed");
            Check("cover removed after reveal", () => Ghost.Count == 0
                && GetLayeredWindowAttributes(a, out _, out var alpha, out _) && alpha == 255);
        }
    }
}
