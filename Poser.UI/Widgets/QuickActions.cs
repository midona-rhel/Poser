using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.Application.Input;
using Poser.Application.Presentation;
using Poser.Domain.Identity;
using Poser.Documents.Config;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI.Widgets;

internal sealed class QuickActions(ICameraControl cameras, UserNotices notices)
{
    private const string PopupId = "##poser-action-search";
    private readonly List<string> _recent = [];
    private bool _search, _focus, _wheel, _cancel;
    private Vector2 _center, _press;
    private RadialMenu? _menu;
    private bool _clickMode;
    private double _openedAt;
    private string _query = "";
    private int _selected, _first;
    private DollyDrag? _dolly;
    public bool IsOpen => _search || _wheel || _dolly != null;

    public void OpenDolly(CameraId camera) => _dolly = new(cameras, camera);

    public void OpenSearch()
    {
        _search = _focus = true;
        _query = "";
        _selected = _first = 0;
    }

    public void OpenWheel()
    {
        _wheel = true;
        _openedAt = ImGui.GetTime();
        _menu = null;
        _clickMode = false;
        _center = _press = ImGui.GetMousePos();
    }

    public void Cancel() => _cancel = true;

    public void Reset()
    {
        _search = _focus = _wheel = _cancel = false;
        _menu = null;
        _dolly?.End(false);
        _dolly = null;
    }

    public string? Draw(UIConfiguration settings, bool held, ActionContext context)
    {
        _cancel |= ImGui.IsKeyPressed(ImGuiKey.Escape, false);
        string? chosen = null;
        if (_dolly != null) DrawDolly(context.Live);
        else if (_wheel)
        {
            if (_cancel) _wheel = false;
            else chosen = DrawWheel(settings, held, context);
        }
        else if (_search)
        {
            chosen = DrawSearch(settings, context);
        }
        _cancel = false;
        if (string.IsNullOrEmpty(chosen)) return null;
        _recent.Remove(chosen);
        _recent.Insert(0, chosen);
        return chosen;
    }

    private string? DrawSearch(UIConfiguration settings, ActionContext context)
    {
        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        var viewport = ImGui.GetMainViewport();
        float width = MathF.Min(theme.Picker.WideWidth + theme.Form.LabelColumnWidth,
            viewport.WorkSize.X / scale - 2f * theme.Page.Inset);
        float row = theme.Controls.FormRowHeight;
        float pad = theme.Page.ActionGap;
        var items = ActionSearch.Find(_query, settings, _recent, context).ToArray();
        int capacity = Math.Clamp((int)((viewport.WorkSize.Y / scale - theme.Controls.SearchHeight
            - 3f * pad - 2f * theme.Page.Inset) / row), 1, theme.Picker.MaximumRows);
        int rows = Math.Clamp(items.Length, 1, capacity);
        float height = theme.Controls.SearchHeight + row * rows + pad * 3;
        float fullHeight = height + (capacity - rows) * row;
        var anchor = viewport.WorkPos + (viewport.WorkSize - new Vector2(width, fullHeight) * scale) / 2;
        if (_focus) FloatingSurface.OpenPopup(PopupId);
        string? picked = null;
        _search = FloatingSurface.Popup(PopupId, new FloatingSurfaceProps
        {
            Width = width, Height = height, AnchorMin = anchor, AnchorMax = anchor,
            Treatment = FloatingSurfaceTreatment.Glass,
        }, () =>
        {
            if (_cancel)
            {
                ImGui.CloseCurrentPopup();
                return;
            }
            ImGui.SetCursorScreenPos(ImGui.GetWindowPos() + new Vector2(pad * scale));
            if (_focus) ImGui.SetKeyboardFocusHere();
            _focus = false;
            FilterPillWidgets.FilterPill("##action-query", _query, value =>
            {
                _query = value;
                _selected = _first = 0;
            }, "Search", new ControlStyle { Width = UiWidth.Fixed(width - pad * 2f) });
            var draw = ImGui.GetWindowDrawList();
            var start = ImGui.GetWindowPos() + new Vector2(pad, theme.Controls.SearchHeight + 2f * pad) * scale;
            if (items.Length == 0)
            {
                draw.AddText(start, Color(theme.TextMuted), "No matching actions");
                return;
            }
            if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) _selected++;
            if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) _selected--;
            _selected = (_selected + items.Length) % items.Length;
            _first = Math.Clamp(_first, Math.Max(0, _selected - rows + 1), _selected);
            if (ImGui.IsWindowHovered() && ImGui.GetIO().MouseWheel != 0)
            {
                _first = Math.Clamp(_first - Math.Sign(ImGui.GetIO().MouseWheel), 0, Math.Max(0, items.Length - rows));
                _selected = Math.Clamp(_selected, _first, _first + rows - 1);
            }
            for (int i = _first; i < Math.Min(items.Length, _first + rows); i++)
            {
                var min = start + new Vector2(0, (i - _first) * row * scale);
                var max = min + new Vector2(width - 2 * pad, row) * scale;
                bool hover = ImGui.IsMouseHoveringRect(min, max);
                if (hover && ImGui.GetIO().MouseDelta != Vector2.Zero) _selected = i;
                TreeRowWidgets.DrawChoiceHighlight(min, max, i == _selected, hover);
                var id = items[i].Id;
                var keys = KeybindRegistry.Slots(settings, id);
                string shortcut = keys.Secondary.Length == 0 ? keys.Primary :
                    keys.Primary.Length == 0 ? keys.Secondary : keys.Primary + " / " + keys.Secondary;
                float y = (min.Y + max.Y - ImGui.GetTextLineHeight()) / 2;
                float x = max.X - pad * scale - ImGui.CalcTextSize(shortcut).X;
                if (shortcut.Length > 0)
                {
                    var inset = new Vector2(pad * scale, (row - theme.Controls.WorkspaceHeight) * scale / 2f);
                    draw.AddRectFilled(new Vector2(x - inset.X, min.Y + inset.Y),
                        new Vector2(max.X, max.Y - inset.Y), Color(theme.Chrome.InputWell), theme.Radii.Control * scale);
                    draw.AddText(new Vector2(x, y), Color(theme.TextMuted), shortcut);
                }
                draw.PushClipRect(min, new Vector2(x - 2f * pad * scale, max.Y), true);
                draw.AddText(new Vector2(min.X + pad * scale, y), Color(theme.Text), id);
                draw.PopClipRect();
                if (hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) picked = id;
            }
            if (ImGui.IsKeyPressed(ImGuiKey.Enter, false)) picked = items[_selected].Id;
            if (picked != null) ImGui.CloseCurrentPopup();
        }) && !_cancel && picked == null;
        return picked;
    }

    private static void BeginOverlay(string id)
    {
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.WorkPos);
        ImGui.SetNextWindowSize(viewport.WorkSize);
        ImGui.Begin(id, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoScrollWithMouse);
    }

    private void DrawDolly(CameraReading? live)
    {
        var drag = _dolly!;
        if (!drag.Matches(live))
        {
            Reset();
            return;
        }

        BeginOverlay("##poser-dolly");
        try
        {
            if (ImGui.IsWindowAppearing()) ImGui.SetWindowFocus();
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
            bool cancel = _cancel || ImGui.IsMouseClicked(ImGuiMouseButton.Right);
            float x = ImGui.GetMousePos().X / ImGuiHelpers.GlobalScale;
            if (!cancel && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                var viewport = ImGui.GetMainViewport();
                var point = (ImGui.GetMousePos() - viewport.Pos) / viewport.Size;
                notices.Report(drag.Begin(point, x), KeybindRegistry.Dolly, refusal: true);
            }
            const string edit = "##dolly-drag";
            bool failed = false;
            if (!cancel && drag.Dragging && !ImGui.IsMouseClicked(ImGuiMouseButton.Left) && ImGui.GetIO().MouseDelta.X != 0)
            {
                ValueEdits.ChangeValue(edit, () =>
                {
                    var result = drag.Move(live!, x);
                    failed = !result.Success;
                    if (failed) notices.Report(result, KeybindRegistry.Dolly, refusal: true);
                });
            }
            if (cancel || failed || (drag.Dragging && !ImGui.IsMouseDown(ImGuiMouseButton.Left)))
            {
                ValueEdits.ChangeValue(edit, () =>
                    notices.Report(drag.End(cancel), KeybindRegistry.Dolly, refusal: true));
                ValueEdits.Commit(edit);
                _dolly = null;
                return;
            }

            var theme = ActiveTheme;
            float pad = theme.Page.ActionGap * ImGuiHelpers.GlobalScale;
            string hint = drag.Dragging
                ? $"Dolly   {live!.FoV * 180 / MathF.PI:0.0}°   ·   Release to finish   ·   Esc to cancel"
                : "Dolly   ·   Drag horizontally on a surface   ·   Esc to cancel";
            var size = ImGui.CalcTextSize(hint) + new Vector2(4 * pad, 2 * pad);
            var min = ImGui.GetWindowPos() + new Vector2((ImGui.GetWindowSize().X - size.X) / 2, 3 * pad);
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(min, min + size, Color(FloatingSurface.FillColor), theme.Radii.Surface * ImGuiHelpers.GlobalScale);
            draw.AddText(min + new Vector2(2 * pad, pad), Color(theme.Text), hint);
        }
        finally { ImGui.End(); }
    }

    private string? DrawWheel(UIConfiguration settings, bool held, ActionContext context)
    {
        if (_menu == null) ImGui.SetNextWindowFocus();
        var menu = _menu ??= new RadialMenu(settings);
        var theme = ActiveTheme;
        float scale = ImGuiHelpers.GlobalScale;
        float row = theme.Controls.FormRowHeight * scale;
        var viewport = ImGui.GetMainViewport();
        var display = viewport.WorkSize;
        var font = FontRegistry.Resolve(FontFamily.Default, theme.Typography.BodySize);
        bool pushFont = font is { Available: true };
        if (pushFont) font!.Push();
        BeginOverlay("##poser-wheel");
        try
        {
            var mouse = ImGui.GetMousePos();
            int index = DrawChoices(menu, context, viewport.WorkPos, display, mouse, row, scale);
            float distance = Vector2.Distance(mouse, _center);
            bool back = ImGui.IsMouseClicked(ImGuiMouseButton.Right);
            if (!back && (_clickMode ? !ImGui.IsMouseClicked(ImGuiMouseButton.Left) : held)) return null;
            if (back || (_clickMode && distance < row))
            {
                if (menu.Path.Length == 0) _wheel = false;
                else
                {
                    menu.Back();
                    _openedAt = ImGui.GetTime();
                }
                return null;
            }
            // Moving the menu away from a screen edge must not turn a tap into a command.
            if (!_clickMode && Vector2.Distance(mouse, _press) < row)
            {
                _wheel = false;
                return null;
            }
            string path = menu.Path;
            string? action = menu.Choose(index);
            if (path == menu.Path) _wheel = false;
            else
            {
                _clickMode = true;
                _openedAt = ImGui.GetTime();
                _center = mouse;
            }
            return action;
        }
        finally
        {
            ImGui.End();
            if (pushFont) font!.Pop();
        }
    }

    internal static (string Label, TablerIcon? Icon) Presentation(string action) => action switch
    {
        KeybindRegistry.Dolly => ("Dolly cam", TablerIcon.Dolly),
        KeybindRegistry.GeneratePhysics => ("Generate physics", TablerIcon.Cube),
        KeybindRegistry.Center => ("Center camera", TablerIcon.Crosshair),
        KeybindRegistry.Portrait => ("Portrait", TablerIcon.Portrait),
        KeybindRegistry.Physics => ("Scene physics", TablerIcon.Bolt),
        KeybindRegistry.Playback => ("Play / pause", TablerIcon.PlayerPlay),
        KeybindRegistry.Light => ("Light", TablerIcon.Bulb),
        KeybindRegistry.Shadows => ("Shadows", TablerIcon.Moon),
        KeybindRegistry.Reflections => ("Reflections", TablerIcon.SelectMirror),
        KeybindRegistry.BakeIk => ("Bake IK", TablerIcon.BakeIk),
        KeybindRegistry.IkHandles => ("Show IK handles", TablerIcon.IkHandles),
        KeybindRegistry.Plant => ("Plant", TablerIcon.PlantIk),
        KeybindRegistry.EnableIk => ("Enable IK", TablerIcon.Armature),
        "Translate mode" => ("Move", TablerIcon.ArrowsMove),
        "Rotate mode" => ("Rotate", TablerIcon.Rotate),
        "Scale mode" => ("Scale", TablerIcon.ArrowsDiagonal),
        "Toggle transform space" => ("Local / World", null),
        "Toggle bone overlay" => ("Bone overlay", TablerIcon.Bone),
        "Open pose library" => ("Pose library", TablerIcon.LayoutGrid),
        "Undo" or "Redo" => (action, TablerIcon.ArrowBackUp),
        _ => (action, TablerIcon.Bolt),
    };

    private const float Step = MathF.Tau / 8;
    private static Vector2 Direction(int i) => new(MathF.Sin(i * Step), -MathF.Cos(i * Step));

    private int DrawChoices(RadialMenu menu, ActionContext context, Vector2 origin, Vector2 size, Vector2 mouse, float row, float scale)
    {
        var theme = ActiveTheme;
        float gap = theme.Page.ActionGap * scale;
        float icon = theme.Controls.SmallIconSize * scale;
        float padding = theme.Typography.BodySize * scale;
        float radius = row * 3 + theme.Spacing.Three * scale;
        float horizontalRadius = MathF.Min(radius, size.X / 2 - 3 * row - gap);
        float maxWidth = MathF.Min((size.X - 5 * gap) / 3, size.X / 2 - horizontalRadius - gap);
        Span<Vector2> offsets = stackalloc Vector2[8];
        Span<Vector2> halves = stackalloc Vector2[8];
        Span<bool> enabled = stackalloc bool[8];
        Span<bool> branches = stackalloc bool[8];
        for (int i = 0; i < 8; i++)
        {
            branches[i] = menu.HasChildren(i);
            enabled[i] = branches[i] || context.Allows(menu.Items[i]);
            float width = ImGui.CalcTextSize(Presentation(menu.Items[i]).Label).X
                + 2 * padding + icon + gap + (branches[i] ? 2 * gap : 0);
            halves[i] = new Vector2(MathF.Min(width, MathF.Max(3 * row, maxWidth)), row) / 2;
        }

        // Leave room beside long labels in the top and bottom positions.
        var margin = new Vector2(row);
        for (int i = 0; i < 8; i++)
        {
            var dir = Direction(i);
            float inset = MathF.Abs(dir.X) * horizontalRadius - theme.Spacing.One * scale;
            if (i % 2 == 1)
                inset = MathF.Max(inset, halves[dir.Y < 0 ? 0 : 4].X + 1.5f * gap);
            offsets[i] = new Vector2(MathF.Round(dir.X) * (inset + halves[i].X),
                dir.Y * (radius - gap / 2) + (i == 4 ? gap + 2 * scale : 0));
            if (menu.Items[i].Length > 0)
                margin = Vector2.Max(margin, Vector2.Abs(offsets[i]) + halves[i] + new Vector2(gap));
        }
        margin = Vector2.Min(margin, size / 2);
        _center = Vector2.Clamp(_center, origin + margin, origin + size - margin);

        // Hit test the final positions even while the buttons slide into place.
        var delta = mouse - _center;
        float distance = delta.Length();
        int index = distance < row || (_clickMode && distance > radius + row)
            ? -1 : ((int)MathF.Floor(MathF.Atan2(delta.X, -delta.Y) / Step + 0.5f) + 8) % 8;
        for (int i = 0; i < 8; i++)
        {
            var point = _center + offsets[i];
            if (menu.Items[i].Length > 0 && ImGui.IsMouseHoveringRect(point - halves[i], point + halves[i], false))
                index = i;
        }
        if (index >= 0 && !enabled[index]) index = -1;

        var draw = ImGui.GetWindowDrawList();
        float progress = Math.Clamp((float)(ImGui.GetTime() - _openedAt) / theme.Motion.HoverPop, 0f, 1f);
        float reveal = 1 - MathF.Pow(1 - progress, 3);
        uint Ink(Vector4 color) => Color(color.Fade(reveal));
        var panel = InspectorStyle.TitleColor(theme) with { W = FloatingSurface.FillColor.W };
        float rounding = theme.Radii.Surface * scale;
        for (int i = 0; i < 8; i++)
        {
            string id = menu.Items[i];
            if (id.Length == 0) continue;
            var (label, glyph) = Presentation(id);
            bool active = i == index;
            var point = _center + offsets[i] - Direction(i) * (padding + scale) * (1 - reveal);
            var min = point - halves[i];
            var max = point + halves[i];
            var shadow = new Vector2(0, 3 * scale);
            for (int j = 1; j <= 4; j++)
            {
                var spread = new Vector2(j * scale);
                draw.AddRectFilled(min + shadow - spread, max + shadow + spread,
                    Ink(new Vector4(0, 0, 0, 0.045f)), rounding + spread.X);
            }
            var fill = active ? Vector4.Lerp(panel, theme.Accent, 0.32f) : panel;
            draw.AddRectFilled(min, max, Ink(fill), rounding);
            draw.AddRect(min, max, Ink(active ? theme.Accent : theme.Glass.BorderSide), rounding);
            if (!active)
                draw.AddLine(min + new Vector2(rounding, scale), new Vector2(max.X - rounding, min.Y + scale),
                    Ink(theme.Glass.BorderTop));
            var start = new Vector2(min.X + padding, point.Y - icon / 2);
            var tint = !enabled[i] ? theme.TextMuted.Fade(0.55f) : active ? Vector4.Lerp(theme.Accent, theme.Text, 0.32f) : theme.Text;
            if (glyph.HasValue)
                TablerIconWidgets.IconIn(start, start + new Vector2(icon), glyph.Value, tint, opacity: reveal, flipX: id == "Redo");
            else
                DrawGlobe(draw, start + new Vector2(icon / 2), icon * 0.38f, Ink(tint), scale);
            float x = start.X + icon + gap;
            float limit = max.X - padding - x;
            if (branches[i])
            {
                limit -= 2 * gap;
                var tip = new Vector2(max.X - padding, point.Y);
                draw.AddTriangleFilled(tip - new Vector2(gap / 2), tip, tip + new Vector2(-gap / 2, gap / 2), Ink(tint));
            }
            if (ImGui.CalcTextSize(label).X > limit)
                label = TextWidgets.TruncateText(label, new TextStyle { Size = theme.Typography.BodySize }, limit);
            draw.AddText(new Vector2(x, point.Y - ImGui.GetTextLineHeight() / 2), Ink(enabled[i] ? theme.Text : tint), label);
        }

        float r = row * 0.88f;
        draw.AddCircleFilled(_center, r, Ink(panel.Fade(0.55f)));
        draw.AddCircle(_center, r, Ink(panel), 64, 7 * scale);
        draw.AddCircle(_center, r + 3.5f * scale, Ink(theme.Glass.BorderTop), 64);
        draw.AddCircle(_center, r - 3.5f * scale, Ink(theme.Glass.BorderSide), 64);
        draw.AddCircleFilled(_center, 2.4f * scale, Ink(theme.TextMuted));
        if (index >= 0)
        {
            float angle = index * Step - MathF.PI / 2;
            draw.PathArcTo(_center, r, angle - 0.32f, angle + 0.32f, 16);
            draw.PathStroke(Ink(theme.Accent), ImDrawFlags.None, 4 * scale);
            var dir = Direction(index);
            var side = new Vector2(-dir.Y, dir.X) * gap / 2;
            var tail = _center + dir * icon;
            draw.AddTriangleFilled(tail - side, tail + dir * gap * 0.75f, tail + side, Ink(theme.Accent));
        }
        return index;
    }

    private static void DrawGlobe(ImDrawListPtr draw, Vector2 center, float radius, uint ink, float scale)
    {
        draw.AddCircle(center, radius, ink, 24, scale * 1.4f);
        draw.AddLine(center - Vector2.UnitX * radius, center + Vector2.UnitX * radius, ink, scale);
        for (int i = 0; i < 24; i++)
        {
            float angle = MathF.Tau * i / 24;
            draw.PathLineTo(center + new Vector2(0.42f * MathF.Cos(angle), MathF.Sin(angle)) * radius);
        }
        draw.PathStroke(ink, ImDrawFlags.Closed, scale);
    }

    private static uint Color(Vector4 color) => ImGui.ColorConvertFloat4ToU32(color);
}
