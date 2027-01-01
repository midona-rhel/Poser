using Poser.Domain.Scene;

namespace Poser.Application.Scene;

/// <summary>
/// Session-wide save and load choices shared by scene dialogs and library entries.
/// Placement choices are stored per path; ForLoad creates options for one operation.
/// </summary>
public sealed class SceneLoadPreferences
{
    private readonly Dictionary<string, ObjectPlacementMode> _placements = new(StringComparer.OrdinalIgnoreCase);

    public void SetPlacement(string path, ObjectPlacementMode mode) => _placements[path] = mode;

    public ObjectPlacementMode PlacementFor(string path, uint savedTerritory, uint currentTerritory,
        ObjectPlacementMode fallback) =>
        _placements.TryGetValue(path, out var chosen) ? chosen :
        DefaultPlacement(savedTerritory, currentTerritory, fallback);

    private static ObjectPlacementMode DefaultPlacement(uint saved, uint current, ObjectPlacementMode fallback) =>
        saved != 0 && saved == current ? ObjectPlacementMode.AsSaved : fallback;

    public SceneLoadOptions ForLoad(string path, uint currentTerritory,
        ObjectPlacementMode fallback, SceneLoadOptions? forced = null)
    {
        var explicitlyChosen = _placements.TryGetValue(path, out var chosen);
        return (forced ?? Options) with
        {
            Placement = explicitlyChosen ? chosen : fallback,
            PlaceRelativeToCurrentOrigin = false,
            DefaultPlacementTerritory = explicitlyChosen ? null : currentTerritory,
        };
    }

    public static SceneLoadOptions ResolveDefault(SceneLoadOptions options, uint savedTerritory) =>
        options.DefaultPlacementTerritory is { } current
            ? options with
            {
                Placement = DefaultPlacement(savedTerritory, current, options.Placement),
                DefaultPlacementTerritory = null,
            }
            : options;

    /// <summary>Options used as the starting point for the next load.</summary>
    public SceneLoadOptions Options { get; set; } = SceneLoadOptions.Default;

    /// <summary>Options shared by the Inspector and save dialog for the next save.
    /// These are not persisted to configuration, so permission to package modded
    /// appearance is not carried into a later session.
    /// </summary>
    public SceneSaveOptions SaveOptions { get; set; } = SceneSaveOptions.Default;
}
