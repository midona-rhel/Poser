using Poser.Domain.Actors;

namespace Poser.Domain.Tests;

public sealed class SpawnNamesTests
{
    [Fact]
    public void Spawned_actors_have_distinct_names_that_fit_the_player_name_rules()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var slot = 0; slot <= 300; slot++)
        {
            var name = SpawnNames.ForSlot(slot);
            Assert.True(IsValidPenumbraPlayerName(name), $"Slot {slot} generated an invalid name \"{name}\".");
            Assert.True(names.Add(name), $"Slot {slot} repeated the name \"{name}\".");
        }
    }

    [Fact]
    public void Known_slots_keep_their_names()
    {
        (int Slot, string Name)[] examples =
        [
            (0, "Poser Zero"), (1, "Poser One"), (19, "Poser Nineteen"), (20, "Poser Twenty"),
            (21, "Poser Twenty-one"), (99, "Poser Ninety-nine"), (100, "Poser Xaa"), (101, "Poser Xab"),
        ];
        foreach (var (slot, expected) in examples)
        {
            var name = SpawnNames.ForSlot(slot);
            Assert.True(name == expected, $"Slot {slot} generated \"{name}\" instead of \"{expected}\".");
        }
    }

    // These local checks cover the player name format used for temporary assignments.
    private static bool IsValidPenumbraPlayerName(string name)
    {
        if (name.Length > 21)
            return false;
        var parts = name.Split(' ');
        if (parts.Length != 2)
            return false;
        foreach (var part in parts)
        {
            if (part.Length is < 2 or > 15)
                return false;
            if (part[0] is < 'A' or > 'Z')
                return false;
            for (var i = 1; i < part.Length; i++)
            {
                var c = part[i];
                if (c is not ((>= 'a' and <= 'z') or '-' or '\''))
                    return false;
            }
        }
        return true;
    }
}
