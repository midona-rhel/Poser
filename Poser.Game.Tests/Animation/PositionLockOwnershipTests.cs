using System.Numerics;
using Poser.Domain.Animation;
using Poser.Domain.Transforms;

namespace Poser.Game.Tests.Animation;

public sealed class PositionLockOwnershipTests
{
    private static Transform At(float x) => new() { Position = new Vector3(x, 0, 0), Rotation = Quaternion.Identity, Scale = Vector3.One };

    [Fact]
    public void Unlocking_keeps_a_placement_made_while_locked()
    {
        var state = new AnimationOverrides { PositionLock = true, LockedPlacement = At(1) };
        Assert.True(state.OwnsPlacement(At(1)));
        Assert.False(state.OwnsPlacement(At(2)));
        Assert.False(AnimationOverrides.None.OwnsPlacement(At(1)));
    }
}
