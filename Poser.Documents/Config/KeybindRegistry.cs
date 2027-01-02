using System;
using System.Collections.Generic;
using System.Linq;
using Poser.Domain.Preferences;

namespace Poser.Documents.Config;

public sealed class KeybindSlots
{
    public string Primary { get; set; } = string.Empty;
    public string Secondary { get; set; } = string.Empty;

    public KeybindSlots() { }

    public KeybindSlots(string primary, string secondary = "")
    {
        Primary = primary;
        Secondary = secondary;
    }

    public KeybindSlots Copy() => new(Primary, Secondary);

    public string this[int slot]
    {
        get => slot == 0 ? Primary : Secondary;
        set
        {
            if (slot == 0)
                Primary = value;
            else
                Secondary = value;
        }
    }
}

public enum KeybindPreset
{
    Poser,
    Brio,
    Ktisis,
}

public sealed record KeybindAction(string Id, string Group, string Help);

/// <summary>Action IDs are also the keys in saved settings.</summary>
public static class KeybindRegistry
{
    public const string Search = "Search actions";
    public const string Wheel = "Radial menu";
    public const string BakeIk = "Bake IK";
    public const string IkHandles = "Show IK handles";
    public const string Plant = "Plant";
    public const string EnableIk = "Enable IK";
    public const string Light = "Toggle light";
    public const string Shadows = "Toggle light shadows";
    public const string Reflections = "Toggle light reflections";
    public const string GeneratePhysics = "Generate physics";
    public const string Dolly = "Dolly cam";
    public const string Portrait = "Toggle portrait";
    public const string Center = "Center camera on actor";
    public const string Physics = "Toggle scene physics";
    public const string Playback = "Play / pause actor";
    public const string Flight = "FREE CAMERA";
    public static readonly string[] DefaultWheel =
    [
        "Translate mode", "Rotate mode", "Scale mode", "Toggle transform space",
        "Toggle bone overlay", "Open pose library", "Undo", "Redo",
    ];

    public const string GroupEditing = "EDITING";
    public const string GroupGizmo = "GIZMO";
    public const string GroupOverlay = "OVERLAY";
    public const string GroupWindows = "WINDOWS";
    public const string GroupScene = "SCENE";
    public const string GroupPose = "POSE";

    public static IReadOnlyList<KeybindAction> Actions { get; } =
    [
        new(Search, "QUICK ACTIONS", "Find an action by name or shortcut"),
        new(Wheel, "QUICK ACTIONS", "Hold the key, point at an action and release to run it"),
        new("Fly forward", Flight, "Move forward"),
        new("Fly backward", Flight, "Move backward"),
        new("Fly left", Flight, "Move left"),
        new("Fly right", Flight, "Move right"),
        new("Fly up", Flight, "Ascend"),
        new("Fly down", Flight, "Descend"),
        new("Undo", GroupEditing, "Undo the last move, rotation or scale"),
        new("Redo", GroupEditing, "Reapply the change you undid"),
        new("Undo selected entity", GroupEditing, "Undo the selected entity's latest independent change"),
        new("Redo selected entity", GroupEditing, "Redo the selected entity's latest independent change"),
        new("Deselect", GroupEditing, "Drop the current selection"),

        new("Import pose", GroupPose, "Open import options for the selected actor"),
        new("Import pose from file", GroupPose, "Choose a pose file for the selected actor"),
        new("Export pose", GroupPose, "Open export options for the selected actor"),
        new("Export pose to file", GroupPose, "Choose where to save the selected actor's pose"),
        new("Copy pose", GroupPose, "Copy the selected actor's pose to the clipboard"),
        new("Paste pose", GroupPose, "Import a clipboard pose onto the selected actor"),
        new(Playback, GroupPose, "Toggle playback for the selected actor, like its context menu"),

        new("Translate mode", GroupGizmo, "Gizmo moves the selection"),
        new("Rotate mode", GroupGizmo, "Gizmo rotates the selection"),
        new("Scale mode", GroupGizmo, "Gizmo scales the selection"),
        new("Universal mode", GroupGizmo,
            "Gizmo moves, rotates and scales at once"),
        new("Cycle gizmo mode", GroupGizmo,
            "Step through move, rotate, scale and universal"),
        new("Toggle transform space", GroupGizmo,
            "Swap the gizmo between local and world axes"),
        new("Cycle rotation pivot", GroupGizmo,
            "Rotate in place, or orbit the parent bone"),
        new("Cycle symmetry", GroupGizmo,
            "Step through off, copy and mirror for paired bones"),

        new("Toggle bone overlay", GroupOverlay,
            "Show or hide the skeleton overlay"),
        new("Selected bones only", GroupOverlay,
            "Limit the overlay to the current selection"),
        new("Cycle skeleton view", GroupOverlay,
            "Step through dots, octahedra and joints"),

        new("Hide UI", GroupWindows, "Hide every Poser window, then bring them back"),
        new("Toggle workspace", GroupWindows, "Show or hide the main window"),
        new("Toggle settings", GroupWindows, "Open or close settings"),
        new("Toggle scene panel", GroupWindows,
            "Show or hide the scene sidebar window"),
        new("Open pose library", GroupWindows, "Show the pose library"),
        new("Next tab", GroupWindows, "Move to the next inspector tab"),
        new("Previous tab", GroupWindows, "Move to the previous inspector tab"),

        new(BakeIk, GroupPose, "Bake the selected live IK endpoints or all live chains on the selected actor"),
        new(IkHandles, GroupPose, "Show or hide wrist and ankle handles."),
        new(Plant, GroupPose, "Plant the selected hand or foot on a surface."),
        new(EnableIk, GroupPose, "Enable live IK on the selected chain end"),
        new(Light, GroupScene, "Activate or deactivate the selected light"),
        new(Shadows, GroupScene, "Switch dynamic shadows on or off for the selected light"),
        new(Reflections, GroupScene, "Switch reflections on or off for the selected light"),
        new(GeneratePhysics, GroupPose, "Create body colliders that follow the bones of the selected actor"),
        new(Dolly, GroupScene, "Adjust dolly zoom on the live perspective camera"),
        new(Portrait, GroupScene, "Rotate the live camera between portrait and landscape"),
        new(Center, GroupScene, "Center the camera on the selected actor"),
        new(Physics, GroupScene, "Pause or resume hair and clothing physics for the whole scene"),
        new("Next camera", GroupScene, "Make the next camera live"),
        new("Previous camera", GroupScene, "Make the previous camera live"),
        new("Freeze all actors", GroupScene, "Pause every actor's animation"),
        new("Resume all actors", GroupScene, "Resume every actor's animation"),
    ];

    public static readonly KeybindAction[] Commands = Actions
        .Where(action => action.Group != Flight && action.Id is not (Search or Wheel)).ToArray();

    private static readonly Dictionary<string, KeybindSlots> PoserDefaults =
        new(StringComparer.Ordinal)
        {
            [Search] = new("E"),
            [Wheel] = new("Q"),
            ["Fly forward"] = new("W"),
            ["Fly backward"] = new("S"),
            ["Fly left"] = new("A"),
            ["Fly right"] = new("D"),
            ["Fly up"] = new("Space"),
            ["Fly down"] = new("C"),
            ["Undo"] = new("Ctrl+Z"),
            ["Redo"] = new("Ctrl+Y", "Ctrl+Shift+Z"),
            ["Undo selected entity"] = new("Alt+Z"),
            ["Redo selected entity"] = new("Alt+Y", "Alt+Shift+Z"),
            ["Deselect"] = new("Escape"),
            ["Translate mode"] = new("Ctrl+1"),
            ["Rotate mode"] = new("Ctrl+2"),
            ["Scale mode"] = new("Ctrl+3"),
            ["Universal mode"] = new("Ctrl+4"),
            ["Hide UI"] = new("Ctrl+H"),
            ["Toggle bone overlay"] = new("Ctrl+O"),
        };

    private static readonly Dictionary<string, KeybindSlots> BrioDefaults =
        new(StringComparer.Ordinal)
        {
            ["Undo"] = new("Ctrl+Z"),
            ["Redo"] = new("Ctrl+Y"),
            ["Deselect"] = new("Escape"),
            ["Toggle bone overlay"] = new("Ctrl+O"),
            ["Toggle workspace"] = new("Ctrl+B"),
            ["Freeze all actors"] = new("Shift+M"),
            ["Resume all actors"] = new("Shift+N"),
        };

    private static readonly Dictionary<string, KeybindSlots> KtisisDefaults =
        new(StringComparer.Ordinal)
        {
            ["Undo"] = new("Ctrl+Z"),
            ["Redo"] = new("Ctrl+Shift+Z"),
            ["Deselect"] = new("Escape"),
            ["Translate mode"] = new("Ctrl+T"),
            ["Rotate mode"] = new("Ctrl+R"),
            ["Scale mode"] = new("Ctrl+S"),
            ["Universal mode"] = new("Ctrl+U"),
            ["Toggle transform space"] = new("Ctrl+X"),
            ["Toggle bone overlay"] = new("Ctrl+O"),
            ["Toggle workspace"] = new("F1"),
            ["Toggle scene panel"] = new("F7"),
            ["Toggle settings"] = new("F8"),
            ["Next camera"] = new("]"),
            ["Previous camera"] = new("["),
        };

    private static Dictionary<string, KeybindSlots> Table(
        KeybindPreset preset) => preset switch
        {
            KeybindPreset.Brio => BrioDefaults,
            KeybindPreset.Ktisis => KtisisDefaults,
            _ => PoserDefaults,
        };

    public static Dictionary<string, KeybindSlots> Bindings(
        KeybindPreset preset)
    {
        var table = Table(preset);
        var result = new Dictionary<string, KeybindSlots>(
            Actions.Count, StringComparer.Ordinal);
        foreach (var action in Actions)
            result[action.Id] = table.TryGetValue(action.Id, out var slots)
                ? slots.Copy()
                : action.Group == Flight || action.Id is Search or Wheel
                    ? Default(action.Id)
                    : new KeybindSlots();
        return result;
    }

    private static readonly KeybindSlots Unbound = new();

    // Shortcut dispatch only reads these values. Editable bindings come from Resolve.
    public static KeybindSlots Slots(UIConfiguration ui, string id) =>
        ui.Bindings.TryGetValue(id, out var saved) ? saved : PoserDefaults.GetValueOrDefault(id, Unbound);

    public static KeybindSlots Default(string actionId) =>
        PoserDefaults.TryGetValue(actionId, out var slots)
            ? slots.Copy()
            : new KeybindSlots();

    public static Dictionary<string, KeybindSlots> Resolve(
        IReadOnlyDictionary<string, KeybindSlots> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var result = new Dictionary<string, KeybindSlots>(
            Actions.Count, StringComparer.Ordinal);
        foreach (var action in Actions)
            result[action.Id] = stored.TryGetValue(action.Id, out var slots)
                ? slots.Copy()
                : Default(action.Id);
        return result;
    }

    public readonly record struct SlotRef(string ActionId, int Slot);

    private static IEnumerable<(SlotRef Slot, KeyChord Chord)> BoundSlots(
        IReadOnlyDictionary<string, KeybindSlots> bindings)
    {
        foreach (var (action, slots) in bindings)
            for (int i = 0; i < 2; i++)
                if (KeyChord.Parse(slots[i]) is { IsBound: true } chord)
                    yield return (new(action, i), chord);
    }

    /// <summary>Returns the action that already owns the chord, excluding the slot being edited.</summary>
    public static string? Holder(IReadOnlyDictionary<string, KeybindSlots> bindings, SlotRef target, KeyChord chord)
    {
        foreach (var (slot, bound) in BoundSlots(bindings))
            if (slot != target && bound == chord)
                return slot.ActionId;
        return null;
    }

    public static Dictionary<SlotRef, IReadOnlyList<string>> Conflicts(
        IReadOnlyDictionary<string, KeybindSlots> bindings)
    {
        var conflicts = new Dictionary<SlotRef, IReadOnlyList<string>>();
        foreach (var group in BoundSlots(bindings).GroupBy(entry => entry.Chord, entry => entry.Slot))
            if (group.Count() > 1)
                foreach (var slot in group)
                    conflicts[slot] = group.Where(other => other != slot).Select(other => other.ActionId).Distinct().ToArray();
        return conflicts;
    }
}
