using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Interface.Utility;
using Poser.Application.World;
using Poser.Domain.Library;
using Poser.Documents.Files;
using Poser.UI.Views;
using static Poser.UI.Widgets.PageForm;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

/// <summary>The panel beside the library grid that shows the selected file's details.</summary>
internal sealed class LibraryDetailsPanel(IEnvironmentControl _environment,
    Poser.Application.Settings.ConfigurationService _configuration)
{
    private PoseLibraryTileRow? _displayed;
    private readonly List<(string Label, string Value)> _detailsRows = [];

    public void Invalidate()
    {
        _displayed = null;
        _detailsRows.Clear();
    }

    // Only the read-only panel keeps the last complete file. Commands use the grid selection.
    private PoseLibraryTileRow? DisplayTile(PoseLibraryTileRow? selected)
    {
        if (selected == null)
        {
            Invalidate();
            return null;
        }
        if (selected.DetailsPending)
            return _displayed ?? selected;
        if (!ReferenceEquals(selected, _displayed))
        {
            _detailsRows.Clear();
            if (selected.SceneMetadata is { Succeeded: true } metadata)
                BuildRows(selected, metadata);
            _displayed = selected;
        }
        return selected;
    }

    public void Draw(Vector2 origin, Vector2 size, PoseLibraryTileRow? selected, bool objects)
    {
        var tile = DisplayTile(selected);
        var theme = ActiveTheme;
        if (tile == null)
        {
            if (!objects)
                TextInBand(origin, size, "Select a file",
                    new TextStyle { Size = theme.Typography.CaptionSize, Color = theme.FormHint },
                    TextAlign.Center);
            return;
        }

        float scale = ImGuiHelpers.GlobalScale;
        var cursor = origin + new Vector2(theme.Page.Inset * scale);
        TextAt(cursor, tile.Label, new TextStyle
        {
            Size = theme.Typography.BodySize,
            Weight = FontWeight.Medium,
            Color = theme.Text,
        });
        cursor.Y += (theme.Typography.BodySize + theme.Page.SectionPaddingTop) * scale;
        if (objects)
        {
            TextAt(cursor, "Properties",
                new TextStyle { Size = theme.Typography.CaptionSize, Color = theme.FormHint });
            cursor.Y += (theme.Typography.CaptionSize + theme.Spacing.Three) * scale;
        }

        Section(objects ? "##objects-inspector" : "##library-file-info", string.Empty,
            new Vector2(origin.X, cursor.Y), size.X, true, null,
            form =>
            {
                float valueSize = theme.Typography.LabelSize;
                form.ReadOnly("File", tile.Id, help: tile.Id, textSize: valueSize);
                foreach (var (label, value) in _detailsRows)
                    form.ReadOnly(label, value, help: label == "Description" ? value : null, textSize: valueSize);
                if (_detailsRows.Count == 0)
                    form.ReadOnly("Saved", tile.Modified, textSize: valueSize);
                if (!objects && !string.IsNullOrEmpty(tile.Author))
                    form.ReadOnly("Author", tile.Author, textSize: valueSize);
                if (!objects && tile.Tags.Count > 0)
                    form.ReadOnly("Tags", string.Join(", ", tile.Tags), textSize: valueSize);
                if (tile.Flagged)
                    form.Status(tile.StatusText);
            },
            divider: false, dense: true);
    }

    private void BuildRows(PoseLibraryTileRow tile, SceneMetadataReadOutcome metadata)
    {
        var kind = tile.Kind;
        try
        {
            if (!string.IsNullOrEmpty(metadata.PlaceName))
                _detailsRows.Add(("Place", metadata.PlaceName!));
            else if (metadata.TerritoryId != 0)
                _detailsRows.Add(("Place", $"Territory {metadata.TerritoryId}"));
            if (kind is PoseLibraryEntryKind.Scene or PoseLibraryEntryKind.Environment)
            {
                // Older scenes saved only the weather's id, so look its name up in the game data.
                string weather = metadata.WeatherName.Length > 0
                    ? metadata.WeatherName
                    : metadata.WeatherId != 0 &&
                      _environment.GetWeatherInfo(
                          metadata.WeatherId) is { } known
                        ? known.Name
                        : string.Empty;
                if (weather.Length > 0)
                    _detailsRows.Add(("Weather", weather));
            }
            if (kind is PoseLibraryEntryKind.Scene or PoseLibraryEntryKind.Group)
                AppendContentsRows(metadata, tile);
            if (!string.IsNullOrWhiteSpace(metadata.Description))
                _detailsRows.Add(("Description", metadata.Description));
            if (metadata.SavedAt is { } saved)
                _detailsRows.Add(("Saved", saved.ToLocalTime()
                    .ToString(LibraryStamp.DateTimeFormat,
                        CultureInfo.InvariantCulture)));
            else
                _detailsRows.Add(("Saved", tile.Modified));
        }
        catch (Exception)
        {
            _detailsRows.Clear();
            _detailsRows.Add(("Details", "could not be read"));
        }
    }

    private void AppendContentsRows(SceneMetadataReadOutcome scene, PoseLibraryTileRow tile)
    {
        void Count(string label, int value)
        {
            if (value > 0)
                _detailsRows.Add((label, value.ToString(CultureInfo.InvariantCulture)));
        }

        bool fullScene = tile.Kind == PoseLibraryEntryKind.Scene;
        if (fullScene && scene.MinuteOfDay is { } minute)
            _detailsRows.Add(("Time of day", $"{minute / 60:00}:{minute % 60:00}"));

        Count("Actors", scene.ActorCount);
        if (fullScene)
        {
            Count("MCDFs", scene.McdfCount);
            Count("Appearances", scene.SceneAppearanceCount);
        }
        Count("Objects", scene.PropCount);
        Count("World objects", scene.WorldObjectCount);
        Count("Lights", scene.LightCount);
        Count("Cameras", scene.CameraCount);
        Count("Overlays", scene.OverlayCount);
        if (!fullScene)
            return;

        Count("Groups", scene.GroupCount);
        _detailsRows.Add(("Animation", scene.AnimationSaved ? "Saved" : "Not saved"));
        _detailsRows.Add(("Saved on", scene.SavedBy is not { } savedBy || savedBy == _configuration.Config.Library.InstallId
            ? "This computer"
            : "Another computer"));
        if (tile.FileLength > 0)
            _detailsRows.Add(("Size", FormatBytes(tile.FileLength)));
    }
}
