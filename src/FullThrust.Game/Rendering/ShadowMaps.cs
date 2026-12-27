using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Rendering.Lighting;

namespace FullThrust.Game.Rendering;

// Sun cascades bounded by spheres and texel-snapped, so edges hold still as the camera turns and moves.
public sealed class ShadowMaps : IRenderPass, IFrameUniformsWriter, ILightingUniformsWriter {

    public const int MaxCascades = 4;

    // The horizon map follows the cascades in the shadow matrices.
    public const int HorizonIndex = MaxCascades;

    public const int HorizonResolution = 4096;

    public const VkFormat Format = VkFormat.D32SFloat;

    private readonly DeviceEx _device;

    private readonly ImageEx _horizonImage;
    private readonly ImageViewEx _horizonView;
    private readonly VkFramebuffer _horizonFramebuffer;

    // Draws over part of the horizon map and keeps the rest.
    private readonly VkRenderPass _patchPass;

    private float4x4 _horizonViewProjection;
    private float _horizonTexel;
    private bool _horizonValid;
    private bool _horizonCleared;
    private int _horizonPatch;

    private readonly ImageEx _image;
    private readonly ImageViewEx _arrayView;
    private readonly ImageViewEx[] _layerViews = new ImageViewEx[MaxCascades];
    private readonly VkFramebuffer[] _framebuffers = new VkFramebuffer[MaxCascades];

    private readonly List<IDepthCaster> _casters = [];

    private readonly float4x4[] _viewProjection = new float4x4[MaxCascades];
    private readonly float[] _splits = new float[MaxCascades];
    private readonly float[] _texel = new float[MaxCascades];

    // Depth a map holds from an earlier frame, moved along with the ground since.
    private struct CachedMap {

        public bool Valid;

        public float3 Center;

        public float Radius;

        public float3 Light;

    }

    private readonly CachedMap[] _cached = new CachedMap[MaxCascades + 1];
    private readonly bool[] _render = new bool[MaxCascades + 1];

    private float3 _anchor;
    private float3 _previousAnchor;
    private bool _previousCast;
    private long _frame;
    private float _lightAngularRadius;

    public unsafe ShadowMaps(DeviceEx device, int resolution) {

        _device = device;

        Resolution = resolution;

        _image = device.CreateImage(new ImageEx.CreateInfo {

            Name = "ShadowMaps",
            ImageType = VkImageType._2D,
            ImageFormat = Format,
            ImageExtent = new VkExtent3D { Width = resolution, Height = resolution, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = MaxCascades,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.DepthStencilAttachmentBit | VkImageUsageFlags.SampledBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _arrayView = _image.CreateImageView(VkImageViewType._2DArray, _image.GetFullRange(VkImageAspectFlags.DepthBit), null);

        RenderPass = RenderPasses.Create(device, null, new AttachmentDesc {

            Format = Format,
            Load = VkAttachmentLoadOp.Clear,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.Undefined,
            Subpass = VkImageLayout.DepthStencilAttachmentOptimal,
            Final = VkImageLayout.ShaderReadOnlyOptimal,

        });

        _patchPass = RenderPasses.Create(device, null, new AttachmentDesc {

            Format = Format,
            Load = VkAttachmentLoadOp.Load,
            Store = VkAttachmentStoreOp.Store,
            Initial = VkImageLayout.ShaderReadOnlyOptimal,
            Subpass = VkImageLayout.DepthStencilAttachmentOptimal,
            Final = VkImageLayout.ShaderReadOnlyOptimal,

        });

        for (var i = 0; i < MaxCascades; i++) {

            _layerViews[i] = _image.CreateImageView(VkImageViewType._2D, new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.DepthBit, LevelCount = 1, BaseArrayLayer = i, LayerCount = 1 }, null);

            var view = _layerViews[i].VkImageView;

            _framebuffers[i] = device.CreateFramebuffer(new VkFramebufferCreateInfo {

                RenderPass = RenderPass,
                AttachmentCount = 1,
                Attachments = &view,
                Width = resolution,
                Height = resolution,
                Layers = 1,

            }, null);

        }

        _horizonImage = device.CreateImage(new ImageEx.CreateInfo {

            Name = "HorizonShadowMap",
            ImageType = VkImageType._2D,
            ImageFormat = Format,
            ImageExtent = new VkExtent3D { Width = HorizonResolution, Height = HorizonResolution, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = 1,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = VkImageUsageFlags.DepthStencilAttachmentBit | VkImageUsageFlags.SampledBit,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

        _horizonView = _horizonImage.CreateImageView(VkImageViewType._2D, _horizonImage.GetFullRange(VkImageAspectFlags.DepthBit), null);

        var horizonView = _horizonView.VkImageView;

        _horizonFramebuffer = device.CreateFramebuffer(new VkFramebufferCreateInfo {

            RenderPass = RenderPass,
            AttachmentCount = 1,
            Attachments = &horizonView,
            Width = HorizonResolution,
            Height = HorizonResolution,
            Layers = 1,

        }, null);

        // Reverse-Z: a receiver is lit when it is at least as near the sun as the stored caster. The black border reads as lit.
        Sampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToBorder,
            AddressModeV = VkSamplerAddressMode.ClampToBorder,
            AddressModeW = VkSamplerAddressMode.ClampToBorder,
            BorderColor = VkBorderColor.FloatTransparentBlack,
            CompareEnable = true,
            CompareOp = VkCompareOp.GreaterOrEqual,

        }, null);

        DepthSampler = device.CreateSampler(new VkSamplerCreateInfo {

            MagFilter = VkFilter.Nearest,
            MinFilter = VkFilter.Nearest,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToBorder,
            AddressModeV = VkSamplerAddressMode.ClampToBorder,
            AddressModeW = VkSamplerAddressMode.ClampToBorder,
            BorderColor = VkBorderColor.FloatTransparentBlack,

        }, null);

    }

    public string Name => "Shadow maps";

    public RenderStage Stage => RenderStage.Prepare;

    public bool Enabled { get; set; } = true;

    // Off still clears the maps each frame, so their layout stays valid for the shaders that sample them.
    public bool CastShadows { get; set; } = true;

    public int Resolution { get; }

    // Depth only; compatible with HdrTarget.DepthPass.
    public VkRenderPass RenderPass { get; }

    public VkImageView View => _arrayView.VkImageView;

    public VkSampler Sampler { get; }

    // Raw depth for the blocker search of soft shadows.
    public VkSampler DepthSampler { get; }

    public VkImageView HorizonView => _horizonView.VkImageView;

    // Terrain shadows from the last cascade out to the horizon, and across the whole lit face from orbit.
    public bool HorizonShadows { get; set; } = true;

    // Changes when the ground under the horizon map does; the map drawn before finer ground streamed in shades crater floors that ground had bridged.
    public ulong GroundStamp { get; set; }

    // Frames a redraw for changed ground waits after the last.
    private const int GroundPeriod = 20;

    private ulong _drawnStamp;
    private long _drawnFrame;

    // Smallest half-width the horizon map covers, which sets its finest texel.
    public float HorizonMinimumRadius { get; set; } = 24000.0f;

    public int Cascades { get; set; } = MaxCascades;

    public float MaxDistance { get; set; } = 4000.0f;

    // Blend of logarithmic (1) and uniform (0) split spacing.
    public float SplitLambda { get; set; } = 0.92f;

    public float NormalOffset { get; set; } = 1.5f;

    public float FilterRadius { get; set; } = 1.0f;

    public float ConstantBias { get; set; } = 1.0f;

    public float SlopeBias { get; set; } = 1.5f;

    // Penumbrae that widen with the distance from the caster, by the key light's angular size.
    public bool SoftShadows { get; set; } = true;

    // Screen-space rays towards the light for shadows finer than a cascade texel: reach in metres per metre of distance, and steps (0 off).
    public float ContactShadowReach { get; set; } = 0.02f;

    public int ContactShadowSteps { get; set; } = 12;

    public bool ShowCascades { get; set; }

    // Cascades from this one on are drawn every other frame in turn and kept in between.
    public int FirstCachedCascade { get; set; } = 2;

    // A kept map is drawn this much wider than its slice, so it still covers the slice after the camera has moved a little.
    public float CacheMargin { get; set; } = 0.08f;

    public int CachedCascadePeriod { get; set; } = 2;

    // Patches along each side of the horizon map, one of which is redrawn every few frames: all at once they made one frame in eight late.
    private const int HorizonPatches = 4;

    public int HorizonPeriod { get; set; } = 3;

    public int DrawCount { get; private set; }

    // Casters moving over the ground, which a kept map would leave behind: centre, radius and metres moved this frame.
    public List<(float3 Center, float Radius, float Moved)> Movers { get; } = [];

    private float3? FindMover(float3 eye, float3 back, float start, float end, float texel) {

        foreach (var (center, radius, moved) in Movers) {

            var depth = float3.Dot(eye - center, back);

            if (moved > texel * 0.25f && depth + radius > start && depth - radius < end) {

                return center;

            }

        }

        return null;

    }

    public void AddCaster(IDepthCaster caster) => _casters.Add(caster);

    public float Split(int cascade) => _splits[cascade];

    // This frame's projection for a cascade, valid once the frame uniforms are written.
    public float4x4 ViewProjection(int cascade) => _viewProjection[cascade];

    // Whether a cascade, or the horizon map at HorizonIndex, is drawn this frame rather than kept.
    public bool Renders(int index) => _render[index];

    // Cascades drawn this frame; none while shadows are off.
    public int ActiveCascades => Enabled && CastShadows ? Math.Clamp(Cascades, 1, MaxCascades) : 0;

    // Fits one map to the part of the nearest body the camera can see: its whole face from afar, the ground out to the horizon when low.
    private void UpdateHorizon(float3 eye, float4 body, float3 light) {

        _horizonValid = HorizonShadows && CastShadows && body.W > 0;

        if (!_horizonValid) {

            _cached[HorizonIndex].Valid = false;
            _render[HorizonIndex] = false;

            return;

        }

        var toCamera = -new float3(body.X, body.Y, body.Z);
        var distance = MathF.Max(toCamera.Length(), body.W + 1);
        var up = toCamera / toCamera.Length();

        // The visible cap ends where sight lines graze the sphere; its rim circle bounds it.
        var cosine = body.W / distance;
        var sine = MathF.Sqrt(MathF.Max(1 - cosine * cosine, 0));
        var need = MathF.Max(body.W * sine * 1.05f, HorizonMinimumRadius);

        // Whole steps of radius keep the texel size, and so the shadow edges, still while the camera climbs.
        var radius = MathF.Pow(2, MathF.Ceiling(MathF.Log2(need * (1 + CacheMargin)) * 8) / 8);

        var center = eye + new float3(body.X, body.Y, body.Z) + up * (body.W * cosine);

        if (GroundStamp != _drawnStamp && _frame - _drawnFrame >= GroundPeriod) {

            _cached[HorizonIndex].Valid = false;

        }

        _horizonViewProjection = Place(HorizonIndex, center, need, radius, light, HorizonResolution, int.MaxValue, _anchor);
        _horizonTexel = 2 * _cached[HorizonIndex].Radius / HorizonResolution;

        if (_render[HorizonIndex]) {

            _drawnStamp = GroundStamp;
            _drawnFrame = _frame;

        }

    }

    private static (float3 X, float3 Y, float3 Z) LightBasis(float3 light) {

        var z = float3.Normalize(light);
        var up = MathF.Abs(z.Y) < 0.99f ? float3.UnitY : float3.UnitX;
        var x = float3.Normalize(float3.Cross(up, z));

        return (x, float3.Cross(z, x), z);

    }

    // Snaps a map centre to whole texels counted from an anchor on the ground or a moving vessel, so the grid moves with it rather than sliding across it.
    private static float3 Snap(float3 center, float3 anchor, float texel, float3 light) {

        var (lightX, lightY, lightZ) = LightBasis(light);
        var ax = float3.Dot(anchor, lightX);
        var ay = float3.Dot(anchor, lightY);
        var x = MathF.Floor((float3.Dot(center, lightX) - ax) / texel) * texel + ax;
        var y = MathF.Floor((float3.Dot(center, lightY) - ay) / texel) * texel + ay;

        return lightX * x + lightY * y + lightZ * float3.Dot(center, lightZ);

    }

    // Keeps a map's depth unless it is due, the light or its size has changed, or its square no longer holds the sphere of radius need.
    private float4x4 Place(int index, float3 center, float need, float radius, float3 light, int resolution, int period, float3 anchor) {

        ref var map = ref _cached[index];

        var due = (_frame + index) % period == 0;
        var same = map.Valid && float3.Cross(map.Light, light).Length() < 8e-4f && MathF.Abs(map.Radius - radius) <= radius * 1e-3f;
        var covered = (center - map.Center).Length() <= map.Radius - need;

        _render[index] = due || !same || !covered;

        if (_render[index]) {

            map = new CachedMap { Center = Snap(center, anchor, 2 * radius / resolution, light), Radius = radius, Light = light };

        }

        var (_, lightY, lightZ) = LightBasis(map.Light);
        var lightView = float4x4.CreateLookTo(map.Center + lightZ * map.Radius, -lightZ, lightY);

        return lightView * OrthographicReverseZ(map.Radius, 2 * map.Radius);

    }

    // The anchor is relative to the camera.
    public void Update(in float4x4 view, in float4x4 projection, float3 sunDirection, float lightAngularRadius, float4 nearestBody, float3 anchor) {

        _lightAngularRadius = lightAngularRadius;
        _frame++;

        float4x4.Invert(view, out var inverseView);

        var eye = new float3(inverseView.W.X, inverseView.W.Y, inverseView.W.Z);

        _anchor = eye + anchor;

        // Kept maps ride along with the ground; a jump of many kilometres means the anchor itself was re-picked.
        var shift = _anchor - _previousAnchor;
        var continuous = shift.Length() < 10000 && CastShadows == _previousCast;

        _previousAnchor = _anchor;
        _previousCast = CastShadows;

        for (var i = 0; i < _cached.Length; i++) {

            _cached[i].Valid &= continuous;
            _cached[i].Center += shift;

        }

        var back = new float3(inverseView.Z.X, inverseView.Z.Y, inverseView.Z.Z);

        var tanX = 1.0f / projection.X.X;
        var tanY = 1.0f / MathF.Abs(projection.Y.Y);
        var near = Math.Max(projection.W.Z, 0.05f);

        var k2 = 1.0f + tanX * tanX + tanY * tanY;

        UpdateHorizon(eye, nearestBody, sunDirection);

        var count = Math.Clamp(Cascades, 1, MaxCascades);
        var start = near;

        for (var i = 0; i < count; i++) {

            var t = (i + 1) / (float)count;
            var logarithmic = near * MathF.Pow(MaxDistance / near, t);
            var uniform = near + (MaxDistance - near) * t;
            var end = SplitLambda * logarithmic + (1 - SplitLambda) * uniform;

            // Smallest sphere around the frustum slice; it depends only on the split distances and field of view.
            var centerDistance = k2 * (start + end) * 0.5f;
            float radius;

            if (centerDistance >= end) {

                centerDistance = end;
                radius = end * MathF.Sqrt(k2 - 1);

            } else {

                radius = MathF.Sqrt((end - centerDistance) * (end - centerDistance) + end * end * (k2 - 1));

            }

            var kept = i >= FirstCachedCascade;
            var size = kept ? radius * (1 + CacheMargin) : radius;

            var mover = FindMover(eye, back, start, end, 2 * size / Resolution);
            var period = kept && mover is null ? CachedCascadePeriod : 1;

            _viewProjection[i] = Place(i, eye - back * centerDistance, radius, size, sunDirection, Resolution, period, mover ?? _anchor);
            _splits[i] = end;
            _texel[i] = 2 * _cached[i].Radius / Resolution;

            start = end;

        }

        for (var i = count; i < MaxCascades; i++) {

            _viewProjection[i] = _viewProjection[count - 1];
            _splits[i] = _splits[count - 1];
            _texel[i] = _texel[count - 1];
            _render[i] = false;

        }

    }

    public void Fill(ref FrameUniforms uniforms, bool enabled) {

        for (var i = 0; i < MaxCascades; i++) {

            uniforms.ShadowViewProjection[i] = _viewProjection[i];

        }

        uniforms.ShadowSplits = new float4(_splits[0], _splits[1], _splits[2], _splits[3]);
        uniforms.ShadowTexel = new float4(_texel[0], _texel[1], _texel[2], _texel[3]);
        uniforms.ShadowParams = new float4(CastShadows ? Math.Clamp(Cascades, 1, MaxCascades) : 0, NormalOffset, FilterRadius, ShowCascades ? 1 : 0);

        uniforms.ShadowViewProjection[HorizonIndex] = _horizonViewProjection;
        uniforms.HorizonShadow = new float4(_horizonTexel, _horizonValid ? 1 : 0, 1.0f / HorizonResolution, 0);

    }

    public void Fill(ref LightingUniforms uniforms, bool enabled) {

        var cast = enabled && CastShadows;

        uniforms.ShadowFilter = new float4(cast && SoftShadows ? 1 : 0, MathF.Tan(_lightAngularRadius), ContactShadowReach, cast ? ContactShadowSteps : 0);

    }

    // Depth 1 at the sun-facing side of the box, 0 at the far side.
    private static float4x4 OrthographicReverseZ(float halfSize, float depth) {

        float4x4 result;

        result.X = new float4(1 / halfSize, 0, 0, 0);
        result.Y = new float4(0, 1 / halfSize, 0, 0);
        result.Z = new float4(0, 0, 1 / depth, 0);
        result.W = new float4(0, 0, 1, 1);

        return result;

    }

    public unsafe void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;
        var count = Math.Clamp(Cascades, 1, MaxCascades);
        var clear = new VkClearValue { DepthStencil = new VkClearDepthStencilValue { Depth = 0.0f } };

        DrawCount = 0;

        for (var i = 0; i < count; i++) {

            if (!_render[i]) {

                continue;

            }

            _cached[i].Valid = true;

            cmd.BeginRenderPass(new VkRenderPassBeginInfo {

                RenderPass = RenderPass,
                Framebuffer = _framebuffers[i],
                RenderArea = new VkRect2D(new VkExtent2D { Width = Resolution, Height = Resolution }),
                ClearValueCount = 1,
                ClearValues = &clear,

            }, VkSubpassContents.Inline);

            cmd.SetViewport(0, [new VkViewport { X = 0, Y = 0, Width = Resolution, Height = Resolution, MinDepth = 0, MaxDepth = 1 }]);
            cmd.SetScissor(0, [new VkRect2D(new VkExtent2D { Width = Resolution, Height = Resolution })]);

            // Reverse-Z: pushing casters away from the sun lowers their depth.
            cmd.SetDepthBias(-ConstantBias, 0.0f, -SlopeBias);

            var context = new DepthContext(cmd, frame.FrameSet, DepthView.Shadow, i, Frustum.FromMatrix(_viewProjection[i], includeNear: false), ViewDetail.ForTexel(_texel[i]));

            foreach (var caster in _casters) {

                if (CastShadows && caster.CastsDepth) {

                    caster.RecordDepth(context);
                    DrawCount++;

                }

            }

            cmd.EndRenderPass();

        }

        // Cleared once while unused, so its layout stays valid for the shaders that bind it.
        var whole = _horizonValid && _render[HorizonIndex];
        var patch = _horizonValid && !whole && _frame % HorizonPeriod == 0;

        if (!whole && !patch && (_horizonValid || _horizonCleared)) {

            return;

        }

        _horizonCleared = !_horizonValid;
        _cached[HorizonIndex].Valid = _horizonValid;

        var area = new VkRect2D(new VkExtent2D { Width = HorizonResolution, Height = HorizonResolution });
        var seen = _horizonViewProjection;

        if (patch) {

            const int Size = HorizonResolution / HorizonPatches;

            var x = _horizonPatch % HorizonPatches;
            var y = _horizonPatch / HorizonPatches;

            _horizonPatch = (_horizonPatch + 1) % (HorizonPatches * HorizonPatches);

            area = new VkRect2D { Offset = new VkOffset2D { X = x * Size, Y = y * Size }, Extent = new VkExtent2D { Width = Size, Height = Size } };
            seen = _horizonViewProjection * float4x4.CreateScale(new float3(HorizonPatches, HorizonPatches, 1)) * float4x4.CreateTranslation(new float3(HorizonPatches - 1 - 2 * x, HorizonPatches - 1 - 2 * y, 0));

        }

        cmd.BeginRenderPass(new VkRenderPassBeginInfo {

            RenderPass = patch ? _patchPass : RenderPass,
            Framebuffer = _horizonFramebuffer,
            RenderArea = area,
            ClearValueCount = 1,
            ClearValues = &clear,

        }, VkSubpassContents.Inline);

        if (_horizonValid) {

            cmd.SetViewport(0, [new VkViewport { X = 0, Y = 0, Width = HorizonResolution, Height = HorizonResolution, MinDepth = 0, MaxDepth = 1 }]);
            cmd.SetScissor(0, [area]);
            cmd.SetDepthBias(-ConstantBias, 0.0f, -SlopeBias);

            var context = new DepthContext(cmd, frame.FrameSet, DepthView.Horizon, HorizonIndex, Frustum.FromMatrix(seen, includeNear: false), ViewDetail.ForTexel(_horizonTexel));

            foreach (var caster in _casters) {

                if (caster.CastsDepth) {

                    caster.RecordDepth(context);
                    DrawCount++;

                }

            }

        }

        cmd.EndRenderPass();

    }

    public void Dispose() {

        _device.DestroySampler(Sampler, null);
        _device.DestroySampler(DepthSampler, null);

        for (var i = 0; i < MaxCascades; i++) {

            _device.DestroyFramebuffer(_framebuffers[i], null);
            _layerViews[i].Dispose();

        }

        _device.DestroyFramebuffer(_horizonFramebuffer, null);
        _horizonView.Dispose();
        _horizonImage.Dispose();

        _device.DestroyRenderPass(RenderPass, null);
        _device.DestroyRenderPass(_patchPass, null);
        _arrayView.Dispose();
        _image.Dispose();

    }

}
