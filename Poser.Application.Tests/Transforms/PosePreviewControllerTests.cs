using Poser.Application.Posing;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Xunit;
using Poser.Documents.Files;

namespace Poser.Application.Tests.Transforms;

public sealed class PosePreviewControllerTests
{
    [Fact]
    public void Preview_switches_source_and_owner_without_reusing_a_late_capture_or_leaving_a_hidden_body()
    {
        var runtime = new Runtime();
        var capture = new Capture();
        var controller = new PosePreviewController(runtime, capture);
        var first = new ActorId(Guid.NewGuid(), 0);
        var replacement = first with { Generation = 1 };
        var options = new PoseImportOptions();
        controller.Begin(first, "a.pose", options, 0);
        controller.Begin(replacement, "a.pose", options, 1);
        var expected = new PoseFile();
        capture.Callbacks[1](expected);
        capture.Callbacks[0](new PoseFile());
        Assert.True(controller.Begin(replacement, "a.pose", options, 2));
        controller.Pose("a.pose", AtomicPoseFileStore.Default.Parse("{}"), options);
        Assert.Same(expected, Assert.Single(runtime.Sequences).First.Pose);
        Assert.Equal(replacement, runtime.Source);
        Assert.True(capture.AuthoredOnly);

        var dialog = new PosePreviewController(runtime, capture, dialog: true);
        dialog.Begin(first, "b.pose", options, 3);
        capture.Callbacks.Last()(new PoseFile());
        controller.Begin(replacement, "a.pose", options, 4);
        Assert.True(dialog.Begin(first, "b.pose", options, 4));
        Assert.Equal(first, runtime.Source);
        dialog.Close(controller);
        Assert.Equal(0, runtime.Releases);
        dialog.Close();
        Assert.Equal(first, runtime.Source);
        controller.Close();
        Assert.Null(runtime.Source);
        Assert.Equal(1, runtime.Releases);

        dialog.Begin(first, "b.pose", options, 5);
        controller.CloseActive();
        controller.CloseActive();
        Assert.Null(runtime.Source);
        Assert.Equal(2, runtime.Releases);
    }

    private sealed class Capture : IPoseFileCapture
    {
        public readonly List<Action<PoseFile?>> Callbacks = [];
        public bool AuthoredOnly;
        public PoseEditResult CapturePoseFile(ActorId actor, Action<PoseFile?> callback, bool authoredOnly = false)
        {
            AuthoredOnly = authoredOnly;
            Callbacks.Add(callback);
            return PoseEditResult.Ok(0);
        }
        public PoseEditResult ExportPose(ActorId actor, string path, Action<bool>? callback = null, bool createOnly = false) =>
            throw new NotSupportedException();
    }

    private sealed class Runtime : IPosePreviewRuntime
    {
        public ActorId? Source;
        public readonly List<(PosePreviewRequest First, PosePreviewRequest Second)> Sequences = [];
        public bool IsActive => true;
        public void Open(ActorId source) => Source = source;
        public void Supersede(bool keepFrame) { }
        public void ShowSequence(PosePreviewRequest first, PosePreviewRequest second) => Sequences.Add((first, second));
        public int Releases;
        public void Close()
        {
            Releases++;
            Source = null;
        }
    }
}
