using System;
using Dalamud.Game;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using Poser.Domain;
using Poser.Game.Natives;

namespace Poser.Game.Animation;

internal interface IPhysicsPatchNative
{
    bool TryScanFreezeSite(ISigScanner scanner, out nint address);
    byte[] ReadRaw(nint address, int length);
    void WriteRaw(nint address, byte[] data);
    void ChangePermission(nint address, int length, MemoryProtection protection, out MemoryProtection? previous);
}

internal sealed class DalamudPhysicsPatchNative : IPhysicsPatchNative
{
    public bool TryScanFreezeSite(ISigScanner scanner, out nint address)
    {
        // The site bytes start at region 2, so both regions are checked; the
        // address handed back is region 1's.
        address = 0;
        if (!Poser.Game.Natives.NativeCode.TryFindSite(scanner,
                Poser.Game.Natives.NativeSignatures.PartialSkeleton_SetBoneModelSpace,
                PhysicsFreezePatcher.FreezeSiteOffset - PhysicsFreezePatcher.Region2Offset,
                PhysicsFreezePatcher.FreezeSiteBytes, out var site))
            return false;
        address = site + PhysicsFreezePatcher.Region2Offset;
        return true;
    }

    public byte[] ReadRaw(nint address, int length) => MemoryHelper.ReadRaw(address, length);

    public void WriteRaw(nint address, byte[] data) => MemoryHelper.WriteRaw(address, data);

    public void ChangePermission(nint address, int length, MemoryProtection protection, out MemoryProtection? previous) =>
        previous = MemoryHelper.ChangePermission(address, length, protection);
}

/// <summary>
/// The two stores must change together. Keep the last complete state until
/// both writes and both page protection changes succeed.
/// </summary>
internal sealed class PhysicsFreezePatcher : IDisposable
{
    internal const int FreezeSiteOffset = NativeFields.PartialSkeleton_SetBoneModelSpace_FreezeSite;

    internal const int Region2Offset = NativeFields.PartialSkeleton_SetBoneModelSpace_FreezeRegion2;

    // From region 2 (function+0x346): movups [rax],xmm0; movups xmm1,[r12+..];
    // region 1; and the rest of the write sequence.
    internal const string FreezeSiteBytes = "0F 11 ?? 41 0F 10 4C 24 ?? 0F 11 48 10 41 0F 10 44 24 ?? 0F 11 40 20 48 8B 46 28";

    private sealed class Region(nint address, byte[] original)
    {
        public readonly nint Address = address;
        public readonly byte[] Original = original;
        public readonly byte[] Frozen = original.Length == 4 ? [0x90, 0x90, 0x90, 0x90] : [0x90, 0x90, 0x90];
        public MemoryProtection? Protection;
        public bool Attempted;
        public byte[] Bytes(bool frozen) => frozen ? Frozen : Original;
    }

    private readonly IPluginLog _log;
    private readonly IPhysicsPatchNative _native;
    private readonly Region[] _regions = [];
    private readonly string? _unavailable;
    public bool IsFrozen { get; private set; }

    public PhysicsFreezePatcher(ISigScanner scanner, IPluginLog log)
        : this(scanner, log, new DalamudPhysicsPatchNative())
    {
    }

    internal PhysicsFreezePatcher(ISigScanner scanner, IPluginLog log, IPhysicsPatchNative native)
    {
        _log = log;
        _native = native;

        try
        {
            if (!native.TryScanFreezeSite(scanner, out var address) || address == 0)
                _unavailable = "Physics freeze is unavailable on this game version.";
            else
            {
                var first = native.ReadRaw(address, 4);
                var second = native.ReadRaw(address - Region2Offset, 3);
                if (first is [0x0F, 0x11, 0x48, 0x10] && second is [0x0F, 0x11, _])
                {
                    _regions = [new(address, first), new(address - Region2Offset, second)];
                    return;
                }
                _unavailable = "Physics freeze found unexpected instructions.";
            }
        }
        catch (Exception)
        {
            _unavailable = "Physics freeze could not read the instructions.";
        }
        _log.Warning($"PhysicsFreezePatcher: {_unavailable}");
    }

    public Outcome SetFrozen(bool frozen)
    {
        if (_unavailable != null)
            return frozen ? Outcome.Fail(_unavailable) : Outcome.Ok();
        if (Recover() is { } pending)
            return Outcome.Fail(pending);
        if (frozen == IsFrozen)
            return Outcome.Ok();

        try
        {
            foreach (var region in _regions)
                if (!Read(region).AsSpan().SequenceEqual(region.Bytes(IsFrozen)))
                    return Outcome.Fail("Another change to the physics instructions prevents this action.");

            foreach (var region in _regions)
                Write(region, frozen);
            foreach (var region in _regions)
                region.Attempted = false;
            IsFrozen = frozen;
            return Outcome.Ok();
        }
        catch (Exception ex)
        {
            var recovery = Recover();
            return Outcome.Fail($"Physics change failed ({ex.GetType().Name}). {recovery ?? "The previous state was restored."}");
        }
    }

    private byte[] Read(Region region) => _native.ReadRaw(region.Address, region.Original.Length);

    private void Write(Region region, bool frozen)
    {
        _native.ChangePermission(region.Address, region.Original.Length, MemoryProtection.ExecuteReadWrite, out region.Protection);
        region.Attempted = true;
        try { _native.WriteRaw(region.Address, region.Bytes(frozen)); }
        finally { RestoreProtection(region); }
    }

    private void RestoreProtection(Region region)
    {
        if (region.Protection is not { } previous)
            return;
        _native.ChangePermission(region.Address, region.Original.Length, previous, out _);
        region.Protection = null;
    }

    // WriteRaw can throw after changing the bytes. Recover only attempted
    // writes and leave an unfamiliar instruction untouched for a later retry.
    private string? Recover()
    {
        string? failure = null;
        for (int i = _regions.Length - 1; i >= 0; --i)
        {
            var region = _regions[i];
            try
            {
                RestoreProtection(region);
                if (!region.Attempted)
                    continue;
                var current = Read(region);
                if (current.AsSpan().SequenceEqual(region.Bytes(!IsFrozen)))
                    Write(region, IsFrozen);
                else if (!current.AsSpan().SequenceEqual(region.Bytes(IsFrozen)))
                {
                    failure = "Another tool changed the physics instructions during recovery.";
                    continue;
                }
                region.Attempted = false;
            }
            catch (Exception ex)
            {
                failure = $"Physics recovery is incomplete ({ex.GetType().Name}).";
            }
        }
        return failure;
    }

    public void Dispose()
    {
        var result = SetFrozen(false);
        if (!result.Success)
            _log.Error($"PhysicsFreezePatcher: {result.Detail}");
    }
}
