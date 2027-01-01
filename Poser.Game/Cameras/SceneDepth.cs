using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace Poser.Game.Cameras;

/// <summary>Reads the surface under a normalized viewport point at the start of a Dolly edit.</summary>
internal static unsafe class SceneDepth
{
    public static float? Read(Vector2 point)
    {
        var targets = RenderTargetManager.Instance();
        var cameras = CameraManager.Instance();
        if (targets == null || cameras == null) return null;
        var texture = targets->DepthStencil;
        var camera = cameras->GetActiveCamera();
        if (texture == null || camera == null || texture->D3D11Texture2D == null) return null;
        var render = camera->CameraBase.SceneCamera.RenderCamera;
        if (render == null) return null;
        return ReadSurface((ID3D11Texture2D*)texture->D3D11Texture2D, texture->ActualWidth, texture->ActualHeight,
            point, render->ProjectionMatrix);
    }

    internal static float? ReadSurface(ID3D11Texture2D* source, uint width, uint height, Vector2 point, Matrix4x4 projection)
    {
        if (!(point.X >= 0 && point.X < 1 && point.Y >= 0 && point.Y < 1)) return null;
        if (!Matrix4x4.Invert(projection, out var inverse)) return null;
        D3D11_TEXTURE2D_DESC desc;
        source->GetDesc(&desc);
        if (desc.SampleDesc.Count != 1 || desc.ArraySize != 1 || desc.MipLevels != 1 ||
            width == 0 || height == 0 ||
            width > desc.Width || height > desc.Height) return null;

        int stride = desc.Format switch
        {
            DXGI_FORMAT_R16_TYPELESS or DXGI_FORMAT_D16_UNORM or DXGI_FORMAT_R16_UNORM => 2,
            DXGI_FORMAT_R32_TYPELESS or DXGI_FORMAT_D32_FLOAT or DXGI_FORMAT_R32_FLOAT or
            DXGI_FORMAT_R24G8_TYPELESS or DXGI_FORMAT_D24_UNORM_S8_UINT => 4,
            DXGI_FORMAT_R32G8X24_TYPELESS or DXGI_FORMAT_D32_FLOAT_S8X24_UINT => 8,
            _ => 0,
        };
        if (stride == 0) return null;
        uint x = (uint)(width * point.X);
        uint y = (uint)(height * point.Y);
        if (x >= desc.Width || y >= desc.Height) return null;
        ID3D11Device* device = null;
        ID3D11DeviceContext* context = null;
        ID3D11Texture2D* staging = null;
        source->GetDevice(&device);
        try
        {
            // D3D11 requires a whole subresource copy for a depth stencil.
            desc.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
            desc.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
            desc.BindFlags = desc.MiscFlags = 0;
            if (device->CreateTexture2D(&desc, null, &staging).FAILED) return null;
            device->GetImmediateContext(&context);
            context->CopyResource((ID3D11Resource*)staging, (ID3D11Resource*)source);
            D3D11_MAPPED_SUBRESOURCE map;
            if (context->Map((ID3D11Resource*)staging, 0, D3D11_MAP.D3D11_MAP_READ, 0, &map).FAILED) return null;
            try
            {
                var pixel = (byte*)map.pData + y * map.RowPitch + x * stride;
                float z = desc.Format switch
                {
                    DXGI_FORMAT_R16_TYPELESS or DXGI_FORMAT_D16_UNORM or DXGI_FORMAT_R16_UNORM => *(ushort*)pixel / 65535f,
                    DXGI_FORMAT_R24G8_TYPELESS or DXGI_FORMAT_D24_UNORM_S8_UINT => (*(uint*)pixel & 0xFFFFFF) / 16777215f,
                    _ => *(float*)pixel,
                };
                if (!(z > 0 && z < 1)) return null;
                // The native projection accounts for reversed depth and the camera's clip planes.
                var view = Vector4.Transform(new Vector4(2 * point.X - 1, 1 - 2 * point.Y, z, 1), inverse);
                float distance = MathF.Abs(view.Z / view.W);
                return float.IsFinite(distance) && distance > 0 ? distance : null;
            }
            finally { context->Unmap((ID3D11Resource*)staging, 0); }
        }
        finally
        {
            if (staging != null) staging->Release();
            if (context != null) context->Release();
            device->Release();
        }
    }
}
