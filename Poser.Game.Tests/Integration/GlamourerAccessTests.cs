using Poser.Domain.Integration;
using Poser.Game.Integration;

namespace Poser.Game.Tests;

public sealed class GlamourerAccessTests
{
    [Theory]
    [InlineData(6, false, 6, false, GlamourerAccessKind.ForeignHeld)]
    [InlineData(6, false, 0, true, GlamourerAccessKind.PoserHeld)]
    public void Vendor_codes_are_classified_without_inventing_ownership(
        int code, bool state, int? keyedCode, bool keyedState, GlamourerAccessKind expected)
    {
        var result = GlamourerIpc.ClassifyAccess(code, state, keyedCode, keyedState);
        Assert.Equal(expected, result.Kind);
        Assert.Equal(expected == GlamourerAccessKind.Editable, result.CanEdit);
    }
}
