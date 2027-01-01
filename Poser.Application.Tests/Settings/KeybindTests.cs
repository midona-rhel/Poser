using Poser.Domain.Preferences;
using Poser.Documents.Config;

namespace Poser.Application.Tests.Settings;

public sealed class KeybindTests
{
    [Fact]
    public void Migrated_shortcuts_keep_both_slots_and_reject_equivalent_chords()
    {
        var ui = new UIConfiguration();
        ui.Keybinds["Undo"] = "Ctrl+Z";
        ui.Keybinds["Redo"] = "Ctrl+Y";
        ui.Bindings["Undo"] = new("Ctrl+W", "Alt+OEM_4");

        ui.MigrateKeybindsToSlots();
        ui.MigrateKeybindsToSlots();

        Assert.Equal("Ctrl+W", ui.Bindings["Undo"].Primary);
        Assert.Equal("Alt+OEM_4", ui.Bindings["Undo"].Secondary);
        Assert.Equal("Ctrl+Y", ui.Bindings["Redo"].Primary);
        Assert.Empty(ui.Keybinds);

        var input = new Poser.Application.Input.CameraInputState();
        var forward = KeyChord.Parse("W");
        var fast = KeyChord.Parse("Shift+W");
        Assert.True(input.MatchesFlight(forward, fast));
        input.Shortcuts.Add(fast);
        Assert.False(input.MatchesFlight(forward, fast));
        Assert.True(input.MatchesFlight(fast, fast));

        var chord = KeyChord.Parse("Alt+[");
        Assert.Null(KeybindRegistry.Holder(ui.Bindings, new("Undo", 1), chord));
        Assert.Equal("Undo", KeybindRegistry.Holder(ui.Bindings, new("Redo", 0), chord));
        ui.Bindings["Redo"].Primary = "alt+[";
        Assert.Equal("Undo", Assert.Single(KeybindRegistry.Conflicts(ui.Bindings)[new("Redo", 0)]));
    }
}
