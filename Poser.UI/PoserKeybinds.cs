using Poser.Documents.Config;

namespace Poser.UI;

internal static class PoserKeybinds
{
    public static string Effective(UIConfiguration settings, string action)
    {
        var slots = KeybindRegistry.Slots(settings, action);
        return slots.Primary.Length > 0 ? slots.Primary : slots.Secondary;
    }
}
