using Poser.Domain.Preferences;
using Poser.Domain.Posing;
using Poser.Application.Selection;
using Poser.Documents.Config;

namespace Poser.Application.Settings;

/// <summary>
/// Editor tool settings shared by UI controls and shortcuts. The selected tool,
/// skeleton view mode, and selected-bones filter persist through configuration.
/// Orientation, symmetry, and rotation pivot are held in memory. Selection itself
/// belongs to CurrentSelection.
/// </summary>
public class EditorState
{
    private readonly ConfigurationService _configuration;

    public EditorState(ConfigurationService configuration)
        => _configuration = configuration;

    public TransformOrientation TransformOrientation { get; set; } = TransformOrientation.Local;
    public TransformTool TransformTool
    {
        get => System.Enum.TryParse<TransformTool>(_configuration.Config.UI.LastTransformTool, out var saved)
            && System.Enum.IsDefined(saved) ? saved : TransformTool.Rotate;
        set
        {
            if (TransformTool == value) return;
            _configuration.Config.UI.LastTransformTool = value.ToString();
            _configuration.Save();
        }
    }

    public SkeletonViewMode SkeletonViewMode
    {
        get => _configuration.Config.Skeleton.SkeletonViewMode;
        set
        {
            var skeleton = _configuration.Config.Skeleton;
            if (skeleton.SkeletonViewMode == value)
                return;
            _configuration.Visual.Skeleton.SkeletonViewMode = skeleton.SkeletonViewMode = value;
            // Persist shortcut changes as well as changes from Settings.
            _configuration.Save();
        }
    }

    public bool ShowSelectedBonesOnly
    {
        get => _configuration.Config.Skeleton.ShowSelectedBonesOnly;
        set
        {
            var skeleton = _configuration.Config.Skeleton;
            if (skeleton.ShowSelectedBonesOnly == value)
                return;
            _configuration.Visual.Skeleton.ShowSelectedBonesOnly = skeleton.ShowSelectedBonesOnly = value;
            _configuration.Save();
        }
    }

    public SymmetryMode SymmetryMode { get; set; } = SymmetryMode.Off;

    public SymmetryMode EffectiveSymmetry(CurrentSelection selection)
    {
        var config = _configuration.Config;
        return selection.Primary?.Bone is { } bone
            ? BoneSymmetry.EffectiveMode(config.PerBoneSymmetry, config.BoneSymmetryOverrides,
                config.AutoLinkPairedBones, SymmetryMode, bone.CanonicalName)
            : SymmetryMode;
    }

    /// <summary>Clicking an active per-bone override again removes it. Cycling always sets the next mode.</summary>
    public void SetSymmetry(CurrentSelection selection, SymmetryMode? requested = null)
    {
        var mode = requested ?? (EffectiveSymmetry(selection) switch
        {
            SymmetryMode.Off => SymmetryMode.Copy,
            SymmetryMode.Copy => SymmetryMode.Mirror,
            _ => SymmetryMode.Off,
        });
        var config = _configuration.Config;
        if (config.PerBoneSymmetry && selection.Selected.Any(id => id.Bone != null))
        {
            var overrides = config.BoneSymmetryOverrides;
            foreach (var name in selection.Selected.Select(id => id.Bone?.CanonicalName).OfType<string>().Distinct())
                if (requested.HasValue && overrides.TryGetValue(name, out var current) && current == mode)
                    overrides.Remove(name);
                else
                    overrides[name] = mode;
            _configuration.Save();
        }
        else SymmetryMode = mode;
    }

    public RotationPivot RotationPivot { get; set; } = RotationPivot.Self;
}
