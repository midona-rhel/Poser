using System.Numerics;
using NSubstitute;
using Poser.Application.Presentation;
using Poser.Application.Scene;
using Poser.Application.Transforms;
using Poser.Domain.Identity;
using Poser.Domain.Scene;
using Poser.Game.Lighting;
using Poser.Game.Entities;
using Poser.Game.Services;

namespace Poser.Game.Tests.Lighting;

public sealed class LightBoundaryTests
{
    [Fact]
    public void Drag_retains_detached_values_and_one_reversible_history_step()
    {
        var f = new Fixture();
        var before = f.Control.Read(f.Id)!;
        for (int i = 1; i <= 3; i++)
        {
            f.Journal.BeginEdit("intensity");
            Assert.True(f.Control.Set(f.Id, LightProperties.Intensity, (float)i).Success);
            f.Journal.EndEdit();
        }
        Assert.False(f.History.CanUndo);
        f.Control.Seal();
        Assert.Equal(0f, before.Intensity);
        var step = Assert.IsType<JournalStep>(f.History.PeekUndo());
        Assert.True(step.Undo());
        Assert.Equal(0f, f.Light.Intensity);
        f.History.CommitUndo(step);
        Assert.False(f.History.CanUndo);
        Assert.True(step.Redo());
        Assert.Equal(3f, f.Light.Intensity);
    }

    [Fact]
    public void Delayed_area_component_edit_preserves_newer_other_axis()
    {
        var f = new Fixture();
        _ = f.Control.Read(f.Id);
        f.Light.AreaAngle = new(10, 20);
        Assert.True(f.Control.Update(f.Id, LightProperties.AreaAngle, angle => angle with { X = 30 }).Success);
        Assert.Equal(new Vector2(30, 20), f.Light.AreaAngle);
        var step = Assert.IsType<JournalStep>(f.History.PeekUndo());
        Assert.True(step.Undo());
        Assert.Equal(new Vector2(10, 20), f.Light.AreaAngle);
    }

    [Fact]
    public void Stale_or_refused_light_write_returns_detail_and_appends_nothing()
    {
        var f = new Fixture();
        var earlier = new JournalStep("Earlier edit", () => true, () => true);
        f.History.Append(earlier);
        f.History.CommitUndo(earlier);
        f.Light.When(l => l.Intensity = 5f).Do(_ => f.Light.Intensity.Returns(0f));
        var refused = f.Control.Set(f.Id, LightProperties.Intensity, 5f);
        f.CurrentId = f.Id.NextGeneration();
        var stale = f.Control.Set(f.Id, LightProperties.Range, 5f);
        Assert.Equal((false, "The light did not accept the value."), (refused.Success, refused.Detail));
        Assert.Equal((false, "The light is no longer available."), (stale.Success, stale.Detail));
        Assert.Equal(0f, f.Light.Range);
        Assert.Null(f.Control.Read(f.Id));
        Assert.False(f.Control.ApplyGobo(f.Id, 0).Success);
        Assert.Same(earlier, f.History.PeekRedo());
        Assert.False(f.History.CanUndo);
    }

    private sealed class Fixture
    {
        public readonly LightId Id = LightId.New();
        public LightId CurrentId;
        public readonly ILight Light = Substitute.For<ILight>();
        public readonly EditHistory History = new();
        public readonly ValueJournal Journal;
        public readonly LightControl Control;

        public Fixture()
        {
            CurrentId = Id;
            Light.IsValid.Returns(true);
            var bindings = Substitute.For<IEntityBindings>();
            bindings.Resolve(Id).Returns(_ => CurrentId == Id
                ? new BindingResult<ILight>(BindingStatus.Success, Light)
                : new BindingResult<ILight>(BindingStatus.StaleTarget));
            var lighting = Substitute.For<ILightingService>();
            lighting.Gobos.Returns(new[] { new LightGobo("test.tex", "Test") });
            Journal = new(History);
            // Light control only reads parent links, so parenting gets the
            // stub bindings and no posing service or viewport.
            var parenting = new Poser.Game.Transforms.TransformParenting(bindings, null!,
                new Poser.Application.Scene.SceneSession(new Poser.Application.Selection.CurrentSelection()),
                new Poser.Application.Scene.SceneGroups(), null!, History, Journal);
            Control = new(bindings, lighting, Journal, parenting);
        }
    }
}
