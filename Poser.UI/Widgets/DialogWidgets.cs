using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using static Poser.UI.Widgets.WindowFrameWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI.Widgets;

public static class DialogWidgets
{
    /// <summary>Measured dialog parts from the previous frame and dialogs still to be placed.</summary>
    internal sealed class DialogState
    {
        // Footer right-alignment uses the previous frame's measured width (standard
        // ImGui trick — avoids double-rendering children and their ID collisions).
        internal readonly Dictionary<string, float> BodyHeights = new();
        internal readonly Dictionary<string, float> FooterWidths = new();
        internal readonly HashSet<string> NeedsPlacement = new();
    }

    private static DialogState State => UiContext.Current.Dialogs;

    /// <summary>
    /// A normal, movable window with the shared glass header, body and footer.
    /// It never claims exclusive input or dims the game behind it.
    /// <code>
    ///   if (Button("Open")) modalOpen = true;
    ///   Dialog("##import", modalOpen,
    ///       next => modalOpen = next, "Import pose",
    ///       body: () => { ... },
    ///       footer: () => Button("Import", Import,
    ///           ButtonVariant.Primary));
    /// </code>
    /// </summary>
    /// <returns>True when this dialog requests closure through its close control or Escape.</returns>
    public static bool Dialog(
        string id,
        bool open,
        Action<bool> onOpenChanged,
        string title,
        Action body,
        Action? footer = null, DialogSize size = DialogSize.Small, float? height = null,
        Vector2? position = null)
    {
        float scale = ImGuiHelpers.GlobalScale;
        string popupId = $"{title}##{id}";

        if (!open)
        {
            State.NeedsPlacement.Remove(popupId);
            return false;
        }

        float width = size switch
        {
            DialogSize.Medium => ActiveTheme.Floating.MediumWidth,
            DialogSize.Large => ActiveTheme.Floating.LargeWidth,
            _ => ActiveTheme.Floating.SmallWidth,
        } * scale;
        float barHeight = ActiveTheme.Floating.BarHeight * scale;
        // Auto-height settles after the first visible frame. Do not hide the
        // measurement frame with Alpha=0: ImGui skips that window's contents,
        // so no height is recorded and the dialog would stay invisible forever.
        bool measured = State.BodyHeights.TryGetValue(popupId, out float measuredBody);
        bool measuringFrame = height is null && !measured;
        float totalHeight = height is { } stated
            ? stated * scale
            : measured
                ? MathF.Min(
                    barHeight + measuredBody + (footer != null ? barHeight : 0f),
                    ImGui.GetIO().DisplaySize.Y - 2f * barHeight)
                : ActiveTheme.Floating.DefaultModalHeight * scale;

        // After measurement, place once. Subsequent content
        // changes must not recenter the window or undo the user's dragging.
        bool placeAfterMeasurement = State.NeedsPlacement.Remove(popupId);
        if (measuringFrame)
            State.NeedsPlacement.Add(popupId);
        ImGui.SetNextWindowPos(
            position ?? FloatingSurface.PlaceCentered(new Vector2(width, totalHeight)),
            measuringFrame || placeAfterMeasurement ? ImGuiCond.Always : ImGuiCond.Appearing);
        ImGui.SetNextWindowSize(new Vector2(width, totalHeight));

        FloatingSurface.PushPanelStyle();
        bool keepOpen = open;
        bool visible = ImGui.Begin(popupId, ref keepOpen,
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground);
        // Restore the window and style stacks even if a content callback throws.
        try
        {
            if (visible)
                DrawOpenModal();
        }
        finally
        {
            ImGui.End();
            FloatingSurface.PopPanelStyle();
        }
        if (!keepOpen) onOpenChanged(false);
        return !keepOpen;

        void DrawOpenModal()
        {
            var dl = ImGui.GetWindowDrawList();
            var winMin = ImGui.GetWindowPos();
            var winMax = winMin + ImGui.GetWindowSize();
            var modalOwner = Interactive.BeginOwner(
                popupId,
                InteractionLayer.Window,
                winMin,
                winMax);
            try
            {
                DrawModalContent(dl, winMin, winMax);
            }
            finally
            {
                Interactive.EndOwner(modalOwner);
            }
        }

        void DrawModalContent(
            ImDrawListPtr dl, Vector2 winMin, Vector2 winMax)
        {
            bool canDismissWithEscape = DialogHasKeyboardFocus();
            var start = WindowHeader(id, winMin, winMax, new WindowFrameProps
            {
                Title = title,
                OnClose = () => keepOpen = false,
            });
            float footerTop = winMax.Y - barHeight;
            if (footer != null)
                DrawFooter(dl, new Vector2(winMin.X, footerTop), winMax, scale);

            var end = new Vector2(winMax.X, footer != null ? footerTop : winMax.Y);
            ScrollRegionWidgets.WindowBody($"{id}##body", new WindowFrameRect(start, end), () =>
            {
                body();
                float padding = ActiveTheme.Floating.ModalBodyPadding * scale;
                State.BodyHeights[popupId] = MathF.Max(
                    2f * padding,
                    ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + padding);
            });

            // ── Footer content: right-aligned via last frame's measured width.
            if (footer != null)
            {
                State.FooterWidths.TryGetValue(popupId, out float lastWidth);
                float footerInset = ActiveTheme.Floating.HeaderInset * scale;
                float x = winMin.X + MathF.Max(
                    footerInset,
                    width - footerInset - lastWidth);
                ImGui.SetCursorScreenPos(new Vector2(
                    x,
                    footerTop + (barHeight
                        - ActiveTheme.Controls.ComfortableHeight * scale) * 0.5f));
                ImGui.BeginGroup();
                footer();
                ImGui.EndGroup();
                State.FooterWidths[popupId] = ImGui.GetItemRectSize().X;
            }

            if (canDismissWithEscape && DialogHasKeyboardFocus()
                && ImGui.IsKeyPressed(ImGuiKey.Escape, repeat: false))
                keepOpen = false;
        }
    }

    internal static bool DialogHasKeyboardFocus() =>
        ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)
        && !ImGui.IsPopupOpen(string.Empty, ImGuiPopupFlags.AnyPopup);
}
