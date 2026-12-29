using static HyprWin.Win32.Native;

namespace HyprWin.Rendering;

/// <summary>While running, posts a message for every frame that Windows puts on the screen, at the monitor's own rate.</summary>
internal sealed class FrameClock
{
    private readonly ManualResetEventSlim _running = new();
    private readonly nint _target;
    private readonly uint _message;
    private int _pending;

    public FrameClock(nint target, uint message)
    {
        (_target, _message) = (target, message);
        new Thread(() =>
        {
            while (true)
            {
                _running.Wait();
                if (DwmFlush() != 0) Thread.Sleep(15); // no desktop composition right now, e.g. on the lock screen
                RequestFrame();
            }
        })
        { IsBackground = true, Name = "frame clock" }.Start();
    }

    public void Start() => _running.Set();

    public void Stop() => _running.Reset();

    // Share one pending message between DWM ticks and first-thumbnail readiness.
    public void RequestFrame()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 0 && !PostMessage(_target, _message, 0, 0))
            FrameHandled();
    }

    /// <summary>Call when handling the message.</summary>
    public void FrameHandled() => Interlocked.Exchange(ref _pending, 0);
}
