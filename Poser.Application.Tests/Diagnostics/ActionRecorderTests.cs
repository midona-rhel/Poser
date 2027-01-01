using System.Text.Json;
using Poser.Application.Diagnostics;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Domain.Transforms;

namespace Poser.Application.Tests.Diagnostics;

public sealed class ActionRecorderTests
{
    [Fact]
    public void Reports_omit_private_text_even_when_it_was_never_registered()
    {
        const string marker = "private-marker";
        var history = new EditHistory();
        var journal = new ValueJournal(history);
        using var recorder = new ActionRecorder(history);
        journal.Record("rename", marker, "", marker, ValueWrites.Unchecked<string>(_ => { }));
        recorder.Notice("Warning", marker);
        recorder.Exception(new InvalidOperationException(marker));

        var light = new TransformTargetState(TransformTargetId.ForLight(LightId.New()), PoseTransform.Identity, new(), false);
        var actor = light with { Target = TransformTargetId.ForActor(ActorId.New()) };
        history.Append(new TransformPatch(marker, [light, actor], [light, actor]));

        var records = recorder.Snapshot();
        Assert.Equal(4, records.Count);
        Assert.Null(records[^1].Targets![0].Actor);
        Assert.Equal("Actor 1", records[^1].Targets![1].Actor);
        Assert.DoesNotContain(marker, JsonSerializer.Serialize(records));
    }
}
