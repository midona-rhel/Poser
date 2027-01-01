using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.Application.Diagnostics;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.CheckboxWidgets;
using static Poser.UI.Widgets.DialogWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI.Controls;

/// <summary>
/// Saves a local report and selects it in the file manager.
/// </summary>
public sealed class IssueReportModal
{
    private const string Intro =
        "Save a local zip with versions, selected settings, gaze, recent action types, "
        + "numeric changes and error types. Actors are numbered. Nothing is sent anywhere.";
    private const string SceneNote =
        "Adds counts and states for actors, lights, cameras and other scene items. "
        + "This summary cannot be loaded as a scene.";

    private readonly IIssueReports _reports;
    private readonly UserNotices _notices;
    private bool _open;
    private bool _includeScene;

    public IssueReportModal(IIssueReports reports, UserNotices notices)
    {
        _reports = reports;
        _notices = notices;
    }

    public void Open()
    {
        _open = true;
    }

    public void Draw()
    {
        if (!_open)
            return;
        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        var style = new TextStyle { Size = theme.Typography.LabelSize, Color = theme.Text };
        var hint = new TextStyle { Size = theme.Typography.CaptionSize, Color = theme.FormHint };
        Dialog(
            "##issue-report",
            _open,
            next => _open = next,
            "Report an issue",
            size: DialogSize.Medium,
            body: () =>
            {
                Paragraph(Intro, style, scale);
                ImGui.Dummy(new Vector2(0f, theme.Page.Inset * scale));
                Checkbox(
                    "##issue-include-scene", _includeScene,
                    next => _includeScene = next,
                    help: "Add a scene summary to the report");
                ImGui.SameLine(0f, theme.Page.ActionGap * scale);
                TextAt(ImGui.GetCursorScreenPos(), "Include scene summary", style);
                ImGui.Dummy(new Vector2(0f, theme.Page.Inset * scale));
                Paragraph(SceneNote, hint, scale);
            },
            footer: () =>
            {
                if (Button("Cancel", id: "issue-cancel"))
                    _open = false;
                ImGui.SameLine(0f, theme.Page.ActionGap * scale);
                if (Button(
                        "Save report",
                        variant: ButtonVariant.Primary,
                        help: "Write the report and open its folder",
                        id: "issue-save"))
                {
                    if (_notices.Report(_reports.Save(_includeScene, out var saved), "Save report"))
                        Done(saved);
                }
            });
    }

    private void Done(string zip)
    {
        _open = false;
        _notices.Done($"Saved the issue report to {zip}");
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{zip}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception)
        {
            // The notice already names the file.
        }
    }

    private static void Paragraph(string text, TextStyle style, float scale)
    {
        float width = ImGui.GetContentRegionAvail().X;
        var origin = ImGui.GetCursorScreenPos();
        var constraint = TextConstraint.Wrap(width / scale);
        var size = MeasureText(text, style, constraint);
        float height = MathF.Max(size.Y, (style.Size ?? 14f) * scale);
        TextInBand(origin, new Vector2(width, height), text, style, constraint, TextAlign.Start);
        ImGui.Dummy(new Vector2(width, height));
    }
}
