using Poser.Application.Presentation;
using Poser.Domain.Identity;
using Poser.Domain.Posing;
using Poser.Application.Tests.Files;
using Poser.Documents.Config;
using Poser.Application.Settings;

namespace Poser.Application.Tests.Settings;

public sealed class BoneMapPresetTests
{
    private static readonly PortableBoneId Bone = new(PoseSlot.Character, 0, "j_kubi");
    private static readonly BoneMapPoint Default = new(Bone, "body", 0.2f, 0.3f);

    [Fact]
    public void Preset_changes_can_be_retried_after_a_write_failure_but_not_after_a_concurrent_edit()
    {
        using var file = new StoreFixture("settings.json");
        var storage = new ConfigurationFileStore(file.Path);
        using var settings = new ConfigurationService(storage);
        var draft = BoneMapPresetDraft.New(BoneMapKind.Body, [Default], [], null);

        void Retry(Func<string?> change)
        {
            var committed = settings.Config;
            File.Move(file.Path, file.Path + ".saved");
            Directory.CreateDirectory(file.Path);
            Assert.NotNull(change());
            Assert.Same(committed, settings.Config);
            Directory.Delete(file.Path);
            File.Move(file.Path + ".saved", file.Path);
            Assert.Null(change());
        }

        Retry(() => draft.Save(settings, out _));
        var preset = Assert.Single(storage.Load().Configuration.Skeleton.BoneMapPresets);
        Assert.Equal(Default, Assert.Single(preset.Points));
        var edit = new BoneMapPresetDraft(BoneMapKind.Body, [Default], preset);
        var stale = new BoneMapPresetDraft(BoneMapKind.Body, [Default], preset);
        edit.Move(Bone, "body", 0.8f, 0.8f);
        Retry(() => edit.Save(settings, out _));
        Assert.NotNull(stale.Delete(settings));
        var saved = Assert.Single(settings.Config.Skeleton.BoneMapPresets);
        Assert.Equal(0.8f, Assert.Single(saved.Points).X);
        var current = new BoneMapPresetDraft(BoneMapKind.Body, [Default], saved);
        Retry(() => current.Delete(settings));
        Assert.NotNull(stale.Save(settings, out _));
        Assert.Empty(storage.Load().Configuration.Skeleton.BoneMapPresets);
    }
}
