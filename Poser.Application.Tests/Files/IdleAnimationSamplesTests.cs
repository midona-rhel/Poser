using System.Numerics;
using Poser.Documents.Animation;
using Poser.Domain.Transforms;

namespace Poser.Application.Tests.Files;

public sealed class IdleAnimationSamplesTests
{
    private static IdleSkeletonPose Pose(string name, PoseTransform target) =>
        new(name, 2, [new(1, PoseTransform.Identity, target)]);
    private static PoseTransform Target(float x) => new(new(x, 0, 0),
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), new(2));

    [Fact]
    public void Entry_eases_into_a_constant_hold_using_the_shortest_rotation()
    {
        var samples = IdleAnimationSamples.Create(Pose("body", Target(2)), 1, 4);
        var frames = samples.Entry.Frames;
        Assert.Equal(PoseTransform.Identity, frames[0][0]);
        Assert.Equal(2, frames[^1][0].Position.X);
        Assert.Equal(2, samples.Hold.Frames.Length);
        Assert.All(samples.Hold.Frames, held => Assert.Equal(frames[^1][0], held[0]));
        Assert.Equal(5, frames.Length);
        Assert.InRange(frames[1][0].Position.X, 0.29289f, 0.29290f);
        Assert.InRange(frames[2][0].Position.X, 0.99999f, 1.00001f);
        var halfway = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4);
        Assert.True(MathF.Abs(Quaternion.Dot(halfway, frames[2][0].Rotation)) > 0.99999f);
        var antipodal = PoseTransform.Identity with { Rotation = -Quaternion.Identity };
        var still = IdleAnimationSamples.Create(Pose("body", antipodal), 1, 4);
        Assert.All(still.Entry.Frames, frame =>
            Assert.True(MathF.Abs(Quaternion.Dot(Quaternion.Identity, frame[0].Rotation)) > 0.99999f));
    }
}
