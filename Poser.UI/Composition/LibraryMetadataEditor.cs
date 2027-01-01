using Poser.Domain;
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Poser.Application.Library;
using Poser.UI.Views;
using Poser.UI.Widgets;
using Poser.Documents.Files;
using Poser.Documents.Library;
using static Poser.UI.Widgets.ButtonWidgets;
using static Poser.UI.Widgets.DialogWidgets;
using static Poser.UI.Widgets.TextInputWidgets;
using static Poser.UI.Widgets.TextWidgets;
using static Poser.UI.Widgets.Themes;

namespace Poser.UI;

/// <summary>Metadata draft and image-picker lifetime, independent of library navigation.</summary>
internal sealed class LibraryMetadataEditor(
    LibraryFileOperations _operations, UserNotices _notices)
{
    private bool _metaOpen;

    private LibraryMetadata _draft = null!;

    private string _metaAuthor = string.Empty;

    private string _metaTags = string.Empty;

    private string _metaDescription = string.Empty;

    private PosePreviewImageEdit _metaImage = PosePreviewImageEdit.Keep;

    /// <summary>The picker for a preview image. Its own dialog rather than the
    /// pose browser's: the extensions differ, and a dialog remembers the
    /// folder it was last in.</summary>
    private readonly FileDialog _metaImageBrowser =
        new("Preview image", new[] { ".png", ".jpg", ".jpeg" });

    /// <summary>Where the image picker last landed, so a second edit opens
    /// where the first one left off.</summary>
    private string _lastImageFolder = string.Empty;


    public void Open(PoseLibraryTileRow tile)
    {
        var result = _operations.OpenMetadata(tile.Id, out var draft);
        if (draft is null)
        {
            _notices.Report(result, "Edit metadata");
            return;
        }
        _draft = draft;
        _metaAuthor = draft.Author;
        _metaTags = draft.Tags;
        _metaDescription = draft.Description;
        _metaImage = PosePreviewImageEdit.Keep;
        _metaOpen = true;
    }

    public void Draw()
    {
        // An ImGui modal blocks the file picker; resume the same draft on return.
        if (!_metaImageBrowser.IsOpen) DrawMetadataModal();
        _metaImageBrowser.Draw();
    }

    private void DrawMetadataModal()
    {
        if (!_metaOpen)
            return;
        Dialog(
            "##library-metadata",
            _metaOpen,
            next => _metaOpen = next,
            "Edit metadata",
            height: 400f,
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
                ImGui.GetCursorScreenPos(), "Author", captionStyle);
            ImGui.Dummy(new Vector2(1f, captionAdvance));
            TextInput(
                "##library-metadata-author", _metaAuthor,
                next => _metaAuthor = next,
                placeholder: "Author");
            ImGui.Dummy(new Vector2(0f, rowGap));

            TextAt(
                ImGui.GetCursorScreenPos(),
                "Tags (comma-separated)", captionStyle);
            ImGui.Dummy(new Vector2(1f, captionAdvance));
            TextInput(
                "##library-metadata-tags", _metaTags,
                next => _metaTags = next,
                placeholder: "tag, tag");
            ImGui.Dummy(new Vector2(0f, rowGap));

            TextAt(
                ImGui.GetCursorScreenPos(), "Description", captionStyle);
            ImGui.Dummy(new Vector2(1f, captionAdvance));
            TextInput(
                "##library-metadata-description", _metaDescription,
                next => _metaDescription = next,
                placeholder: "What this pose is for");
            ImGui.Dummy(new Vector2(0f, rowGap));

            bool willHaveImage = _metaImage.Remove
                ? false
                : _metaImage.Base64 is { Length: > 0 } || _draft.HasImage;
            TextAt(
                ImGui.GetCursorScreenPos(),
                willHaveImage ? "Preview image: stored" : "Preview image: none",
                captionStyle);
            ImGui.Dummy(new Vector2(1f, captionAdvance));

            float gap = theme.Page.ActionGap * scale;
            float half = (ImGui.GetContentRegionAvail().X - gap) * 0.5f / scale;
            var pairStyle = new ControlStyle
            {
                Width = UiWidth.Fixed(MathF.Max(1f, half)),
            };
            if (Button(
                    willHaveImage ? "Replace image" : "Add image",
                    style: pairStyle,
                    id: "library-metadata-image-set"))
                _metaImageBrowser.Open(
                    _lastImageFolder,
                    chosen =>
                    {
                        _lastImageFolder =
                            System.IO.Path.GetDirectoryName(chosen)
                            ?? _lastImageFolder;
                        var read = PoseLibraryFileActions.ReadPreviewImage(
                            chosen, out var encoded);
                        if (read.Succeeded && encoded is { Length: > 0 })
                            _metaImage = PosePreviewImageEdit.Set(encoded);
                        else
                            _notices.Report(new Outcome(false, read.Detail), willHaveImage ? "Replace image" : "Add image");
                    });
            ImGui.SameLine(0f, gap);
            if (Button(
                    "Remove image",
                    style: pairStyle,
                    disabled: !willHaveImage,
                    id: "library-metadata-image-clear"))
                _metaImage = PosePreviewImageEdit.Cleared;
            ImGui.Dummy(new Vector2(0f, rowGap));

            if (Button(
                    "Save",
                    variant: ButtonVariant.Primary,
                    style: pairStyle,
                    id: "library-metadata-confirm"))
            {
                var result = _operations.EditMetadata(
                    _draft, _metaAuthor, _metaTags, _metaDescription, _metaImage);
                if (!result.Succeeded)
                    _notices.Report(new Outcome(false, result.Detail), "Edit metadata ▸ Save");
                _metaOpen = false;
            }
            ImGui.SameLine(0f, gap);
            if (Button(
                    "Cancel", style: pairStyle, id: "library-metadata-cancel"))
                _metaOpen = false;
        });
    }


}
