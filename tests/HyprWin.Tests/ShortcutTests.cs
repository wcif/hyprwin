using HyprWin.Core;

namespace HyprWin.Tests;

public class ShortcutTests
{
    [Theory]
    [InlineData(0x5B)]
    [InlineData(0x5C)]
    public void Consumed_Win_gesture_masks_Start_with_an_assigned_key_before_either_release(int win)
    {
        var state = new ShortcutState();
        state.Key((uint)win, up: false);
        Assert.Equal(Modifiers.Super, state.Pressed);
        // The shell must see a non-modifier even when both mouse events are swallowed.
        ushort mask = state.BeginMouseGesture();
        Assert.NotEqual(0x87, mask); // Win+F24 captured the desktop on Windows 10 19045.
        Assert.NotEqual(0x2C, mask); // VK_SNAPSHOT
        Assert.Equal(0x7C, mask); // VK_F13
        Assert.True(state.Key((uint)win, up: false)); // repeat would re-arm Start
        Assert.False(state.Key((uint)win, up: true));
        Assert.Equal(Modifiers.None, state.Pressed);
        Assert.False(state.Key((uint)win, up: false)); // next bare Win tap
    }

    [Fact]
    public void Mask_does_not_release_a_held_Ctrl()
    {
        var state = new ShortcutState();
        state.Key(0x5B, up: false);
        state.Key(0xA2, up: false);
        Assert.Equal(0xE8, state.BeginMouseGesture());
    }

    [Theory]
    [InlineData(0x0D)] // terminal
    [InlineData('Q')] // close
    [InlineData('2')] // switch workspace
    public void Lost_Win_up_in_passthrough_does_not_turn_typing_into_a_command(int vk)
    {
        var state = new ShortcutState();
        state.BeginInput();
        state.Key(0x5B, up: false);
        state.Passthrough = true;
        // No hook callbacks while the elevated window has focus, including Win-up.
        state.Passthrough = false;
        state.BeginInput();
        state.Key((uint)vk, up: false);
        var bindings = new Config().Keybinds;
        Assert.DoesNotContain(bindings, b => b.Mods == state.Pressed && b.Key == vk);
        state.Key((uint)vk, up: true);
        state.Key(0x5B, up: false);
        Assert.Contains(bindings, b => b.Mods == state.Pressed && b.Key == vk);
    }

    [Fact]
    public void Returning_from_passthrough_does_not_revive_queued_commands()
    {
        var state = new ShortcutState();
        int queued = state.BeginInput();
        state.Swallowed.Add('Q');
        state.Passthrough = true;
        Assert.False(state.Accepts(queued));
        state.Passthrough = false;
        Assert.False(state.Accepts(queued));
        Assert.True(state.Accepts(state.BeginInput()));
        Assert.Empty(state.Swallowed);
    }

    [Fact]
    public void Hook_reinstall_preserves_passthrough()
    {
        var state = new ShortcutState { Passthrough = true };
        state.Invalidate();
        Assert.False(state.Accepts(state.BeginInput()));
    }
}
