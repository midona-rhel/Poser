using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using Poser.Application.Viewport;
using Poser.Game.WorldObjects;
using Poser.Game.Services;

namespace Poser.Game.Lighting;

/// <summary>
/// The list of world lights: every light the game has made and not yet freed.
/// Poser's own lights and the GPose camera lights can be on it too; the light
/// service leaves those out when it offers lights to take over. Each light gets a generation number when it is listed, so a new
/// light the game makes at the address of a freed one is never mistaken for
/// the light that was taken over. A hook on the light constructor adds lights,
/// a hook on the light destructor removes them, and a walk of the scene finds
/// the lights that were made before the hooks.
/// </summary>
internal sealed unsafe class WorldLightCapture : IDisposable
{
    // Every light the game makes passes through its constructor.
    private const string LightCtorSignature =
        Poser.Game.Natives.NativeSignatures.Light_ctor;

    private delegate GameLight* LightCtorDelegate(GameLight* light);
    private delegate nint LightDtorDelegate(GameLight* light, bool free);

    private readonly IFramework _framework;
    private readonly IPluginLog _log;
    private readonly IGameInteropProvider _hooks;
    private readonly IWorldGraphReader _worldGraph;
    private readonly Func<bool> _disposed;

    private readonly Hook<LightCtorDelegate>? _lightCtorHook;
    private Hook<LightDtorDelegate>? _lightDtorHook;
    private nint _destructorAddress;

    /// <summary>The listed lights. The game can make and free lights on other
    /// threads than the frame update, so every use takes the lock.</summary>
    private readonly Dictionary<nint, long> _worldLightGenerations = new();
    private long _nextWorldLightGeneration;
    private readonly object _worldGate = new();

    /// <summary>True once the scene has been walked for lights in this GPose
    /// session, so an empty list doesn't cause a walk every frame.</summary>
    private bool _worldLightsSeeded;

    public WorldLightCapture(
        ISigScanner sigScanner,
        IFramework framework,
        IPluginLog log,
        IGameInteropProvider hooks,
        IWorldGraphReader worldGraph,
        Func<bool> disposed)
    {
        _framework = framework;
        _log = log;
        _hooks = hooks;
        _worldGraph = worldGraph;
        _disposed = disposed;

        var ctorAddress = LightingService.TryScan(sigScanner, log, "Light.ctor", LightCtorSignature);
        if (ctorAddress is not { } ctor)
            return;
        // The field is set before the hook is turned on, because the detour
        // reads it and the game can make a light at any moment. A hook that
        // won't turn on is removed again.
        try
        {
            _lightCtorHook = _hooks.HookFromAddress<LightCtorDelegate>(ctor, LightCtorDetour);
            _lightCtorHook.Enable();
        }
        catch (Exception ex)
        {
            _lightCtorHook?.Dispose();
            _lightCtorHook = null;
            _log.Warning($"LightingService: could not hook Light.ctor, world lights can't be taken over: {ex.Message}");
        }
    }

    public bool HasConstructorHook => _lightCtorHook != null;

    /// <summary>Without the destructor hook a freed light would stay listed,
    /// so nothing is listed at all.</summary>
    public bool HasDestructorHook => _lightDtorHook != null;

    /// <summary>The next listing walks the scene again.</summary>
    public void Unseed() => _worldLightsSeeded = false;

    /// <summary>Takes a light that isn't a world light, such as one Poser
    /// made or a GPose camera light, off the list.</summary>
    public void Forget(nint handle)
    {
        lock (_worldGate) _worldLightGenerations.Remove(handle);
    }

    private GameLight* Current(nint address, long generation) =>
        _worldLightGenerations.TryGetValue(address, out var current) && current == generation
            ? (GameLight*)address : null;

    public BorrowedLightState? Capture(WorldLightCandidate candidate)
    {
        lock (_worldGate)
        {
            var source = Current(candidate.Handle, candidate.Generation);
            return source == null || source->LightRenderObject == null ? null : new BorrowedLightState(source);
        }
    }

    public bool Suppress(Light light)
    {
        lock (_worldGate)
        {
            var source = Current(light.WorldAddress, light.WorldGeneration);
            if (source == null) return false;
            light.WorldState?.Suppress(source);
            return true;
        }
    }

    public void Restore(Light light)
    {
        lock (_worldGate)
            light.WorldState?.Restore(Current(light.WorldAddress, light.WorldGeneration));
    }

    private GameLight* LightCtorDetour(GameLight* light)
    {
        var result = _lightCtorHook!.Original(light);
        if (_disposed())
            return result;

        // A light is only listed while the destructor hook runs, because only
        // then is it taken off the list when the game frees it. Lights made
        // before that hook existed are found by walking the scene again.
        if (_lightDtorHook != null)
        {
            lock (_worldGate)
            {
                _worldLightGenerations[(nint)light] = ++_nextWorldLightGeneration;
            }
        }

        // The destructor can't be found by a signature; its address is read
        // from the first light's function table. The hook is made on the next
        // frame instead of inside this detour.
        if (_destructorAddress == nint.Zero && light->VirtualTable != null)
        {
            _destructorAddress = (nint)light->VirtualTable->Destructor;
            var address = _destructorAddress;
            _framework.RunOnTick(() => HookDestructor(address));
        }
        return result;
    }

    private void HookDestructor(nint address)
    {
        if (_disposed() || _lightDtorHook != null)
            return;
        // Set before it is turned on, as with the constructor hook above.
        try
        {
            _lightDtorHook = _hooks.HookFromAddress<LightDtorDelegate>(address, LightDtorDetour);
            _lightDtorHook.Enable();
        }
        catch (Exception ex)
        {
            _lightDtorHook?.Dispose();
            _lightDtorHook = null;
            _log.Warning($"LightingService: could not hook the light destructor, world lights can't be taken over: {ex.Message}");
            return;
        }
        // Lights made before this point were never listed; the next listing
        // walks the scene for them.
        _worldLightsSeeded = false;
    }

    private nint LightDtorDetour(GameLight* light, bool free)
    {
        // A light Poser took over is given back on the next frame, when the
        // light service sees that it is no longer on this list.
        Forget((nint)light);
        return _lightDtorHook!.Original(light, free);
    }

    /// <summary>
    /// Lists the lights in the scene that were made before the destructor
    /// hook existed.
    /// </summary>
    public void SeedWorldLights()
    {
        if (_disposed() || !_framework.IsInFrameworkUpdateThread)
            return;
        if (!_worldGraph.IsAvailable)
            return;

        _worldLightsSeeded = true;
        // Install the hook before collecting handles. A light used to find the
        // destructor can disappear while the hook is being enabled.
        if (_lightDtorHook == null && _destructorAddress == nint.Zero)
        {
            foreach (var handle in _worldGraph.EnumerateLights())
            {
                var native = (GameLight*)handle;
                if (native->VirtualTable == null)
                    continue;
                _destructorAddress = (nint)native->VirtualTable->Destructor;
                HookDestructor(_destructorAddress);
                break;
            }
            _worldLightsSeeded = true;
        }
        if (_lightDtorHook == null) return;

        lock (_worldGate)
        {
            foreach (var handle in _worldGraph.EnumerateLights())
                if (!_worldLightGenerations.ContainsKey(handle))
                    _worldLightGenerations.Add(handle, ++_nextWorldLightGeneration);
        }
    }

    /// <summary>The world picker orders these lights by distance from the camera.</summary>
    public IReadOnlyList<WorldLightCandidate> Candidates(Func<nint, bool> isListed)
    {
        // Walks the scene when Poser was loaded while already in GPose, which
        // sends no "GPose started" event, and after the destructor hook was made.
        if (!_worldLightsSeeded)
            SeedWorldLights();
        if (_lightDtorHook == null)
            return Array.Empty<WorldLightCandidate>();

        var candidates = new List<WorldLightCandidate>();
        lock (_worldGate)
        {
            foreach (var (handle, generation) in _worldLightGenerations)
            {
                if (isListed(handle)) continue;
                var native = (GameLight*)handle;
                if (native->LightRenderObject == null) continue;
                Vector3 position = native->Transform.Position;
                candidates.Add(new(handle, position, generation));
            }
        }

        return candidates;
    }

    public void Dispose()
    {
        _lightDtorHook?.Dispose();
        _lightCtorHook?.Dispose();
    }
}
