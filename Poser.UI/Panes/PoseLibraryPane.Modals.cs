using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.Application.Integration;
using Poser.Domain.Operations;
using Poser.Application.Posing;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.Domain.Integration;
using Poser.UI.Views;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.DialogWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

/// <summary>The metadata and delete modals.</summary>
public sealed partial class PoseLibraryPane
{
    /// <summary>The delete confirm: destructive, so it is never a bare menu
    /// click. Deleting an auto-save re-enumerates that tab; anything else
    /// rescans the library.</summary>
    private void DrawDeleteModal()
    {
        if (!_deleteOpen)
            return;
        Dialog(
            "##library-delete",
            _deleteOpen,
            next => _deleteOpen = next,
            "Delete file",
            height: 180f,
            body: () =>
        {
            float scale = ImGuiHelpers.GlobalScale;
            var theme = ActiveTheme;
            var captionStyle = new TextStyle
            {
                Size = theme.Typography.CaptionSize,
                Color = theme.FormHint,
            };
            float captionAdvance = (theme.Typography.CaptionSize + 4f) * scale;
            float rowGap = 8f * scale;

            TextAt(
                ImGui.GetCursorScreenPos(), _deleteName,
                new TextStyle
                {
                    Size = theme.Typography.BodySize,
                    Color = theme.Text,
                });
            ImGui.Dummy(new Vector2(1f, captionAdvance));
            TextAt(
                ImGui.GetCursorScreenPos(),
                "This permanently deletes the file from disk.",
                captionStyle);
            ImGui.Dummy(new Vector2(1f, captionAdvance));
            ImGui.Dummy(new Vector2(0f, rowGap));

            float gap = theme.Page.ActionGap * scale;
            float half = (ImGui.GetContentRegionAvail().X - gap) * 0.5f / scale;
            var pairStyle = new ControlStyle
            {
                Width = UiWidth.Fixed(MathF.Max(1f, half)),
            };
            if (Button(
                    "Delete",
                    variant: ButtonVariant.Danger,
                    style: pairStyle,
                    id: "library-delete-confirm"))
            {
                if (TargetsStillVisible(_deleteFiles.Keys))
                {
                    foreach (var result in _fileOperations.Delete(_deleteFiles))
                        ReportChange(result, "Delete");
                    if (_type == LibraryType.AutoSaves) RequestAutoSaves();
                }
                _deleteOpen = false;
            }
            ImGui.SameLine(0f, gap);
            if (Button(
                    "Cancel", style: pairStyle, id: "library-delete-cancel"))
                _deleteOpen = false;
        });
    }
}
