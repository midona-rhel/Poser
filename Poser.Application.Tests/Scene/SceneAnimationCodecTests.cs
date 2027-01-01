using Poser.Application.Scene;
using Poser.Domain.Animation;

namespace Poser.Application.Tests.Scene;

public sealed class SceneAnimationCodecTests
{
    [Fact]
    public void A_snapshot_survives_the_scene_document_unchanged()
    {
        var snapshot = new AnimationSnapshot(
            new LayerSnapshot(6310, true, false, 0f, 1f, 4.03f, null),
            new LayerSnapshot(8008, true, true, 0.5f, 0.6f, null, null),
            new LayerSnapshot(null, false, false, null, 1f, null, null),
            new LayerSnapshot(671, false, false, null, 1f, null, 12f),
            new LayerSnapshot(626, true, false, 0.75f, 0.4f, 0.2f, null),
            0f, 605, AnimationStance.SitChair, 2, true, true, true);

        var document = SceneAnimationCodec.ToDocument(snapshot);
        Assert.Null(document.Facial);
        Assert.Equal(snapshot, SceneAnimationCodec.ToSnapshot(document));

        document.OverallSpeed = 1f;
        var running = SceneAnimationCodec.ToSnapshot(document).Lips;
        Assert.Equal(0.2f, running.PlayedSeconds);
        Assert.Null(running.HeldSeconds);
        document.LipsSeconds = null;
        Assert.Null(SceneAnimationCodec.ToSnapshot(document).Lips.PlayedSeconds);
    }
}
