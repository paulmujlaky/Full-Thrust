using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Core.Rendering;
using FullThrust.Core.Space;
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

    // What stands still in the maps, and what lies under the movers drawn over them, by layer.
    private readonly ShadowCache _cache;
    private readonly ShadowCasters _followed = new();
    private readonly ImageEx _underImage;
    private readonly bool[] _underReady = new bool[MaxCascades];
    private readonly ShadowRect[] _covered = new ShadowRect[MaxCascades];

    private bool _recorded;

    private float3 _anchor;
    private float3 _previousAnchor;
    private bool _previousCast;
    private long _frame;
    private float _lightAngularRadius;

    public unsafe ShadowMaps(DeviceEx device, int resolution) {

        _device = device;

        Resolution = resolution;

        _cache = new ShadowCache(resolution);

        const VkImageUsageFlags Copied = VkImageUsageFlags.TransferSrcBit | VkImageUsageFlags.TransferDstBit;

        _image = CreateLayers(device, "ShadowMaps", resolution, VkImageUsageFlags.DepthStencilAttachmentBit | VkImageUsageFlags.SampledBit | Copied);
        _underImage = CreateLayers(device, "ShadowMapsUnderMovers", resolution, Copied);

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

    private static ImageEx CreateLayers(DeviceEx device, string name, int resolution, VkImageUsageFlags usage) {

        return device.CreateImage(new ImageEx.CreateInfo {

            Name = name,
            ImageType = VkImageType._2D,
            ImageFormat = Format,
            ImageExtent = new VkExtent3D { Width = resolution, Height = resolution, Depth = 1 },
            ImageMipLevels = 1,
            ImageArrayLayers = MaxCascades,
            ImageSamples = VkSampleCountFlags._1Bit,
            ImageTiling = VkImageTiling.Optimal,
            ImageUsage = usage,
            AllocRequiredProperties = VkMemoryPropertyFlags.DeviceLocalBit,

        });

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

    // Past these, plants cast as impostors, which stand still: see Shaders/scatter_cull.comp.
    private const int SwayingCascades = 2;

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

    // Draws a cascade again only once something in it has changed, and what moves over what stands still; off draws them as often as FirstCachedCascade and CachedCascadePeriod say.
    public bool KeepStill { get; set; } = true;

    // A kept map is drawn this much wider than its slice, so it still covers the slice after the camera has moved a little.
    public float CacheMargin { get; set; } = 0.08f;

    // The same for the cascades before FirstCachedCascade, whose fine texels show it first.
    public float NearCacheMargin { get; set; } = 0.04f;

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

    // Whether the ground and plants of a cascade, or the horizon map at HorizonIndex, are drawn this frame rather than kept.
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

    // Share of a cascade over which it blends into the next. Mirrors CascadeShadow in Shaders/common.glsl.
    private const float SplitBlend = 0.1f;

    private struct CascadeSlice {

        public float Start;
        public float End;

        // The nearest depth the map has to cover.
        public float First;

        // Sphere around the slice: its centre's depth and its radius.
        public float Center;
        public float Radius;

    }

    // Hears what the last frame drew into the kept maps, and what moves in this one.
    private void BeginCache(bool keep, in GroundFrame ground, float3 light) {

        // A frame laid out but never recorded left the maps short of what was decided.
        if (!keep || !_recorded) {

            _cache.Reset();

        }

        _recorded = false;

        if (!keep) {

            return;

        }

        Span<DepthState> states = stackalloc DepthState[MaxCascades];

        for (var i = 0; i < MaxCascades; i++) {

            states[i] = _cache.Kept(i) ? StateOf(Frustum.FromMatrix(_viewProjection[i], includeNear: false)) : default;

        }

        if (ground.Body != _cache.Ground.Body) {

            _followed.Clear();

        }

        _cache.Begin(ground, SpaceMath.ToDouble(light), Math.Clamp(Cascades, 1, MaxCascades));
        _followed.Begin();

        foreach (var caster in _casters) {

            if (caster.CastsDepth) {

                caster.Follow(_followed, ground);

            }

        }

        for (var i = 0; i < _cache.Count; i++) {

            _cache.Observe(i, states[i].Stamp, i < SwayingCascades ? states[i].Swayed : 0);

        }

    }

    private DepthState StateOf(in Frustum frustum) {

        var stamp = 0ul;
        var swayed = 0.0;

        for (var c = 0; c < _casters.Count; c++) {

            if (_casters[c].CastsDepth) {

                var state = _casters[c].State(frustum);

                stamp += state.Stamp + DepthState.Mix((ulong)c + 1);
                swayed += state.Swayed;

            }

        }

        return new DepthState(stamp, swayed);

    }

    private void PlanCache(in float4x4 inverseView, float tanX, float tanY, ReadOnlySpan<CascadeSlice> slices) {

        var ground = _cache.Ground;
        var right = ground.Direction(new double3(inverseView.X.X, inverseView.X.Y, inverseView.X.Z));
        var up = ground.Direction(new double3(inverseView.Y.X, inverseView.Y.Y, inverseView.Y.Z));
        var back = ground.Direction(new double3(inverseView.Z.X, inverseView.Z.Y, inverseView.Z.Z));

        for (var i = 0; i < slices.Length; i++) {

            var kept = i >= FirstCachedCascade;

            _cache.Plan(i, new ShadowSlice(right, up, back, tanX, tanY, slices[i].First, slices[i].End), slices[i].Radius, kept ? CacheMargin : NearCacheMargin, kept ? CachedCascadePeriod : 1);

        }

        _followed.Judge(_cache);
        _cache.Settle();
        _followed.Commit(_cache);

    }

    // A kept map's matrix from this frame's render-local space, which turns and shifts against the ground it stands on.
    private float4x4 Project(int index, in GroundFrame ground, float3 eye) {

        var (right, up, light) = _cache.Axes(index);
        var offset = ground.Eye - _cache.Center(index);
        var scale = 1 / _cache.Radius(index);

        var x = Row(right, scale, 0, offset, eye, ground);
        var y = Row(up, scale, 0, offset, eye, ground);
        var z = Row(light, scale / 2, 0.5, offset, eye, ground);

        float4x4 result;

        result.X = new float4(x.X, y.X, z.X, 0);
        result.Y = new float4(x.Y, y.Y, z.Y, 0);
        result.Z = new float4(x.Z, y.Z, z.Z, 0);
        result.W = new float4(x.W, y.W, z.W, 1);

        return result;

    }

    // One clip coordinate: the way along an axis of the map, scaled and shifted.
    private static float4 Row(double3 axis, double scale, double shift, double3 offset, float3 eye, in GroundFrame ground) {

        var way = ground.Rotation * axis;
        var from = double3.Dot(offset, axis) - double3.Dot(SpaceMath.ToDouble(eye), way);

        return new float4(SpaceMath.ToFloat(way * scale), (float)(from * scale + shift));

    }

    // The anchor is relative to the camera.
    public void Update(in float4x4 view, in float4x4 projection, float3 sunDirection, float lightAngularRadius, float4 nearestBody, float3 anchor, in GroundFrame ground) {

        var keep = KeepStill && CastShadows && Enabled;

        // Reads the maps of the last frame, so it comes before anything of this one.
        BeginCache(keep, ground, sunDirection);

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
        var seen = near;

        Span<CascadeSlice> slices = stackalloc CascadeSlice[MaxCascades];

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

            // The blend reads a cascade a little before its own split; nearer than the sphere's near side it never covered.
            slices[i] = new CascadeSlice { Start = start, End = end, First = MathF.Max(seen, 2 * centerDistance / k2 - end), Center = centerDistance, Radius = radius };

            _splits[i] = end;

            seen = end - (end - (i == 0 ? 0 : start)) * SplitBlend;
            start = end;

        }

        if (keep) {

            PlanCache(inverseView, tanX, tanY, slices[..count]);

        }

        for (var i = 0; i < count; i++) {

            ref readonly var slice = ref slices[i];

            if (keep && _cache.Action(i) != ShadowAction.Live) {

                // Drawn afresh once it is no longer kept.
                _cached[i].Valid = false;
                _render[i] = _cache.Action(i) == ShadowAction.Whole;
                _viewProjection[i] = Project(i, ground, eye);
                _texel[i] = (float)_cache.Texel(i);

                continue;

            }

            var kept = i >= FirstCachedCascade;
            var size = kept ? slice.Radius * (1 + CacheMargin) : slice.Radius;

            var mover = FindMover(eye, back, slice.Start, slice.End, 2 * size / Resolution);
            var period = kept && mover is null ? CachedCascadePeriod : 1;

            _viewProjection[i] = Place(i, eye - back * slice.Center, slice.Radius, size, sunDirection, Resolution, period, mover ?? _anchor);
            _texel[i] = 2 * _cached[i].Radius / Resolution;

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
        _recorded = true;

        for (var i = 0; i < count; i++) {

            var kept = _cache.Kept(i);

            if (_render[i]) {

                _cached[i].Valid = !kept;

                Draw(frame, i, RenderPass, new VkRect2D(new VkExtent2D { Width = Resolution, Height = Resolution }), kept ? DepthCasters.Still : DepthCasters.All);

            }

            if (!kept || _cache.Action(i) == ShadowAction.Keep) {

                continue;

            }

            var rect = _followed.Rect(i);

            Exchange(cmd, i, _render[i] ? default : _covered[i], rect);

            _covered[i] = rect;

            if (!rect.IsEmpty) {

                Draw(frame, i, _patchPass, new VkRect2D { Offset = new VkOffset2D { X = rect.X, Y = rect.Y }, Extent = new VkExtent2D { Width = rect.Width, Height = rect.Height } }, DepthCasters.Moving);

            }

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

    private unsafe void Draw(in FrameContext frame, int index, VkRenderPass pass, VkRect2D area, DepthCasters casters) {

        var cmd = frame.CommandBuffer;
        var clear = new VkClearValue { DepthStencil = new VkClearDepthStencilValue { Depth = 0.0f } };

        cmd.BeginRenderPass(new VkRenderPassBeginInfo {

            RenderPass = pass,
            Framebuffer = _framebuffers[index],
            RenderArea = area,
            ClearValueCount = 1,
            ClearValues = &clear,

        }, VkSubpassContents.Inline);

        cmd.SetViewport(0, [new VkViewport { X = 0, Y = 0, Width = Resolution, Height = Resolution, MinDepth = 0, MaxDepth = 1 }]);
        cmd.SetScissor(0, [area]);

        // Reverse-Z: pushing casters away from the sun lowers their depth.
        cmd.SetDepthBias(-ConstantBias, 0.0f, -SlopeBias);

        var context = new DepthContext(cmd, frame.FrameSet, DepthView.Shadow, index, Frustum.FromMatrix(_viewProjection[index], includeNear: false), ViewDetail.ForTexel(_texel[index]), casters);

        foreach (var caster in _casters) {

            if (CastShadows && caster.CastsDepth) {

                caster.RecordDepth(context);
                DrawCount++;

            }

        }

        cmd.EndRenderPass();

    }

    private const VkPipelineStageFlags MapStages = VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.EarlyFragmentTestsBit | VkPipelineStageFlags.LateFragmentTestsBit;
    private const VkAccessFlags MapAccess = VkAccessFlags.ShaderReadBit | VkAccessFlags.DepthStencilAttachmentReadBit | VkAccessFlags.DepthStencilAttachmentWriteBit;

    // Takes last time's movers off a map by putting back what lay under them, then sets aside what lies under this frame's.
    private void Exchange(CommandBuffer cmd, int layer, ShadowRect back, ShadowRect aside) {

        if (back.IsEmpty && aside.IsEmpty) {

            return;

        }

        var layout = VkImageLayout.ShaderReadOnlyOptimal;
        var stages = MapStages;
        var written = VkAccessFlags.DepthStencilAttachmentWriteBit;

        if (!back.IsEmpty) {

            Transition(cmd, _image, layer, layout, VkImageLayout.TransferDstOptimal, stages, VkPipelineStageFlags.TransferBit, written, VkAccessFlags.TransferWriteBit);
            Copy(cmd, _underImage, _image, layer, back);

            (layout, stages, written) = (VkImageLayout.TransferDstOptimal, VkPipelineStageFlags.TransferBit, VkAccessFlags.TransferWriteBit);

        }

        if (!aside.IsEmpty) {

            Transition(cmd, _image, layer, layout, VkImageLayout.TransferSrcOptimal, stages, VkPipelineStageFlags.TransferBit, written, VkAccessFlags.TransferReadBit);

            // Between copies the set-aside layer rests ready to be read back.
            Transition(cmd, _underImage, layer, _underReady[layer] ? VkImageLayout.TransferSrcOptimal : VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.None, VkAccessFlags.TransferWriteBit);
            Copy(cmd, _image, _underImage, layer, aside);
            Transition(cmd, _underImage, layer, VkImageLayout.TransferDstOptimal, VkImageLayout.TransferSrcOptimal, VkPipelineStageFlags.TransferBit, VkPipelineStageFlags.TransferBit, VkAccessFlags.TransferWriteBit, VkAccessFlags.TransferReadBit);

            _underReady[layer] = true;

            (layout, stages, written) = (VkImageLayout.TransferSrcOptimal, VkPipelineStageFlags.TransferBit, VkAccessFlags.None);

        }

        Transition(cmd, _image, layer, layout, VkImageLayout.ShaderReadOnlyOptimal, stages, MapStages, written, MapAccess);

    }

    private static void Copy(CommandBuffer cmd, ImageEx source, ImageEx target, int layer, ShadowRect rect) {

        var part = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.DepthBit, BaseArrayLayer = layer, LayerCount = 1 };
        var corner = new VkOffset3D { X = rect.X, Y = rect.Y };

        cmd.CopyImage(source.VkImage, VkImageLayout.TransferSrcOptimal, target.VkImage, VkImageLayout.TransferDstOptimal, [

            new VkImageCopy {

                SrcSubresource = part,
                SrcOffset = corner,
                DstSubresource = part,
                DstOffset = corner,
                Extent = new VkExtent3D { Width = rect.Width, Height = rect.Height, Depth = 1 },

            },

        ]);

    }

    private static void Transition(CommandBuffer cmd, ImageEx image, int layer, VkImageLayout from, VkImageLayout to, VkPipelineStageFlags before, VkPipelineStageFlags after, VkAccessFlags written, VkAccessFlags next) {

        cmd.PipelineBarrier(before, after, VkDependencyFlags.None, [], [], [

            new VkImageMemoryBarrier {

                SrcAccessMask = written,
                DstAccessMask = next,
                OldLayout = from,
                NewLayout = to,
                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                Image = image.VkImage,
                SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.DepthBit, LevelCount = 1, BaseArrayLayer = layer, LayerCount = 1 },

            },

        ]);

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
        _underImage.Dispose();

    }

}
