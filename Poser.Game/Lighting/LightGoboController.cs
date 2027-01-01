using System;
using Poser.Domain;
using System.Runtime.CompilerServices;
using System.Text;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Poser.Application.Presentation;

namespace Poser.Game.Lighting;

/// <summary>Loads projected textures and releases the game's texture reference on replacement.</summary>
internal sealed unsafe class LightGoboController
{
    /// <summary>Assigns a resource path as the light's projected texture.</summary>
    private readonly delegate* unmanaged<GameLight*, uint*, byte*, byte> _setLightTexture;

    /// <summary>Classifies a resource path into its resource category, which
    /// the texture assignment takes as its second argument.</summary>
    private readonly delegate* unmanaged<uint*, byte*, uint*> _classifyPath;

    public LightGoboController(ISigScanner sigScanner, IPluginLog log)
    {
        var textureAddress = LightingService.TryScan(
            sigScanner,
            log,
            "light set-texture",
            Poser.Game.Natives.NativeSignatures.Light_LoadProjectedTexture);
        var classifyAddress = LightingService.TryScan(
            sigScanner,
            log,
            "resource-path classify",
            Poser.Game.Natives.NativeSignatures.ResourceCategory_FromPath);
        if (textureAddress is { } texture && classifyAddress is { } classify)
        {
            _setLightTexture =
                (delegate* unmanaged<GameLight*, uint*, byte*, byte>)texture;
            _classifyPath = (delegate* unmanaged<uint*, byte*, uint*>)classify;
        }
    }

    public Outcome ApplyGoboPath(Light light, string path)
    {
        if (!LightProperties.SupportsGobo(light.Kind))
            return new(false, "Only spot and area lights can project textures.");
        var previous = light.GoboPath;
        if (previous == path)
            return Outcome.Ok();
        if (_setLightTexture == null || _classifyPath == null)
            return new(false, "Projected textures are unavailable.");
        if (SetTexture(light, path))
            return Outcome.Ok();
        if (previous == null || !SetTexture(light, previous))
        {
            ClearGoboNative(light);
            if (previous != null)
                return new(false, "The game refused both the new texture and the previous one.");
        }
        return new(false, $"The game refused the gobo '{path}'.");
    }

    [SkipLocalsInit]
    private bool SetTexture(Light light, string path)
    {
        // The game's texture call does nothing while the light already has a
        // texture, so the old one is taken off first.
        ClearGoboNative(light);
        var native = light.NativePtr;

        var byteCount = Encoding.UTF8.GetByteCount(path);
        Span<byte> buffer = byteCount > 511
            ? (Span<byte>)new byte[byteCount + 1]
            : stackalloc byte[512];
        Encoding.UTF8.GetBytes(path.AsSpan(), buffer);
        buffer[byteCount] = 0;

        byte result;
        fixed (byte* pathPtr = buffer)
        {
            var category = 0xFFFFFFFFu;
            _classifyPath(&category, pathPtr);
            result = _setLightTexture(native, &category, pathPtr);
        }
        native->UpdateRender();
        native->Update();
        if (result == 0)
            return false;
        light.SetGoboPath(path);
        return true;
    }

    public static void ClearGoboNative(Light light)
    {
        var native = light.NativePtr;
        if (native != null)
        {
            if (native->ProjectedCubemapTexture != null)
            {
                native->ProjectedCubemapTexture->DecRef();
                native->ProjectedCubemapTexture = null;
            }
            if (native->LightRenderObject != null)
                native->LightRenderObject->Texture = null;
        }
        light.SetGoboPath(null);
    }

    /// <summary>Records the texture a world light already projects, so the
    /// light that replaces it shows the same gobo. The texture doesn't have to
    /// be one of Poser's gobos.</summary>
    public static void AdoptGobo(Light light)
    {
        if (light.NativePtr->ProjectedCubemapTexture == null || !LightProperties.SupportsGobo(light.Kind))
            return;
        var path = light.NativePtr->ProjectedCubemapTexture->FileName.ToString();
        if (!string.IsNullOrEmpty(path))
            light.SetGoboPath(path);
    }
}
