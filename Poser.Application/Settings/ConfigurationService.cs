using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Poser.Application.Presentation;
using Poser.Documents.Config;

namespace Poser.Application.Settings;

public enum ConfigResetScope { All, Display, Skeleton, UI }

/// <summary>
/// Loads, upgrades and saves Poser's settings, and tells every reader when
/// they change. Every setting is saved through <see cref="Save()"/>.
/// </summary>
public sealed class ConfigurationService : IDisposable
{
    public PoserConfiguration Config { get; private set; }

    private readonly ConfigurationFileStore _store;
    private readonly bool _canSave;
    public string SaveFailure { get; private set; } = string.Empty;

    // Only drawing code reads the preview. Commands and file writes always read Config.
    public PoserConfiguration Visual => _preview ?? Config;
    private PoserConfiguration? _preview;
    public void Preview(PoserConfiguration? preview)
    {
        _preview = preview;
        OnConfigurationChanged?.Invoke();
    }

    /// <summary>Raised after a change was saved, and while the Settings
    /// window shows a change it has not saved yet.</summary>
    public event Action? OnConfigurationChanged;

    /// <summary>
    /// Failure detail returned by configuration storage, displayed in Settings.
    /// Empty when loading succeeded.
    /// </summary>
    public string LoadFailure { get; private set; } = string.Empty;

    public ConfigurationService(ConfigurationFileStore store)
    {
        _store = store;
        var loaded = store.Load();
        _canSave = loaded.CanSave;
        Config = loaded.Configuration;
        LoadFailure = loaded.Failure;
        // Recovery defaults must not prune a backup folder using a guessed retention limit.
        if (LoadFailure.Length != 0) Config.AutoSave.Enabled = false;
        bool upgraded = MigrateConfig();
        upgraded |= BoneVisibilityDefaults.Upgrade(Config.Skeleton);

        // Saved below on an upgrade or a new install, otherwise with the next save.
        Config.Library.EnsureDefaults();

        // Saved at once: an id that changed between sessions would make your own
        // scenes look shared.
        bool newInstall = Config.Library.InstallId == Guid.Empty;
        if (newInstall)
            Config.Library.InstallId = Guid.NewGuid();

        if (upgraded || newInstall)
            Save(notify: false);
    }

    /// <summary>
    /// Brings saved settings from an older Poser up to
    /// <see cref="PoserConfiguration.LatestVersion"/>, one version at a time, so
    /// settings that skipped a release still get every step in order.
    /// Returns true when anything was upgraded and needs saving.
    ///
    /// <para>Version 2: the bone colors reset once to the current defaults,
    /// which also makes selected and hovered bones follow the accent color.
    /// Sizes, opacity and every other setting keep their saved values.</para>
    ///
    /// <para>Version 3: each action gets a first and a second key binding. The
    /// saved key binding becomes the first.</para>
    /// </summary>
    private bool MigrateConfig()
    {
        if (Config.Version >= PoserConfiguration.LatestVersion)
            return false;

        if (Config.Version < 2)
        {
            var defaults = new SkeletonConfiguration();
            var skeleton = Config.Skeleton;
            skeleton.BoneColor = defaults.BoneColor;
            skeleton.BoneOutlineColor = defaults.BoneOutlineColor;
            skeleton.SelectedBoneColor = defaults.SelectedBoneColor;
            skeleton.ModifiedBoneColor = defaults.ModifiedBoneColor;
            skeleton.HoveredBoneColor = defaults.HoveredBoneColor;
            skeleton.IkChainColor = defaults.IkChainColor;
            skeleton.MirroredBoneColor = defaults.MirroredBoneColor;
        }

        if (Config.Version < 3)
            Config.UI.MigrateKeybindsToSlots();
        // A bone dot size still at the old default takes the new default. A size someone chose stays.
        if (Config.Version < 4
            && Math.Abs(Config.Skeleton.BoneDotRadius - 3.4f) < 0.01f)
            Config.Skeleton.BoneDotRadius = new SkeletonConfiguration().BoneDotRadius;

        // The old default depth was 200; a config still at it takes the
        // new default. A depth the user chose stays.
        if (Config.Version < 5 && Config.UndoDepth == 200)
            Config.UndoDepth = 500;
        Config.Version = PoserConfiguration.LatestVersion;
        return true;
    }

    /// <summary>Start from current settings so changes from other windows survive a save.</summary>
    public PoserConfiguration Draft()
    {
        var options = ConfigurationFileStore.JsonOptions;
        return JsonSerializer.Deserialize<PoserConfiguration>(
            JsonSerializer.SerializeToUtf8Bytes(Config, options), options)!;
    }

    public bool SaveSettings(PoserConfiguration next, PoserConfiguration draft, Poser.Domain.Scene.ObjectPlacementMode initialPlacement)
    {
        // Preserve changes made in other windows and leave the draft editable if the write fails.
        if (draft.DefaultSpawnPlacement != initialPlacement) next.DefaultSpawnPlacement = draft.DefaultSpawnPlacement;
        next.OpenOnGPoseEnter = draft.OpenOnGPoseEnter;
        next.CloseWithGPose = draft.CloseWithGPose;
        next.RelativeSecondaryBones = draft.RelativeSecondaryBones;
        next.LinkSiblingBones = draft.LinkSiblingBones;
        next.SelectionChangesGPoseTarget = draft.SelectionChangesGPoseTarget;
        next.GPoseTargetChangesSelection = draft.GPoseTargetChangesSelection;
        next.BlockGPoseMouseTargeting = draft.BlockGPoseMouseTargeting;
        next.StartGPoseWithoutDepthOfField = draft.StartGPoseWithoutDepthOfField;
        next.UndoDepth = draft.UndoDepth;
        next.PerBoneSymmetry = draft.PerBoneSymmetry;
        next.AutoLinkPairedBones = draft.AutoLinkPairedBones;
        next.AutoSave = draft.AutoSave;
        next.Gizmo = draft.Gizmo;
        next.Camera = draft.Camera;
        next.Display = draft.Display;
        next.Transform = draft.Transform;
        next.Library.UseLibraryWhenImporting = draft.Library.UseLibraryWhenImporting;
        next.Library.ShowFileExtensions = draft.Library.ShowFileExtensions;
        draft.UI.LastTransformTool = next.UI.LastTransformTool;
        draft.UI.MapMirrorSelection = next.UI.MapMirrorSelection;
        draft.UI.SectionDisclosure = next.UI.SectionDisclosure;
        draft.UI.DetachedPlacements = next.UI.DetachedPlacements;
        next.UI = draft.UI;
        foreach (var preset in next.Skeleton.BoneVisibilityPresets)
        {
            var edited = draft.Skeleton.BoneVisibilityPresets.Find(item => item.Name == preset.Name);
            if (edited != null) preset.ShowByDefault = edited.ShowByDefault;
        }
        draft.Skeleton.BoneMapPresets = next.Skeleton.BoneMapPresets;
        draft.Skeleton.BoneVisibilityPresets = next.Skeleton.BoneVisibilityPresets;
        next.Skeleton = draft.Skeleton;
        if (!TrySave(next, notify: false)) return false;
        Config.Library.EnsureHomeRootsExist();
        OnConfigurationChanged?.Invoke();
        return true;
    }

    public void Save() => Save(notify: true);
    public bool Save(bool notify) => TrySave(Config, notify);

    public bool TrySave(PoserConfiguration candidate, bool notify = true)
    {
        if (!_canSave)
        {
            SaveFailure = LoadFailure;
            return false;
        }
        // Open reference windows keep the entries they are editing.
        candidate.ReferenceImages = Config.ReferenceImages;
        try { _store.Save(candidate); }
        catch (Exception error)
        {
            SaveFailure = error.Message;
            return false;
        }

        SaveFailure = string.Empty;
        Config = candidate;
        if (notify) OnConfigurationChanged?.Invoke();
        return true;
    }

    public static void ResetSection(PoserConfiguration config, ConfigResetScope scope)
    {
        switch (scope)
        {
            case ConfigResetScope.Display: config.Display = new(); break;
            case ConfigResetScope.Skeleton:
                config.Skeleton = new();
                BoneVisibilityDefaults.Upgrade(config.Skeleton);
                break;
            case ConfigResetScope.UI: config.UI = new(); break;
        }
    }

    public bool Reset(ConfigResetScope scope)
    {
        var next = scope == ConfigResetScope.All ? new PoserConfiguration() : Draft();
        if (scope == ConfigResetScope.All)
        {
            next.Library.InstallId = Config.Library.InstallId;
            next.Library.EnsureDefaults();
            BoneVisibilityDefaults.Upgrade(next.Skeleton);
        }
        else ResetSection(next, scope);
        return TrySave(next);
    }

    public void Dispose() => Save(notify: false);

    #region Anonymous Mode

    // The random names for anonymous mode, one per actor for the whole GPose
    // session, so an actor keeps the same random name. They are filed by the
    // actor's lasting id, which stays the same when the actor is redrawn.
    private readonly Dictionary<Guid, string> _lineageAnonymousNames = new();

    /// <summary>
    /// The name to show for an actor. A nickname given in Poser comes first,
    /// then a random name when <c>Display.AnonymousMode</c> is on, then the
    /// actor's name in the scene, which the caller passes in.
    /// </summary>
    public string GetDisplayName(Guid actorLineage, string rawName)
    {
        if (_lineageNicknames.TryGetValue(actorLineage, out var nickname))
            return nickname;

        if (!Config.Display.AnonymousMode)
            return StripObjectIndex(rawName);

        if (!_lineageAnonymousNames.TryGetValue(actorLineage, out var anonName))
        {
            anonName = GenerateRandomName();
            _lineageAnonymousNames[actorLineage] = anonName;
        }
        return anonName;
    }

    /// <summary>Removes the object number at the end of a scene name
    /// ("Name (201)"). Only this method does it, so the name looks the same
    /// everywhere.</summary>
    public static string StripObjectIndex(string rawName)
    {
        int open = rawName.LastIndexOf('(');
        if (open <= 0 || open >= rawName.Length - 2 || rawName[^1] != ')')
            return rawName;
        for (int i = open + 1; i < rawName.Length - 1; i++)
            if (rawName[i] is < '0' or > '9')
                return rawName;
        return rawName.AsSpan(0, open).TrimEnd().ToString();
    }

    // Nicknames, filed by the actor's lasting id.
    private readonly Dictionary<Guid, string> _lineageNicknames = new();

    /// <summary>Goes up every time an actor is renamed or the names are
    /// cleared, so text that shows a name can tell it needs redrawing.</summary>
    public int NamesRevision { get; private set; }

    public void SetNickname(Guid actorLineage, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            _lineageNicknames.Remove(actorLineage);
        else
            _lineageNicknames[actorLineage] = name.Trim();
        NamesRevision++;
    }

    public string? GetNickname(Guid actorLineage) =>
        _lineageNicknames.TryGetValue(actorLineage, out var name) ? name : null;

    public void ResetSessionNames()
    {
        // In the next GPose session, a lasting id can belong to a different
        // actor. So names survive an actor leaving or being undone within one
        // session, but not a new session.
        _lineageNicknames.Clear();
        _lineageAnonymousNames.Clear();
        NamesRevision++;
    }

    private static readonly Random _random = new();

    private static string GenerateRandomName()
    {
        const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        return new string(Enumerable.Range(0, 5).Select(_ => chars[_random.Next(chars.Length)]).ToArray());
    }

    #endregion
}
