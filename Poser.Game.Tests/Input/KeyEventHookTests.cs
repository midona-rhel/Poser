using Poser.Application.Input;
using Poser.Game.Input;

namespace Poser.Game.Tests.Input;

public sealed class KeyEventHookTests
{
    [Fact]
    public void Only_key_messages_reach_shortcuts_and_preserve_press_repeat_and_release()
    {
        const long alt = 1L << 29;
        const long repeat = 1L << 30;
        const long released = 3L << 30;
        foreach (var (down, up, context) in new[] { (0x100u, 0x101u, 0L), (0x104u, 0x105u, alt), (0x104u, 0x105u, 0L) })
        {
            Assert.Equal(KeyEventKind.Down, KeyEventHook.DecodeKeyMessage(down, (nint)context));
            Assert.Equal(KeyEventKind.Held, KeyEventHook.DecodeKeyMessage(down, (nint)(context | repeat)));
            Assert.Equal(KeyEventKind.Released, KeyEventHook.DecodeKeyMessage(up, (nint)(context | released)));
        }
        foreach (uint message in new uint[] { 0x102, 0x103, 0x106, 0x107, 0x200, 0x112 })
            Assert.Null(KeyEventHook.DecodeKeyMessage(message, 0));
    }
}
