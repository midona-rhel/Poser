using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using NSubstitute;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Poser.Game.Posing;
using Poser.Application.Posing;
using Xunit;
using Poser.Domain.Transforms;
using Poser.Application.Events;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Tests;

public sealed class ExpressionBlendingTests
{
    [Fact]
    public void Linked_gesture_restores_both_independent_values_in_one_step()
    {
        using var f = new Fixture();
        var id = f.Id;
        Assert.True(f.Service.Write(id, [("SmileL", -.2f), ("SmileR", .4f)], false).Success);
        var history = new EditHistory();
        int appended = 0;
        history.Appended += _ => appended++;
        var journal = new ValueJournal(history);
        var replacements = Substitute.For<IActorReplacements>();
        replacements.Track(id).Returns(() => id);
        var session = new ExpressionSession(journal, f.Service, replacements);
        journal.BeginEdit("pair");
        session.SetPair(id, "SmileL", "SmileR", .5f);
        session.SetPair(id, "SmileL", "SmileR", 1.4f);
        journal.EndEdit();
        journal.CommitEdit("pair");
        Assert.Equal(1, appended);
        var step = Assert.IsType<JournalStep>(history.PeekUndo());
        Assert.True(step.Undo());
        Assert.Equal(-.2f, f.Service.GetWeight(id, "SmileL"));
        Assert.Equal(.4f, f.Service.GetWeight(id, "SmileR"));
        Assert.True(step.Redo());
        Assert.Equal(1.4f, f.Service.GetWeight(id, "SmileL"));
        Assert.Equal(1.4f, f.Service.GetWeight(id, "SmileR"));
        Assert.False(f.Service.Write(id, [("SmileL", 0), ("SmileR", float.NaN)], false).Success);
        Assert.Equal(1.4f, session.GetWeight(id, "SmileL"));
        session.Reset(id);
        var reset = Assert.IsType<JournalStep>(history.PeekUndo());
        Assert.True(reset.Undo());
        Assert.Equal(1.4f, f.Service.GetWeight(id, "SmileL"));
        f.Face(2);
        Assert.Equal(0f, session.GetWeight(id, "SmileL"));
    }

    [Theory]
    [InlineData(-.5f)]
    public void New_weights_use_signed_position_rotation_and_scale(float weight)
    {
        var source = new Transform(new Vector3(.01f, .02f, -.03f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f), new Vector3(.8f, 1.1f, 1));
        var weighted = PoseMath.WeightExpressionDelta(source, weight);
        Assert.Equal(source.Position * weight, weighted.Position);
        Assert.Equal((source.Scale - Vector3.One) * weight, weighted.Scale);
        var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f * weight);
        Assert.True(MathF.Abs(Quaternion.Dot(expected, weighted.Rotation)) > .99999f);
    }

    [Fact]
    public void Parent_frame_projects_the_delta_without_baking_in_head_position()
    {
        var parent = Quaternion.CreateFromYawPitchRoll(.7f, -.4f, 1.2f);
        var delta = new Transform(new Vector3(.01f, 0, .02f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .2f), Vector3.Zero);
        var localBone = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .3f);
        var projected = PoseMath.ProjectExpressionDelta(delta, parent);
        var initial = parent * localBone;
        var actual = initial * projected.Rotation;
        // Compare with applying the rotation delta through the parent frame.
        var expected = (initial / parent) * (parent * delta.Rotation);
        Assert.True(MathF.Abs(Quaternion.Dot(expected, actual)) > .99999f);
        Assert.True(Vector3.Distance(Vector3.Transform(projected.Position, Quaternion.Inverse(parent)), delta.Position) < .00001f);
    }

    private sealed unsafe class Fixture : IDisposable
    {
        private readonly Character* _character = (Character*)NativeMemory.AllocZeroed((nuint)sizeof(Character));
        public IActor Actor { get; } = Substitute.For<IActor>();
        public SkeletonPoseInfo Pose { get; } = new();
        public ExpressionService Service { get; }

        public ActorId Id { get; } = new(Guid.NewGuid(), 1);

        public Fixture()
        {
            _character->DrawData.CustomizeData.Race = 1;
            _character->DrawData.CustomizeData.Tribe = 1;
            _character->DrawData.CustomizeData.Sex = 1;
            Face(1);
            Actor.Address.Returns((nint)_character);
            Actor.Id.Returns(new EntityId("expression-test"));
            var skeleton = Substitute.For<ISkeleton>();
            skeleton.IsValid.Returns(true);
            using var stream = typeof(Poser.Game.Files.PoseFileService).Assembly.GetManifestResourceStream("Poser.Data.Expressions.Hyur_Feminine_Midlander.json")!;
            using var json = JsonDocument.Parse(stream);
            var names = json.RootElement.GetProperty("Groups")[0].GetProperty("Units").EnumerateArray()
                .SelectMany(unit => unit.GetProperty("Bones").EnumerateObject().Select(b => b.Name)
                    .Concat(unit.GetProperty("Faces").EnumerateObject().SelectMany(face => face.Value.EnumerateObject().Select(b => b.Name))))
                .Distinct().ToArray();
            var bones = names.Select(name =>
            {
                var bone = Substitute.For<IBone>();
                bone.BoneName.Returns(name);
                bone.PartialId.Returns(1);
                return bone;
            }).ToArray();
            skeleton.Bones.Returns(bones);
            var skeletons = Substitute.For<ISkeletonService>();
            skeletons.GetSkeleton(Actor).Returns(skeleton);
            var posing = Substitute.For<IBonePosingService>();
            posing.GetPoseInfo(skeleton).Returns(Pose);
            var bindings = Substitute.For<IEntityBindings>();
            bindings.Resolve(Id).Returns(new BindingResult<IActor>(BindingStatus.Success, Actor));
            Service = new ExpressionService(Substitute.For<IPluginLog>(), skeletons, posing, Substitute.For<IEventBus>(), bindings);
        }

        public void Face(byte face) => _character->DrawData.CustomizeData.Face = face;
        public void Dispose() => NativeMemory.Free(_character);
    }
}
