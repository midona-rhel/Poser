using System.Numerics;
using Poser.Application.Viewport;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace Poser.Game.Cameras;

/// <summary>Dolly reads once on press. Plant samples a previous copy without waiting for the GPU.</summary>
internal sealed unsafe class SceneDepth : IDisposable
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
        int stride = Stride(desc, width, height);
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
                float z = Depth(map, desc.Format, stride, x, y);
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

    private static int Stride(D3D11_TEXTURE2D_DESC desc, uint width, uint height)
    {
        if (desc.SampleDesc.Count != 1 || desc.ArraySize != 1 || desc.MipLevels != 1 ||
            width == 0 || height == 0 || width > desc.Width || height > desc.Height) return 0;
        return desc.Format switch
        {
            DXGI_FORMAT_R16_TYPELESS or DXGI_FORMAT_D16_UNORM or DXGI_FORMAT_R16_UNORM => 2,
            DXGI_FORMAT_R32_TYPELESS or DXGI_FORMAT_D32_FLOAT or DXGI_FORMAT_R32_FLOAT or
            DXGI_FORMAT_R24G8_TYPELESS or DXGI_FORMAT_D24_UNORM_S8_UINT => 4,
            DXGI_FORMAT_R32G8X24_TYPELESS or DXGI_FORMAT_D32_FLOAT_S8X24_UINT => 8,
            _ => 0,
        };
    }

    private static float Depth(D3D11_MAPPED_SUBRESOURCE map, DXGI_FORMAT format, int stride, uint x, uint y)
    {
        var pixel = (byte*)map.pData + y * map.RowPitch + x * stride;
        return format switch
        {
            DXGI_FORMAT_R16_TYPELESS or DXGI_FORMAT_D16_UNORM or DXGI_FORMAT_R16_UNORM => *(ushort*)pixel / 65535f,
            DXGI_FORMAT_R24G8_TYPELESS or DXGI_FORMAT_D24_UNORM_S8_UINT => (*(uint*)pixel & 0xFFFFFF) / 16777215f,
            _ => *(float*)pixel,
        };
    }

    private ID3D11Texture2D* _copy;
    private D3D11_TEXTURE2D_DESC _source;
    private ScreenProjection _view;
    private long _copiedAt;

    public SurfaceContact? Preview(Vector2 point, ScreenProjection view)
    {
        var manager = RenderTargetManager.Instance();
        if (manager == null || manager->DepthStencil == null) return null;
        var texture = manager->DepthStencil;
        var source = (ID3D11Texture2D*)texture->D3D11Texture2D;
        if (source == null) return null;
        uint width = texture->ActualWidth, height = texture->ActualHeight;
        D3D11_TEXTURE2D_DESC desc;
        source->GetDesc(&desc);
        int stride = Stride(desc, width, height);
        if (stride == 0 || !(point.X >= 0 && point.X < 1 && point.Y >= 0 && point.Y < 1)) return null;
        uint x = (uint)(point.X * width), y = (uint)(point.Y * height);
        if (x == 0 || x + 1 >= width || y == 0 || y + 1 >= height) return null;

        ID3D11Device* device = null;
        ID3D11DeviceContext* context = null;
        source->GetDevice(&device);
        try
        {
            device->GetImmediateContext(&context);
            if (_copy == null || desc.Width != _source.Width || desc.Height != _source.Height ||
                desc.Format != _source.Format)
            {
                Dispose();
                _source = desc;
                desc.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
                desc.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
                desc.BindFlags = desc.MiscFlags = 0;
                ID3D11Texture2D* staging = null;
                if (device->CreateTexture2D(&desc, null, &staging).FAILED) return null;
                _copy = staging;
            }

            var now = System.Environment.TickCount64;
            SurfaceContact? result = null;
            if (_copiedAt != 0 && now - _copiedAt <= 100 && _view.Center == view.Center &&
                Matrix4x4.Invert(_view.ViewProjection, out var inverse))
            {
                D3D11_MAPPED_SUBRESOURCE read;
                if (context->Map((ID3D11Resource*)_copy, 0, D3D11_MAP.D3D11_MAP_READ,
                    (uint)D3D11_MAP_FLAG.D3D11_MAP_FLAG_DO_NOT_WAIT, &read).FAILED) return null;
                var map = read;
                var format = desc.Format;
                try
                {
                    Vector3 Sample(uint u, uint v)
                    {
                        float z = Depth(map, format, stride, u, v);
                        if (!(z > 0 && z < 1)) return new(float.NaN);
                        var p = Vector4.Transform(new Vector4(2 * (u + .5f) / width - 1,
                            1 - 2 * (v + .5f) / height, z, 1), inverse);
                        return new Vector3(p.X, p.Y, p.Z) / p.W;
                    }
                    var center = Sample(x, y);
                    if (view.Project(center, out var projected) &&
                        Vector2.DistanceSquared(projected, point * view.Center * 2) <= 4)
                        result = SurfaceContact.Fit(center, Sample(x - 1, y), Sample(x + 1, y),
                            Sample(x, y - 1), Sample(x, y + 1));
                }
                finally { context->Unmap((ID3D11Resource*)_copy, 0); }
            }

            if (_copiedAt == 0 || now - _copiedAt >= 33 || _view != view)
            {
                context->CopyResource((ID3D11Resource*)_copy, (ID3D11Resource*)source);
                _view = view;
                _copiedAt = now;
            }
            return result;
        }
        finally
        {
            context->Release();
            device->Release();
        }
    }

    public void Dispose()
    {
        if (_copy != null) _copy->Release();
        _copy = null;
        _copiedAt = 0;
    }
}
