using Brutal.Numerics;
using Brutal.VulkanApi;
using FullThrust.Core.Rendering;

namespace FullThrust.Game.Rendering;

// Frame order; Prepare, After* and PostProcess run outside any render pass.
public enum RenderStage {

    // Shadow maps, lookup tables and other work the scene samples.
    Prepare,

    // Depth-only prepass into the HDR depth buffer.
    Depth,

    // Reads scene depth, e.g. ambient occlusion.
    AfterDepth,

    // HDR colour cleared, and the terrain the prepass found shaded into it.
    Ground,

    // HDR colour with the prepass depth.
    Opaque,

    // The sea's own surface over the opaque scene, outside any shared render pass: it reads the scene it covers.
    Water,

    // Reads opaque colour and depth, e.g. volumetrics.
    AfterOpaque,

    // HDR colour over read-only depth.
    Transparent,

    // HDR to HDR effects before tonemapping.
    PostProcess,

    // Swapchain.
    Post,
    Overlay,

}

public static class RenderStages {

    public static bool IsOutsideRenderPass(RenderStage stage) {

        return stage is RenderStage.Prepare or RenderStage.AfterDepth or RenderStage.Water or RenderStage.AfterOpaque or RenderStage.PostProcess;

    }

}

public readonly struct FrameContext {

    public readonly CommandBuffer CommandBuffer;

    public readonly int FrameIndex;

    // The scene's resolution; Post and Overlay draw at OutputExtent.
    public readonly VkExtent2D Extent;

    public readonly VkExtent2D OutputExtent;

    public readonly float4x4 View;
    public readonly float4x4 Projection;

    // Set 0 for any pipeline built against FrameResources.SetLayout.
    public readonly VkDescriptorSet FrameSet;

    public FrameContext(CommandBuffer commandBuffer, int frameIndex, VkExtent2D extent, VkExtent2D outputExtent, float4x4 view, float4x4 projection, VkDescriptorSet frameSet) {

        CommandBuffer = commandBuffer;
        FrameIndex = frameIndex;
        Extent = extent;
        OutputExtent = outputExtent;
        View = view;
        Projection = projection;
        FrameSet = frameSet;

    }

}

public interface IRenderPass : IDisposable {

    string Name { get; }

    RenderStage Stage { get; }

    bool Enabled { get; set; }

    void Record(in FrameContext frame);

}

// Passes that keep resolution-dependent resources hear about swapchain and HDR target rebuilds.
public interface IResizeListener {

    void OnResize(VkExtent2D extent);

}

// Passes that copy data to the GPU each frame; called before any render pass begins, where transfers are not allowed.
public interface IFrameUploader {

    void Upload(in FrameContext frame);

}

public enum DepthView {

    Camera,
    Shadow,

    // The planet-scale shadow map; only terrain is large enough to matter in it.
    Horizon,

    // One face of the cube around a point light; only meshes cast into it.
    Light,

}

// Which casters a depth pass draws: a kept shadow map takes those that stand still, then those that move over them.
public enum DepthCasters {

    All,
    Still,
    Moving,

}

// What a kept shadow map goes by: a number that changes with what stands in it, and the metres its plants have swayed so far.
public readonly record struct DepthState(ulong Stamp, double Swayed) {

    // Spreads a key's bits, so that sums of them tell sets apart whatever their order.
    public static ulong Mix(ulong key) {

        key = (key ^ (key >> 30)) * 0xBF58476D1CE4E5B9ul;
        key = (key ^ (key >> 27)) * 0x94D049BB133111EBul;

        return key ^ (key >> 31);

    }

}

public readonly struct DepthContext {

    public readonly CommandBuffer CommandBuffer;

    public readonly VkDescriptorSet FrameSet;

    public readonly DepthView View;

    // Index of the shadow matrix to project with, or -1 for the camera.
    public readonly int Cascade;

    public readonly Frustum Frustum;
    public readonly ViewDetail Detail;
    public readonly DepthCasters Casters;

    public DepthContext(CommandBuffer commandBuffer, VkDescriptorSet frameSet, DepthView view, int cascade, in Frustum frustum, in ViewDetail detail, DepthCasters casters = DepthCasters.All) {

        CommandBuffer = commandBuffer;
        FrameSet = frameSet;
        View = view;
        Cascade = cascade;
        Frustum = frustum;
        Detail = detail;
        Casters = casters;

    }

}

// Geometry that writes depth for the camera prepass and the sun's shadow cascades.
public interface IDepthCaster {

    bool CastsDepth { get; }

    void RecordDepth(in DepthContext context);

    // Whether anything this draws could land in a point light's map, so empty ones need no pass.
    bool ShadesLight(in Frustum frustum) => false;

    // The state of the ground and plants it drew in the last frame.
    DepthState State(in Frustum frustum) => default;

    // Reports the objects it draws, before this frame's shadow maps are laid out.
    void Follow(ShadowCasters casters, in GroundFrame ground) {

    }

}

// Moves the projection a fraction of a pixel each frame so temporal accumulation sees every part of a pixel.
public interface IProjectionJitter {

    // Offset in pixels within [-0.5, 0.5]; zero turns jitter off.
    float2 Offset(long frame);

}

// Passes that publish settings or results to every shader through the frame uniforms; called even when disabled.
public interface IFrameUniformsWriter {

    void Fill(ref FrameUniforms uniforms, bool enabled);

}
