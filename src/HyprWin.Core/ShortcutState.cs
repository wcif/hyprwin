namespace HyprWin.Core;

/// <summary>Physical key state owned by the input hook thread. Own synthetic keys bypass it.</summary>
public sealed class ShortcutState
{
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private readonly bool[] _down = new bool[256];
    private bool _winGesture;
    public HashSet<uint> Swallowed { get; } = [];

    // The manager changes policy. Only the hook thread touches key state. Publish
    // policy and generation together so a queued bind cannot cross either edge.
    private int _generation, _observed;
    public bool Passthrough
    {
        get => (Volatile.Read(ref _generation) & 1) != 0;
        set
        {
            if (value != Passthrough) Interlocked.Increment(ref _generation);
        }
    }

    public void Invalidate() => Interlocked.Add(ref _generation, 2); // retain the policy bit

    public int BeginInput()
    {
        int generation = Volatile.Read(ref _generation);
        if (_observed != generation)
        {
            // A secure desktop can consume releases without delivering any hook events.
            Array.Clear(_down);
            _winGesture = false;
            Swallowed.Clear();
            _observed = generation;
        }
        return generation;
    }

    public bool Accepts(int generation) => (generation & 1) == 0 && generation == Volatile.Read(ref _generation);

    /// <returns>True only for a repeat of the Win key that started a consumed gesture.</returns>
    public bool Key(uint vk, bool up)
    {
        if (_winGesture && vk is VK_LWIN or VK_RWIN && !up && _down[vk]) return true;
        if (vk < 256) _down[vk] = !up;
        if (!_down[VK_LWIN] && !_down[VK_RWIN]) _winGesture = false;
        return false;
    }

    // A Ctrl tap leaves only modifier transitions in the shell's input stream.
    // Use a real non-modifier for Win gestures, without changing either modifier.
    // Win+F24 triggers desktop capture and a display-wide flash on Windows 10.
    public const ushort GestureMask = 0x7C; // VK_F13
    public ushort BeginMouseGesture()
    {
        if (Pressed != Modifiers.Super) return 0xE8;
        _winGesture = true;
        return GestureMask;
    }

    public Modifiers Pressed =>
        (_down[VK_LWIN] || _down[VK_RWIN] ? Modifiers.Super : 0)
        | (_down[VK_MENU] || _down[0xA4] || _down[0xA5] ? Modifiers.Alt : 0)
        | (_down[VK_CONTROL] || _down[0xA2] || _down[0xA3] ? Modifiers.Ctrl : 0)
        | (_down[VK_SHIFT] || _down[0xA0] || _down[0xA1] ? Modifiers.Shift : 0);
}
