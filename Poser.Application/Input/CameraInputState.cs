using Poser.Domain.Preferences;

namespace Poser.Application.Input;

// UI supplies input ownership, Game supplies movement activity. No key APIs,
// native cameras or UI widgets cross this boundary.
public sealed class CameraInputState
{
    public readonly Dictionary<string, (KeyChord Primary, KeyChord Secondary)> FlightKeys = new();

    public readonly HashSet<KeyChord> Shortcuts = new();

    // An explicit binding wins over using Ctrl or Shift to change flight speed.
    public bool MatchesFlight(KeyChord binding, KeyChord held) =>
        binding == held || (!binding.Ctrl && !binding.Shift && binding.Alt == held.Alt
            && binding.Key == held.Key && !Shortcuts.Contains(held));

    public bool PointerDragHeld { get; set; }
    public bool TextInputActive { get; set; }
    public bool FlightActive { get; set; }
}
