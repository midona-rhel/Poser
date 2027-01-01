using Poser.Game.Animation;
using static Poser.Game.Animation.TimelineState;

namespace Poser.Game.Tests.Animation;

public sealed unsafe class TimelineStateTests
{
    [Fact]
    public void Scrubbing_follows_only_the_requested_playback_and_its_queued_loop()
    {
        var request = new TimelineSeekService.SeekTarget(1, 2, (3, 4), 5, 6, 1.5f, 0);
        Assert.Equal(request, request.Match(1, 2, (3, 4), 5));
        Assert.Null(request.Match(7, 2, (3, 4), 5));
        Assert.Null(request.Match(1, 2, (8, 4), 5));
        Assert.Null(request.Match(1, 9, (8, 4), 7));
        var loop = request.Match(1, 9, (8, 10), 6);
        Assert.True(loop.HasValue);
        Assert.Equal(request.Seconds, loop.Value.Seconds);
        Assert.Null(loop.Value.Match(1, 11, (12, 10), 6));
    }

    [Fact]
    public void Loading_and_finished_layers_refuse_seek_and_held_layers_use_their_own_clock()
    {
        Assert.False(Of(0).Seekable);
        Assert.False(Of(0).ClampedAtEnd);
        byte* data = stackalloc byte[0x280];
        new Span<byte>(data, 0x280).Clear();
        var layer = Of((nint)data);
        Assert.False(layer.Seekable);
        *(int*)(data + LoadStateOffset) = 5;
        *(float*)(data + ClockOffset) = 30f;
        *(float*)(data + EndOffset) = *(float*)(data + LengthOffset) = 90f;
        Assert.True(layer.Seekable);
        Assert.Equal(30f, layer.Clock);
        data[Flags273] = 1;
        Assert.False(layer.Seekable);
        data[Flags273] = 0;
        data[Flags11] = 2;
        Assert.False(layer.Seekable);
        data[Flags11] = 0;
        data[Flags7D] = 2;
        Assert.False(layer.HeldAtEnd);
        *(float*)(data + ClockOffset) = 90f;
        Assert.True(layer.HeldAtEnd);
        data[Flags7D] |= 4;
        Assert.False(layer.HeldAtEnd);
        *(int*)(data + PlayModeOffset) = 1;
        *(int*)(data + RunStateOffset) = 3;
        Assert.True(layer.ClampedAtEnd);
        data[Flags7C] = 0x20;
        *(uint*)(data + FrameOffset) = 12;
        Assert.Equal(12f, layer.Clock);
        *(float*)(data + ClockOffset) = 30f;
        data[Flags7C] = 0x40;
        Assert.False(layer.ClampedAtEnd);
        Assert.False(layer.Seekable);
        Assert.Equal(90f, layer.Clock);
    }
}
