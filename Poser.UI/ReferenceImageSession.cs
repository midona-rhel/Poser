using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using Poser.UI.Widgets;
using Poser.Documents.Config;
using Poser.Application.Settings;

namespace Poser.UI;

/// <summary>
/// Runtime state for one reference image. Its owned texture is released when
/// the image closes or the plugin is disposed.
/// </summary>
public sealed class ReferenceImageInstance
{
    internal ReferenceImageInstance(ReferenceImageEntry entry) => Entry = entry;

    public ReferenceImageEntry Entry { get; }

    public int Id => Entry.Id;

    public string Name => Entry.Name;

    /// <summary>Frame-usable ImGui handle, or 0 while the picture is loading
    /// or after it failed.</summary>
    public nint Handle { get; internal set; }

    /// <summary>The picture's own pixels. The window's aspect ratio and its
    /// first seating both come from this and nothing else.</summary>
    public Vector2 Pixels { get; internal set; }

    public bool Loading { get; internal set; }

    /// <summary>Why there is no picture, in the words the empty state shows.
    /// Null while loading and while a picture is up.</summary>
    public string? Failure { get; internal set; }

    internal IDalamudTextureWrap? Wrap;

    public float Aspect =>
        Pixels.X > 0f && Pixels.Y > 0f ? Pixels.X / Pixels.Y : 0f;
}

/// <summary>
/// Runtime reference-image roster. Owns config synchronization, the file
/// dialog that adds pictures, every texture, and the add/remove events the
/// window set turns into windows.
///
/// <para>Config writes are deferred to the end of a gesture: dragging a
/// window or its opacity slider writes the entry every frame and saves the
/// plugin config only once no mouse button is down, so a drag costs one file
/// write rather than one per frame.</para>
/// </summary>
public sealed class ReferenceImageSession : IDisposable
{
    private static readonly string[] ImageExtensions =
        [".png", ".jpg", ".jpeg"];

    private readonly ITextureProvider _textures;
    private readonly ConfigurationService _configuration;
    private readonly UserNotices _notices;

    private readonly FileDialog _browser =
        new("Add Reference Image", ImageExtensions);

    private readonly List<ReferenceImageInstance> _instances = new();

    /// <summary>The only cross-thread channel. A null wrap carries the reason
    /// instead.</summary>
    private readonly ConcurrentQueue<(ReferenceImageInstance Instance,
        IDalamudTextureWrap? Wrap, string? Failure)> _completed = new();

    private readonly global::Poser.UI.Controls.RememberedFolder _folder =
        new(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));

    private bool _restored;
    private bool _dirty;
    private bool _disposed;

    public ReferenceImageSession(
        ITextureProvider textures,
        ConfigurationService configuration,
        UserNotices notices)
    {
        _textures = textures;
        _configuration = configuration;
        _notices = notices;
    }

    /// <summary>A picture joined the roster and wants a window.</summary>
    public event Action<ReferenceImageInstance>? OnAdded;

    /// <summary>A picture left the roster and its window must go.</summary>
    public event Action<ReferenceImageInstance>? OnRemoved;

    public IReadOnlyList<ReferenceImageInstance> Instances => _instances;

    private ReferenceImageConfiguration Roster =>
        _configuration.Config.ReferenceImages;

    /// <summary>Open each saved image once. Missing files keep a window that explains the failure.</summary>
    public void Restore()
    {
        if (_restored || _disposed)
            return;
        _restored = true;
        foreach (var entry in Roster.Images)
            Adopt(entry);
    }

    /// <summary>The picker stays open even when the window that launched it closes.</summary>
    public void OpenAddDialog() => _folder.Open(_browser, path => Add(path));

    /// <summary>Pumped every frame from the UI root, outside every window —
    /// see <see cref="OpenAddDialog"/>.</summary>
    public void DrawDialogs() => _browser.Draw();

    public int Revision { get; private set; }

    public void Rename(ReferenceImageInstance image, string name)
    {
        image.Entry.Name = name;
        Revision++;
        _configuration.Save();
    }

    public ReferenceImageInstance Add(string filePath)
    {
        var entry = Roster.Add(filePath);
        _configuration.Save();
        return Adopt(entry);
    }

    /// <summary>Closes one picture for good: the entry leaves the config, the
    /// window leaves the window set, and the texture is released here.
    /// </summary>
    public void Close(ReferenceImageInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (!_instances.Remove(instance))
            return;
        Revision++;
        Roster.Remove(instance.Id);
        _dirty = false;
        _configuration.Save();
        Release(instance);
        OnRemoved?.Invoke(instance);
    }

    /// <summary>
    /// Toggles whether the image is shown. The window set and sidebar read
    /// this session state directly.
    ///
    /// <para>Saved on the spot rather than marked dirty: this is a click, not
    /// a drag, and the end-of-gesture save exists for gestures.</para>
    /// </summary>
    public void SetHidden(ReferenceImageInstance instance, bool hidden)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (instance.Entry.Hidden == hidden)
            return;
        instance.Entry.Hidden = hidden;
        _dirty = false;
        _configuration.Save();
    }

    /// <summary>Whether the picture is currently set aside.</summary>
    public static bool IsHidden(ReferenceImageInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return instance.Entry.Hidden;
    }

    /// <summary>
    /// Creates another placement of the same image. Identity is independent
    /// of path so one file can have multiple placements. The copy carries the
    /// original's opacity and arrives visible, seating itself from the
    /// picture's own pixels rather than landing exactly under the original
    /// where it could not be told apart.
    /// </summary>
    public ReferenceImageInstance Duplicate(ReferenceImageInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var copy = Roster.Add(instance.Entry.FilePath);
        copy.Opacity = instance.Entry.Opacity;
        _dirty = false;
        _configuration.Save();
        return Adopt(copy);
    }

    /// <summary>Save the final opacity when the drag ends.</summary>
    public void SetOpacity(ReferenceImageInstance instance, float opacity)
    {
        ArgumentNullException.ThrowIfNull(instance);
        float clamped = ReferenceImageConfiguration.ClampOpacity(opacity);
        if (clamped == instance.Entry.Opacity)
            return;
        instance.Entry.Opacity = clamped;
        _dirty = true;
    }

    /// <summary>
    /// Store the window in logical units. Ignore rounding below half a pixel
    /// so scaling the window does not trigger a save every frame.
    /// </summary>
    public void SetPlacement(
        ReferenceImageInstance instance, Vector2 position, Vector2 size)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var entry = instance.Entry;
        const float tolerance = 0.5f;
        if (MathF.Abs(entry.X - position.X) < tolerance
            && MathF.Abs(entry.Y - position.Y) < tolerance
            && MathF.Abs(entry.Width - size.X) < tolerance
            && MathF.Abs(entry.Height - size.Y) < tolerance)
            return;
        entry.X = position.X;
        entry.Y = position.Y;
        entry.Width = size.X;
        entry.Height = size.Y;
        _dirty = true;
    }

    /// <summary>
    /// One frame of housekeeping, run before the windows draw: finished loads
    /// are integrated and a settled gesture's roster is saved.
    /// </summary>
    public void Tick()
    {
        while (_completed.TryDequeue(out var done))
            Integrate(done.Instance, done.Wrap, done.Failure);

        // The save waits for every button to come up: a window drag and an
        // opacity drag both write the entry per frame, and the config is a
        // file.
        if (_dirty && !ImGui.IsAnyMouseDown())
        {
            _dirty = false;
            _configuration.Save();
        }
    }

    public void Dispose()
    {
        // A worker must either enqueue before this drain or release its own texture.
        lock (_completed)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        foreach (var instance in _instances)
            Release(instance);
        _instances.Clear();
        while (_completed.TryDequeue(out var done))
            done.Wrap?.Dispose();
        if (_dirty)
            _configuration.Save();
    }

    private ReferenceImageInstance Adopt(ReferenceImageEntry entry)
    {
        entry.Opacity = ReferenceImageConfiguration.ClampOpacity(entry.Opacity);
        if (string.IsNullOrWhiteSpace(entry.Name))
            entry.Name = ReferenceImageConfiguration.NameFor(entry.FilePath);
        var instance = new ReferenceImageInstance(entry);
        _instances.Add(instance);
        Revision++;
        StartLoad(instance);
        OnAdded?.Invoke(instance);
        return instance;
    }

    private static void Release(ReferenceImageInstance instance)
    {
        instance.Wrap?.Dispose();
        instance.Wrap = null;
        instance.Handle = 0;
        instance.Pixels = Vector2.Zero;
    }

    private void StartLoad(ReferenceImageInstance instance)
    {
        instance.Loading = true;
        instance.Failure = null;
        string path = instance.Entry.FilePath;
        _ = Task.Run(async () =>
        {
            IDalamudTextureWrap? wrap = null;
            string? failure = null;
            try
            {
                if (!File.Exists(path))
                    failure = "gone";
                else
                {
                    var bytes = await File.ReadAllBytesAsync(path)
                        .ConfigureAwait(false);
                    wrap = await _textures
                        .CreateFromImageAsync(bytes, "Poser reference image")
                        .ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                wrap?.Dispose();
                wrap = null;
                failure = "unreadable";
            }
            lock (_completed)
            {
                if (!_disposed)
                {
                    _completed.Enqueue((instance, wrap, failure));
                    return;
                }
            }
            wrap?.Dispose();
        });
    }

    /// <summary>
    /// Integrates a completed load on the render thread. Failures are reported
    /// once and include the image name.
    /// </summary>
    private void Integrate(
        ReferenceImageInstance instance, IDalamudTextureWrap? wrap, string? failure)
    {
        if (!_instances.Contains(instance))
        {
            // Closed while the load was in flight.
            wrap?.Dispose();
            return;
        }

        instance.Loading = false;
        if (wrap is null)
        {
            instance.Failure = failure == "gone"
                ? "This picture is no longer on disk."
                : "This picture could not be read.";
            _notices.Report(Poser.Domain.Outcome.Fail(failure == "gone"
                ? $"\"{instance.Name}\" is no longer at {instance.Entry.FilePath}."
                : $"\"{instance.Name}\" could not be read from {instance.Entry.FilePath}."),
                "Reference image", refusal: true);
            return;
        }

        instance.Wrap = wrap;
        instance.Handle = (nint)wrap.Handle.Handle;
        instance.Pixels = new Vector2(wrap.Width, wrap.Height);
        instance.Failure = null;
    }
}
