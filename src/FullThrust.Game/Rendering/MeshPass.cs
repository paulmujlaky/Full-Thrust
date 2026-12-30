using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Assets;
using FullThrust.Core.Ecs;
using FullThrust.Core.Rendering;
using FullThrust.Core.Space;
using FullThrust.Game.Flight;
using FullThrust.Game.Flight.Entry;
using FullThrust.Game.Rendering.Entry;

namespace FullThrust.Game.Rendering;

// Draws every entity with a ModelInstance using the glTF metallic-roughness materials.
public sealed class MeshPass : IRenderPass, IDepthCaster, IFrameUploader {

    private readonly DeviceEx _device;

    private readonly World _world;
    private readonly FloatingOrigin _origin;
    private readonly ModelLibrary _models;
    private readonly Camera _camera;
    private readonly HeatBuffer _heat;

    private readonly VkPipelineLayout _layout;
    private readonly VkPipeline _singleSided;
    private readonly VkPipeline _doubleSided;

    private readonly VkPipeline _depthSingleSided;
    private readonly VkPipeline _depthDoubleSided;
    private readonly VkPipeline _shadow;
    private readonly VkPipeline _cutoutDepth;
    private readonly VkPipeline _cutoutShadow;
    private readonly VkPipeline _lightShadow;
    private readonly VkPipeline _cutoutLightShadow;

    // Entity placements of this frame and the last, each in its own frame's render-local space.
    private Dictionary<Entity, float4x4> _previous = new(512);
    private Dictionary<Entity, float4x4> _current = new(512);

    private ShadowCasters? _casters;

    public unsafe MeshPass(DeviceEx device, VkRenderPass renderPass, VkRenderPass depthPass, VkRenderPass shadowPass, VkDescriptorSetLayout frameLayout, ShaderLibrary shaders, World world, FloatingOrigin origin, ModelLibrary models, HeatSkins heat, Camera camera, bool adaptive) {

        _device = device;
        _world = world;
        _origin = origin;
        _models = models;
        _camera = camera;
        _heat = new HeatBuffer(device, heat);

        _layout = device.CreatePipelineLayout([frameLayout, models.MaterialLayout, _heat.SetLayout], [

            new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit, Offset = ByteSize.Zero, Size = ByteSize.Of<MeshPush>() },

        ], null);

        var desc = new PipelineDesc {

            RenderPass = renderPass,
            Layout = _layout,
            Adaptive = adaptive,
            VertexShader = "mesh.vert",
            FragmentShader = "mesh.frag",
            VertexInput = VertexInput.For<MeshVertex>(),
            Cull = VkCullModeFlags.BackBit,
            Depth = DepthMode.Equal,

        };

        _singleSided = Pipelines.Create(device, shaders, desc);

        desc.Cull = VkCullModeFlags.None;

        _doubleSided = Pipelines.Create(device, shaders, desc);

        desc.Adaptive = false;
        desc.RenderPass = depthPass;
        desc.Depth = DepthMode.TestWrite;
        desc.Prepass = true;
        desc.FragmentShader = "velocity.frag";
        desc.Cull = VkCullModeFlags.BackBit;

        _depthSingleSided = Pipelines.Create(device, shaders, desc);

        desc.Cull = VkCullModeFlags.None;

        _depthDoubleSided = Pipelines.Create(device, shaders, desc);

        desc.FragmentShader = "mesh_cutout.frag";
        _cutoutDepth = Pipelines.Create(device, shaders, desc);

        desc.RenderPass = shadowPass;
        desc.Prepass = false;
        desc.DepthOnly = true;
        desc.VertexShader = "mesh_shadow.vert";
        desc.ShadowCaster = true;

        _cutoutShadow = Pipelines.Create(device, shaders, desc);
        desc.ClipNear = true;
        _cutoutLightShadow = Pipelines.Create(device, shaders, desc);
        desc.FragmentShader = null;
        _lightShadow = Pipelines.Create(device, shaders, desc);
        desc.ClipNear = false;
        _shadow = Pipelines.Create(device, shaders, desc);

    }

    public string Name => "Meshes";

    public RenderStage Stage => RenderStage.Opaque;

    public bool Enabled { get; set; } = true;

    public bool CastsDepth => Enabled;

    public int DrawCount { get; private set; }

    public void Upload(in FrameContext frame) => _heat.Upload(frame.FrameIndex);

    public void Record(in FrameContext frame) {

        var cmd = frame.CommandBuffer;

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, _singleSided);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, frame.FrameSet, []);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 2, _heat.Set(frame.FrameIndex), []);

        _models.ResetStats();

        DrawAll(cmd, _singleSided, _doubleSided, default, Frustum.FromMatrix(frame.View * frame.Projection), ViewDetail.ForCamera(frame), false, -1);

        DrawCount = _models.DrawCalls;

        // The prepass recorded where everything is this frame; next frame measures motion against it.
        (_previous, _current) = (_current, _previous);
        _current.Clear();

    }

    public void RecordDepth(in DepthContext context) {

        if (context.View == DepthView.Horizon) {

            return;

        }

        var cmd = context.CommandBuffer;

        var (single, both, cutout) = context.View switch {

            DepthView.Shadow => (_shadow, _shadow, _cutoutShadow),
            DepthView.Light => (_lightShadow, _lightShadow, _cutoutLightShadow),
            _ => (_depthSingleSided, _depthDoubleSided, _cutoutDepth),

        };

        cmd.BindPipeline(VkPipelineBindPoint.Graphics, single);
        cmd.BindDescriptorSet(VkPipelineBindPoint.Graphics, _layout, 0, context.FrameSet, []);

        DrawAll(cmd, single, both, cutout, context.Frustum, context.Detail, true, context.Cascade, context.Casters);

    }

    // Ripples outrun the clock that drives them.
    private const double ClothPose = 10;
    private const float ClothSwell = 1.2f;

    public void Follow(ShadowCasters casters, in GroundFrame ground) {

        _casters = casters;

        foreach (var row in _world.Query<Transform, ModelInstance>()) {

            ref readonly var transform = ref row.C1;
            ref readonly var instance = ref row.C2;

            if (Hidden(transform, instance) || instance.Shadowless || !_models.TryGetBounds(instance.Model, out var min, out var max)) {

                continue;

            }

            if (instance.Shroud is { } shroud && _models.TryGetBounds(shroud, out var low, out var high)) {

                min = float3.Min(min, low);
                max = float3.Max(max, high);

            }

            var width = instance.Width == 0 ? 1 : instance.Width;
            var size = new float3(width, 1 + instance.Stretch, width);
            var cloth = ClothSkin.IsCloth(instance.Skin);
            var center = SpaceMath.ToDouble((min + max) * 0.5f * size);
            var radius = ((max - min) * size).Length() * 0.5f * (cloth ? ClothSwell : 1);

            // Squeezed towards its origin, it may leave the ball around its full shape.
            radius += (float)center.Length() * instance.Squeeze.W;

            var pose = instance.Stretch + instance.Width + instance.Squeeze.W + (cloth ? ClothPose * ClothSkin.Ripple(instance.Skin) : 0);

            casters.Meet(row.Entity, ground.Point(transform.Position + transform.Rotation * center), ground.Turn(transform.Rotation), radius, pose, HashCode.Combine(instance.Model, instance.Shroud));

        }

    }

    private bool Hidden(in Transform transform, in ModelInstance instance) => instance.DetailRange > 0 && (transform.Position - _camera.Position).LengthSquared() > instance.DetailRange * instance.DetailRange;

    private static float4x4 Squeezed(float4 squeeze) {

        if (squeeze.W == 0) {

            return float4x4.Identity;

        }

        var (x, y, z, less) = (squeeze.X, squeeze.Y, squeeze.Z, squeeze.W);

        return new float4x4(
            1 - less * x * x, -less * x * y, -less * x * z, 0,
            -less * y * x, 1 - less * y * y, -less * y * z, 0,
            -less * z * x, -less * z * y, 1 - less * z * z, 0,
            0, 0, 0, 1);

    }

    public bool ShadesLight(in Frustum frustum) {

        foreach (var row in _world.Query<Transform, ModelInstance>()) {

            ref readonly var transform = ref row.C1;
            var entity = float4x4.CreateFromQuaternion(SpaceMath.ToFloat(transform.Rotation)) * float4x4.CreateTranslation(_origin.ToLocal(transform.Position));

            if (_models.InView(row.C2.Model, entity, frustum) || row.C2.Shroud is { } shroud && _models.InView(shroud, entity, frustum)) {

                return true;

            }

        }

        return false;

    }

    private void DrawAll(CommandBuffer cmd, VkPipeline single, VkPipeline both, VkPipeline cutout, in Frustum frustum, in ViewDetail view, bool depthOnly, int cascade, DepthCasters casters = DepthCasters.All) {

        foreach (var row in _world.Query<Transform, ModelInstance>()) {

            ref readonly var transform = ref row.C1;

            if (Hidden(transform, row.C2) || row.C2.Shadowless && depthOnly && cascade >= 0 || casters != DepthCasters.All && !_casters!.Draws(row.Entity, cascade, casters == DepthCasters.Moving)) {

                continue;

            }

            // Drawn out, a coarse level's error would be drawn out with it.
            var detail = row.C2.Stretch == 0 && row.C2.Width == 0 ? view : default;
            var width = row.C2.Width == 0 ? 1 : row.C2.Width;
            var rotation = float4x4.CreateScale(new float3(width, 1 + row.C2.Stretch, width)) * float4x4.CreateFromQuaternion(SpaceMath.ToFloat(transform.Rotation));
            var entity = rotation * Squeezed(row.C2.Squeeze) * float4x4.CreateTranslation(_origin.ToLocal(transform.Position));

            if (!_previous.TryGetValue(row.Entity, out var before)) {

                before = entity;

            }

            if (depthOnly && cascade < 0) {

                _current[row.Entity] = entity;

            }

            _models.Draw(cmd, _layout, single, both, cutout, row.C2.Model, row.C2.Skin, entity, before, frustum, detail, depthOnly, cascade);

            if (row.C2.Shroud is { } shroud) {

                _models.Draw(cmd, _layout, single, both, cutout, shroud, row.C2.Skin, entity, before, frustum, detail, depthOnly, cascade);

            }

        }

    }

    public void Dispose() {

        _device.DestroyPipeline(_singleSided, null);
        _device.DestroyPipeline(_doubleSided, null);
        _device.DestroyPipeline(_depthSingleSided, null);
        _device.DestroyPipeline(_depthDoubleSided, null);
        _device.DestroyPipeline(_shadow, null);
        _device.DestroyPipeline(_cutoutDepth, null);
        _device.DestroyPipeline(_cutoutShadow, null);
        _device.DestroyPipeline(_lightShadow, null);
        _device.DestroyPipeline(_cutoutLightShadow, null);
        _device.DestroyPipelineLayout(_layout, null);
        _heat.Dispose();

    }

}
