using Poser.Domain.Scene;
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Poser.Domain.Transforms;
using Poser.Application.Catalog;
using Poser.Application.Events;
using Poser.Game.Core;
using Poser.Game.Services;
using CSObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object;
using CSWeapon = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Weapon;
using CSWorld = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.World;
using Poser.Documents.Files;

namespace Poser.Game;

/// <summary>
/// One spawned prop: an id and a name for a weapon model in the game. It
/// keeps no copy of the position: every read goes to the game's model, as
/// Brio's props do. Once the prop is destroyed, reads return defaults and
/// writes do nothing.
/// </summary>
public sealed unsafe class PropHandle : IPropHandle
{
    private readonly PropSpawnService _owner;
    private nint _address;
    private string _name;

    internal PropHandle(
        PropSpawnService owner, int id, string name, nint address,
        PropModel model)
    {
        _owner = owner;
        Id = id;
        _name = name;
        _address = address;
        Model = model;
    }

    public int Id { get; }

    /// <summary>The prop's name in the list. The prop's right-click menu
    /// renames it, and the list shows the new name on its next refresh. A
    /// blank name is ignored, so a prop always has a name.
    /// </summary>
    public string Name
    {
        get => _name;
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
                _name = value.Trim();
        }
    }

    /// <summary>The model this prop was spawned from, which a scene file needs
    /// to spawn it again. It changes only through
    /// <see cref="PropSpawnService.Respawn"/>: the game sets the dyes and the
    /// animation variant when it creates the model, so changing one creates
    /// the model again.
    /// </summary>
    public PropModel Model { get; private set; }

    /// <summary>Creates this prop again from the given model, keeping its id,
    /// name, position and links.</summary>
    public bool Respawn(PropModel model, out string? detail) =>
        _owner.Respawn(this, model, out detail);

    internal void SwapModel(PropHandle staged)
    {
        (_address, staged._address) = (staged._address, _address);
        (Model, staged.Model) = (staged.Model, Model);
    }

    private Vector4 _tint = Vector4.One;

    /// <summary>The colour the whole weapon model is multiplied by, the same field an
    /// actor's weapon tint uses. Kept here so a respawn for a dye change keeps it.</summary>
    public Vector4 Tint
    {
        get => _tint;
        set
        {
            _tint = value;
            if (IsValid) Weapon->Tint = value;
        }
    }

    public nint Address => _address;

    public bool IsValid => _address != nint.Zero;

    public Vector3 Position
    {
        get => IsValid ? Weapon->Position : Vector3.Zero;
        set
        {
            if (!IsValid) return;
            Weapon->Position = value;
            Commit();
        }
    }

    public Quaternion Rotation
    {
        get => IsValid ? Weapon->Rotation : Quaternion.Identity;
        set
        {
            if (!IsValid) return;
            Weapon->Rotation = value;
            Commit();
        }
    }

    public Vector3 Scale
    {
        get => IsValid ? Weapon->Scale : Vector3.One;
        set
        {
            if (!IsValid) return;
            Weapon->Scale = value;
            Commit();
        }
    }

    /// <summary>
    /// A weapon model has no switch to hide it. As in Brio, a hidden prop is
    /// drawn fully transparent, and it counts as visible while its
    /// transparency is zero.
    /// </summary>
    public bool Visible
    {
        get => IsValid && !(Weapon->GetTransparency() > 0f);
        set
        {
            if (IsValid)
                Weapon->SetTransparency(value ? 0f : 1f);
        }
    }

    /// <summary>Position, rotation and scale as one value. Setting it tells
    /// the game about the move once instead of three times.
    /// </summary>
    public Transform Transform
    {
        get => new()
        {
            Position = Position,
            Rotation = Rotation,
            Scale = Scale,
        };
        set
        {
            if (!IsValid)
                return;
            Weapon->Position = value.Position;
            Weapon->Rotation = value.Rotation;
            Weapon->Scale = value.Scale;
            Commit();
        }
    }

    public void Destroy() => _owner.Destroy(this);

    internal void Invalidate() => _address = nint.Zero;

    private CSWeapon* Weapon => (CSWeapon*)_address;

    /// <summary>Notify the scene so the model appears at its new position.</summary>
    private void Commit()
    {
        Weapon->IsTransformChanged = true;
        Weapon->NotifyTransformChanged();
        Weapon->UpdateTransforms(false);
    }
}

/// <summary>
/// A prop is a weapon model added directly to the world, as in Brio.
/// It uses no actor slot. Poser releases the models on GPose exit or unload.
/// </summary>
public sealed unsafe class PropSpawnService : IDisposable, IPropCatalog
{
    private readonly IObjectTable _objectTable;
    private readonly IEventBus _events;
    private readonly IPluginLog _log;
    private readonly List<PropHandle> _props = new();

    private int _nextId;

    public PropSpawnService(IObjectTable objectTable, IEventBus events, IPluginLog log)
    {
        _objectTable = objectTable;
        _events = events;
        _log = log;
        _events.Subscribe<GPoseStateChangedEvent>(OnGPoseChanged);
    }

    /// <summary>The live list of props. It is the service's own list, so a
    /// caller that destroys props while going through it must use a copy.</summary>
    public IReadOnlyList<PropHandle> Props => _props;

    public int Count => _props.Count;

    private const string PropDataResource = "Poser.Game.Data.props.json";

    private IReadOnlyList<PropModel>? _catalog;

    /// <summary>The props that can be spawned, read once from the props list
    /// taken from Ktisis and built into Poser. Rows whose model id is 0 are
    /// placeholders and are left out.</summary>
    public IReadOnlyList<PropModel> Catalog => _catalog ??= LoadCatalog();

    private IReadOnlyList<PropModel> LoadCatalog()
    {
        try
        {
            using var stream = typeof(PropSpawnService).Assembly
                .GetManifestResourceStream(PropDataResource);
            if (stream == null)
            {
                _log.Warning("PropSpawnService: props.json resource missing.");
                return Array.Empty<PropModel>();
            }
            var rows = System.Text.Json.JsonSerializer.Deserialize<List<PropRow>>(stream, PoserJsonContracts.Default);
            if (rows == null)
                return Array.Empty<PropModel>();
            var catalog = new List<PropModel>(rows.Count);
            foreach (var row in rows)
            {
                if (row.Model <= 0 || row.Model > ushort.MaxValue
                    || string.IsNullOrWhiteSpace(row.Item))
                    continue;
                catalog.Add(new PropModel(
                    row.Item,
                    (ushort)row.Model,
                    (ushort)Math.Clamp(row.Submodel, 0, ushort.MaxValue),
                    (byte)Math.Clamp(row.Variant, 0, byte.MaxValue),
                    row.Description ?? string.Empty));
            }
            catalog.Sort(static (a, b) => string.Compare(
                a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return catalog;
        }
        catch (Exception ex)
        {
            _log.Error($"PropSpawnService: props.json parse failed: {ex.Message}");
            return Array.Empty<PropModel>();
        }
    }

    /// <summary>The shape of Data/props.json, copied from Ktisis's file; the
    /// drawn and sheathed columns are ignored.</summary>
    private sealed class PropRow
    {
        public string Item { get; set; } = string.Empty;
        public int Model { get; set; }
        public int Submodel { get; set; }
        public int Variant { get; set; }
        public string? Description { get; set; }
    }

    /// <summary>The default prop — Brio's apple — for callers with no model
    /// in hand.</summary>
    public PropHandle? SpawnProp() =>
        SpawnProp(new PropModel("Object", 9001, 249, 1, string.Empty));

    public PropHandle? SpawnProp(PropModel model)
    {
        var handle = Create(model, null, out _);
        if (handle is null)
            return null;
        _props.Add(handle);
        _events.Publish(new SceneBindingsChangedEvent());
        return handle;
    }

    /// <summary>Only swap the model once its placement, visibility and tint are ready.
    /// The original handle keeps its identity and links even if cleanup fails.</summary>
    internal bool Respawn(PropHandle handle, PropModel model, out string? detail)
    {
        if (!_props.Contains(handle) || !handle.IsValid)
        {
            detail = "The object is no longer alive.";
            return false;
        }
        var staged = Create(model, handle, out detail);
        if (staged is null)
            return false;

        handle.SwapModel(staged);
        if (!DestroyNative(staged))
            detail = "The model changed, but the game did not confirm removal of the previous model.";
        _events.Publish(new SceneBindingsChangedEvent());
        return true;
    }

    private PropHandle? Create(PropModel model, PropHandle? original, out string? detail)
    {
        detail = null;
        CSWeapon* weapon = null;
        try
        {
            var position = original?.Position ?? _objectTable[0]?.Position
                ?? throw new InvalidOperationException("There is no local player to place the object beside.");
            var world = CSWorld.Instance();
            if (world == null)
                throw new InvalidOperationException("There is no world to place the object in.");

            var info = new WeaponCreateInfo
            {
                WeaponModelId =
                {
                    Id = model.Model,
                    Type = model.Submodel,
                    Variant = model.Variant,
                    Stain0 = model.Stain0,
                    Stain1 = model.Stain1,
                },
                AnimationVariant = model.AnimationVariant,
            };
            weapon = CSWeapon.Create(&info);
            if (weapon == null)
                throw new InvalidOperationException("The game could not create the model.");
            weapon->Position = position;
            weapon->Rotation = original?.Rotation ?? Quaternion.Identity;
            weapon->Scale = original?.Scale ?? Vector3.One;
            world->AddChild((CSObject*)weapon);
            weapon->OnAddedToWorld();

            var handle = new PropHandle(this, original?.Id ?? ++_nextId,
                original?.Name ?? EntityNames.Next(model.Name, _props.Select(x => x.Name)), (nint)weapon, model);
            if (original is not null)
            {
                handle.Transform = original.Transform;
                handle.Visible = original.Visible;
                handle.Tint = original.Tint;
            }
            return handle;
        }
        catch (Exception ex)
        {
            detail = ex.Message;
            _log.Warning($"PropSpawnService: spawning failed: {detail}");
            if (weapon != null && !Release((nint)weapon))
                detail += " The game did not confirm removal of the unfinished model.";
            return null;
        }
    }

    public void Destroy(PropHandle? handle)
    {
        if (handle == null || !_props.Remove(handle))
            return;
        DestroyNative(handle);
        _events.Publish(new SceneBindingsChangedEvent());
    }

    public void DestroyAll()
    {
        if (_props.Count == 0)
            return;
        foreach (var handle in _props)
            DestroyNative(handle);
        _props.Clear();
        _events.Publish(new SceneBindingsChangedEvent());
    }

    private bool DestroyNative(PropHandle handle)
    {
        var address = handle.Address;
        handle.Invalidate();
        return Release(address);
    }

    private bool Release(nint address)
    {
        Diagnostics.GPoseTransitionLog.Model(_log, "prop-delete-before", address);
        try
        {
            Natives.OwnedSceneObjectLifetime.Destroy((CSObject*)address);
        }
        catch (Exception ex)
        {
            // The destructor may already have freed this address. Record it for
            // diagnostics without attempting to destroy a possible new occupant.
            _log.Error($"[GPoseLifetime] prop release unconfirmed draw=0x{address:X}: {ex.Message}");
            return false;
        }
        _log.Information($"[GPoseLifetime] prop-delete-complete draw=0x{address:X}");
        return true;
    }

    private void OnGPoseChanged(GPoseStateChangedEvent evt)
    {
        if (!evt.IsGPosing)
            DestroyAll();
    }

    public void Dispose()
    {
        _events.Unsubscribe<GPoseStateChangedEvent>(OnGPoseChanged);
        DestroyAll();
    }
}
