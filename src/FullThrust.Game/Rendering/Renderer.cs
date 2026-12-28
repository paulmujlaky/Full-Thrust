using System.Diagnostics;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using FullThrust.Game.Rendering.Lighting;

namespace FullThrust.Game.Rendering;

public sealed class Renderer : IDisposable {

    public const int FramesInFlight = 2;

    public const float MinimumRenderScale = 0.25f;

    private const int ShadowResolution = 2048;

    private readonly VulkanContext _context;

    private readonly List<IRenderPass> _passes = [];

    private readonly VkCommandPool _commandPool;
    private readonly CommandBuffer[] _commandBuffers = new CommandBuffer[FramesInFlight];

    private readonly VkFence[] _inFlight = new VkFence[FramesInFlight];
    private readonly VkSemaphore[] _imageAvailable = new VkSemaphore[FramesInFlight];

    // One per swapchain image: presentation may still hold the semaphore of an earlier frame.
    private VkSemaphore[] _renderFinished = [];

    private int _frame;

    // Swapchain image submitted last frame and not yet presented, or -1.
    private int _pendingImage = -1;

    private bool _recreateRequested;
    private bool _vsync;

    private float4x4 _previousViewProjection;
    private float2 _previousJitter;
    private bool _hasPrevious;

    public Renderer(VulkanContext context, int2 framebufferSize, bool vsync, SceneLighting lighting, float renderScale, bool adaptiveShading) {

        _context = context;
        _vsync = vsync;

        Lighting = lighting;

        var device = context.Device;

        Swapchain = new Swapchain(context, framebufferSize, vsync);
        RenderScale = Math.Clamp(renderScale, MinimumRenderScale, 1.0f);
        Hdr = new HdrTarget(device, Scaled(Swapchain.Extent), Swapchain.Extent, adaptiveShading ? context.ShadingRateTexel : 0);
        Frames = new FrameResources(device);
        Shadows = new ShadowMaps(device, ShadowResolution);
        Prepass = new DepthPrepass();

        Frames.WriteImage(GlobalBindings.ShadowMap, Shadows.View, Shadows.Sampler);
        Frames.WriteImage(GlobalBindings.HorizonShadowMap, Shadows.HorizonView, Shadows.Sampler);

        LightShadows = new LightShadowMaps(device, Shadows.RenderPass);
        Frames.WriteImage(GlobalBindings.LightShadowMap, LightShadows.View, Shadows.Sampler);
        Frames.WriteImage(GlobalBindings.ShadowDepth, Shadows.View, Shadows.DepthSampler);

        AddPass(Shadows);
        AddPass(LightShadows);
        AddPass(Prepass);
        Capture = new FrameCapture(context);
        Profiler = new GpuProfiler(context);

        _commandPool = device.CreateCommandPool(new VkCommandPoolCreateInfo {

            QueueFamilyIndex = context.GraphicsFamily,
            Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit,

        }, null);

        device.AllocateCommandBuffers(new VkCommandBufferAllocateInfo {

            CommandPool = _commandPool,
            Level = VkCommandBufferLevel.Primary,

        }, _commandBuffers);

        for (var i = 0; i < FramesInFlight; i++) {

            _inFlight[i] = device.CreateFence(new VkFenceCreateInfo { Flags = VkFenceCreateFlags.SignaledBit }, null);
            _imageAvailable[i] = device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);

        }

        CreateRenderFinishedSemaphores();

    }

    public Swapchain Swapchain { get; }

    // Share of the output's width and height the scene renders at; temporal anti-aliasing upscales the rest.
    public float RenderScale { get; private set; }

    public HdrTarget Hdr { get; }

    // Whether opaque surfaces may share one shaded sample between neighbouring pixels where last frame was smooth.
    public bool AdaptiveShading => Hdr.RateTexel > 0;

    public FrameResources Frames { get; }

    public ShadowMaps Shadows { get; }

    public LightShadowMaps LightShadows { get; }

    public DepthPrepass Prepass { get; }

    public SceneLighting Lighting { get; }

    public FrameCapture Capture { get; }

    public GpuProfiler Profiler { get; }

    // Opaque and Transparent passes are built against this; Post and Overlay passes against Swapchain.RenderPass.
    public VkRenderPass SceneRenderPass => Hdr.OpaquePass;

    // The camera prepass: depth and screen-space velocity.
    public VkRenderPass DepthRenderPass => Hdr.DepthPass;

    // Depth-only pipelines for the sun's cascades.
    public VkRenderPass ShadowRenderPass => Shadows.RenderPass;

    public IProjectionJitter? Jitter { get; set; }

    // Linear radiance before exposure; space is close to black.
    public float4 ClearColor { get; set; } = new(0, 0, 0, 1);

    public IReadOnlyList<IRenderPass> Passes => _passes;

    public long FramesRendered { get; private set; }

    // Shaders see the frame count wrapped here, a multiple of every dither cycle and exact in a float.
    private const int FrameIndexWrap = 1024;

    // Milliseconds the last frame spent blocked on the GPU: its fence and image acquire, and presentation.
    public double WaitMs { get; private set; }

    public double PresentMs { get; private set; }

    public long SwapchainRecreations { get; private set; }

    public double Seconds { get; set; }

    // Seconds at the last frame, for the step animations take between frames.
    private double _previousSeconds = double.NaN;

    public bool VSync {

        get => _vsync;

        set {

            if (_vsync == value) {

                return;

            }

            _vsync = value;
            _recreateRequested = true;

        }

    }

    // Passes run in stage order, then in the order they were added.
    public void AddPass(IRenderPass pass) {

        var index = _passes.Count;

        while (index > 0 && _passes[index - 1].Stage > pass.Stage) {

            index--;

        }

        _passes.Insert(index, pass);

    }

    public void RequestRecreate() => _recreateRequested = true;

    // Waits for the GPU and builds the scene's images anew, so not for every frame.
    public void Rescale(float scale) {

        RenderScale = Math.Clamp(scale, MinimumRenderScale, 1.0f);

        _context.Device.WaitIdle();

        ResizeScene();

    }

    private void ResizeScene() {

        var output = Swapchain.Extent;

        Hdr.Resize(Scaled(output), output);

        for (var i = 0; i < _passes.Count; i++) {

            if (_passes[i] is IResizeListener listener) {

                listener.OnResize(Hdr.Extent);

            }

        }

    }

    // One pass alone on black, for before there is a scene to draw.
    public void Paint(int2 framebufferSize, IRenderPass pass) {

        if (!Acquire(framebufferSize, out var imageIndex)) {

            return;

        }

        var cmd = _commandBuffers[_frame];

        cmd.Reset(VkCommandBufferResetFlags.None);
        cmd.Begin(new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit });

        BeginRenderPass(cmd, Swapchain.RenderPass, Swapchain.Framebuffer(imageIndex), Swapchain.Extent, [new VkClearValue { Color = new VkClearColorValue { Float32 = new float4(0, 0, 0, 1) } }]);

        cmd.SetViewport(0, [new VkViewport { X = 0, Y = 0, Width = Swapchain.Extent.Width, Height = Swapchain.Extent.Height, MinDepth = 0, MaxDepth = 1 }]);
        cmd.SetScissor(0, [new VkRect2D(Swapchain.Extent)]);
        pass.Record(new FrameContext(cmd, _frame, Hdr.Extent, Swapchain.Extent, default, default, Frames.Set(_frame)));

        cmd.EndRenderPass();
        cmd.End();

        Submit(cmd, imageIndex);

        // Nothing follows for a while, so it has to go out now.
        PresentPending();

    }

    // Waits for the next image to draw to.
    private bool Acquire(int2 framebufferSize, out int imageIndex) {

        imageIndex = -1;

        if (framebufferSize.X <= 0 || framebufferSize.Y <= 0) {

            return false;

        }

        var device = _context.Device;

        if (_recreateRequested && !Recreate(framebufferSize)) {

            return false;

        }

        var fence = _inFlight[_frame];
        var waitStart = Stopwatch.GetTimestamp();

        device.WaitForFences([fence], true, -1);

        try {

            var acquire = device.AcquireNextImageKHR(Swapchain.Handle, -1, _imageAvailable[_frame], default, out imageIndex);

            if (acquire == VkResult.SuboptimalKHR) {

                _recreateRequested = true;

            }

        } catch (VkResultError e) when (e.Result == VkResult.ErrorOutOfDateKHR) {

            Recreate(framebufferSize);

            return false;

        }

        WaitMs = Stopwatch.GetElapsedTime(waitStart).TotalMilliseconds;

        device.ResetFences([fence]);

        return true;

    }

    private void Submit(CommandBuffer cmd, int imageIndex) {

        // Presenting can block until its frame has finished on the GPU, so the last frame goes out only now, once this one is recorded and ready to follow it.
        PresentPending();

        _context.GraphicsQueue.Submit([_imageAvailable[_frame]], [VkPipelineStageFlags.ColorAttachmentOutputBit], [cmd], [_renderFinished[imageIndex]], _inFlight[_frame]);

        _pendingImage = imageIndex;
        _frame = (_frame + 1) % FramesInFlight;

    }

    public bool Render(int2 framebufferSize, float4x4 view, float4x4 projection) {

        if (!Acquire(framebufferSize, out var imageIndex)) {

            return false;

        }

        Profiler.Collect(_frame);

        var unjittered = view * projection;
        var offset = Jitter?.Offset(FramesRendered) ?? default;
        var jitter = new float2(2 * offset.X / Hdr.Extent.Width, 2 * offset.Y / Hdr.Extent.Height);

        // Clip x and y move by the jitter times w, which shifts every pixel by the same fraction.
        projection.Z.X += jitter.X * projection.Z.W;
        projection.Z.Y += jitter.Y * projection.Z.W;

        if (!_hasPrevious) {

            _previousViewProjection = unjittered;
            _previousJitter = jitter;
            _hasPrevious = true;

        }

        WriteFrameUniforms(view, projection, unjittered, jitter);

        _previousViewProjection = unjittered;
        _previousJitter = jitter;
        _previousSeconds = Seconds;

        var cmd = _commandBuffers[_frame];

        cmd.Reset(VkCommandBufferResetFlags.None);
        cmd.Begin(new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit });

        Profiler.BeginFrame(cmd, _frame);

        var extent = Hdr.Extent;
        var frame = new FrameContext(cmd, _frame, extent, Swapchain.Extent, view, projection, Frames.Set(_frame));

        for (var i = 0; i < _passes.Count; i++) {

            if (_passes[i].Enabled && _passes[i] is IFrameUploader uploader) {

                uploader.Upload(frame);

            }

        }

        RecordOutside(frame, RenderStage.Prepare);

        // Reverse-Z: the far plane is depth 0.
        BeginRenderPass(cmd, Hdr.DepthPass, Hdr.DepthFramebuffer, extent, [default, default, new VkClearValue { DepthStencil = new VkClearDepthStencilValue { Depth = 0.0f } }]);
        RecordStages(frame, RenderStage.Depth, RenderStage.Depth, extent);
        cmd.EndRenderPass();

        RecordOutside(frame, RenderStage.AfterDepth);

        BeginRenderPass(cmd, Hdr.GroundPass, Hdr.GroundFramebuffer, extent, [new VkClearValue { Color = new VkClearColorValue { Float32 = ClearColor } }]);
        RecordStages(frame, RenderStage.Ground, RenderStage.Ground, extent);
        cmd.EndRenderPass();

        BeginRenderPass(cmd, Hdr.OpaquePass, Hdr.Framebuffer, extent, []);
        RecordStages(frame, RenderStage.Opaque, RenderStage.Opaque, extent);
        cmd.EndRenderPass();

        RecordOutside(frame, RenderStage.Water);
        RecordOutside(frame, RenderStage.AfterOpaque);

        if (AnyEnabled(RenderStage.Transparent)) {

            BeginRenderPass(cmd, Hdr.TransparentPass, Hdr.Framebuffer, extent, []);
            RecordStages(frame, RenderStage.Transparent, RenderStage.Transparent, extent);
            cmd.EndRenderPass();

        }

        RecordOutside(frame, RenderStage.PostProcess);

        BeginRenderPass(cmd, Swapchain.RenderPass, Swapchain.Framebuffer(imageIndex), Swapchain.Extent, [new VkClearValue { Color = new VkClearColorValue { Float32 = new float4(0, 0, 0, 1) } }]);
        RecordStages(frame, RenderStage.Post, RenderStage.Overlay, frame.OutputExtent);
        cmd.EndRenderPass();

        if (Capture.IsPending && Swapchain.SupportsCapture) {

            Capture.Record(cmd, Swapchain.Image(imageIndex), Swapchain.Extent, Swapchain.SurfaceFormat.Format);

        }

        Profiler.EndFrame(cmd, _frame);

        cmd.End();

        Submit(cmd, imageIndex);
        Capture.CompleteAfterSubmit();

        FramesRendered++;

        return true;

    }

    private void RecordStages(in FrameContext frame, RenderStage first, RenderStage last, VkExtent2D extent) {

        var cmd = frame.CommandBuffer;

        cmd.SetViewport(0, [new VkViewport { X = 0, Y = 0, Width = extent.Width, Height = extent.Height, MinDepth = 0, MaxDepth = 1 }]);
        cmd.SetScissor(0, [new VkRect2D(extent)]);

        for (var i = 0; i < _passes.Count; i++) {

            var pass = _passes[i];

            if (pass.Enabled && pass.Stage >= first && pass.Stage <= last) {

                Profiler.Begin(frame.CommandBuffer, frame.FrameIndex, i);
                pass.Record(frame);
                Profiler.End(frame.CommandBuffer, frame.FrameIndex, i);

            }

        }

    }

    private void RecordOutside(in FrameContext frame, RenderStage stage) {

        for (var i = 0; i < _passes.Count; i++) {

            if (_passes[i].Enabled && _passes[i].Stage == stage) {

                Profiler.Begin(frame.CommandBuffer, frame.FrameIndex, i);
                _passes[i].Record(frame);
                Profiler.End(frame.CommandBuffer, frame.FrameIndex, i);

            }

        }

    }

    private bool AnyEnabled(RenderStage stage) {

        for (var i = 0; i < _passes.Count; i++) {

            if (_passes[i].Enabled && _passes[i].Stage == stage) {

                return true;

            }

        }

        return false;

    }

    private void WriteFrameUniforms(float4x4 view, float4x4 projection, float4x4 unjittered, float2 jitter) {

        var lighting = Lighting;
        var viewProjection = view * projection;

        float4x4.Invert(view, out var inverseView);
        float4x4.Invert(viewProjection, out var inverseViewProjection);

        var uniforms = new FrameUniforms {

            View = view,
            Projection = projection,
            ViewProjection = viewProjection,
            InverseViewProjection = inverseViewProjection,

            CameraPosition = new float4(inverseView.W.X, inverseView.W.Y, inverseView.W.Z, 1),
            GroundAnchor = new float4(new float3(inverseView.W.X, inverseView.W.Y, inverseView.W.Z) + lighting.ShadowAnchor, 1),

            SunDirection = new float4(lighting.SunDirection, lighting.SunCosAngularRadius),
            SunIlluminance = new float4(lighting.SunIlluminance, 0),

            AmbientUp = new float4(lighting.AmbientUp, (float)SceneLighting.MinimumAmbientLux),
            SkyIrradiance = new float4(lighting.SkyIrradiance, 0),
            GroundIrradiance = new float4(lighting.GroundIrradiance, 0),

            Exposure = new float4(lighting.Exposure, lighting.Ev100, (float)Math.Clamp(double.IsNaN(_previousSeconds) ? 0 : Seconds - _previousSeconds, 0, 0.25), (float)(Seconds % 3600.0)),

            Viewport = new float4(Hdr.Extent.Width, Hdr.Extent.Height, 1.0f / Hdr.Extent.Width, 1.0f / Hdr.Extent.Height),
            OutputSize = new float4(Swapchain.Extent.Width, Swapchain.Extent.Height, Hdr.Extent.Height / (float)Swapchain.Extent.Height, FramesRendered % FrameIndexWrap),

            PreviousViewProjection = _previousViewProjection,
            UnjitteredViewProjection = unjittered,
            Jitter = new float4(jitter.X, jitter.Y, _previousJitter.X, _previousJitter.Y),

        };

        for (var i = 0; i < OccluderVectors.MaxOccluders; i++) {

            uniforms.Occluders[i] = lighting.Occluders[i];
            uniforms.OccluderGlow[i] = lighting.OccluderGlow[i];

        }

        Shadows.Update(view, projection, lighting.KeyDirection, lighting.KeyAngularRadius, lighting.Occluders[0], lighting.ShadowAnchor, lighting.Ground);

        for (var i = 0; i < _passes.Count; i++) {

            if (_passes[i] is IFrameUniformsWriter writer) {

                writer.Fill(ref uniforms, _passes[i].Enabled);

            }

        }

        lighting.SiteLights.Fill(ref uniforms, true);

        var lightingUniforms = new LightingUniforms();

        lighting.Fill(ref lightingUniforms);

        for (var i = 0; i < _passes.Count; i++) {

            if (_passes[i] is ILightingUniformsWriter writer) {

                writer.Fill(ref lightingUniforms, _passes[i].Enabled);

            }

        }

        // Every light is in place now, so their shadow maps can be aimed.
        LightShadows.Fill(ref uniforms, ref lightingUniforms);
        Frames.Write(_frame, uniforms);
        Frames.Write(_frame, lightingUniforms);

    }

    private static unsafe void BeginRenderPass(CommandBuffer cmd, VkRenderPass renderPass, VkFramebuffer framebuffer, VkExtent2D extent, ReadOnlySpan<VkClearValue> clears) {

        fixed (VkClearValue* pClears = clears) {

            cmd.BeginRenderPass(new VkRenderPassBeginInfo {

                RenderPass = renderPass,
                Framebuffer = framebuffer,
                RenderArea = new VkRect2D(extent),
                ClearValueCount = clears.Length,
                ClearValues = pClears,

            }, VkSubpassContents.Inline);

        }

    }

    private unsafe void Present(VkSemaphore renderFinished, int imageIndex) {

        var swapchain = Swapchain.Handle;

        try {

            var result = _context.GraphicsQueue.PresentKHR(new VkPresentInfoKHR {

                WaitSemaphoreCount = 1,
                WaitSemaphores = &renderFinished,
                SwapchainCount = 1,
                Swapchains = &swapchain,
                ImageIndices = &imageIndex,

            });

            if (result == VkResult.SuboptimalKHR) {

                _recreateRequested = true;

            }

        } catch (VkResultError e) when (e.Result == VkResult.ErrorOutOfDateKHR) {

            _recreateRequested = true;

        }

    }

    private VkExtent2D Scaled(VkExtent2D output) {

        return new VkExtent2D { Width = Math.Max(1, (int)MathF.Round(output.Width * RenderScale)), Height = Math.Max(1, (int)MathF.Round(output.Height * RenderScale)) };

    }

    private void PresentPending() {

        var start = Stopwatch.GetTimestamp();

        if (_pendingImage >= 0) {

            Present(_renderFinished[_pendingImage], _pendingImage);

            _pendingImage = -1;

        }

        PresentMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

    }

    private bool Recreate(int2 framebufferSize) {

        PresentPending();

        if (!Swapchain.Recreate(framebufferSize, _vsync)) {

            _recreateRequested = true;
            return false;

        }

        var output = Swapchain.Extent;

        if (output.Width != Hdr.OutputExtent.Width || output.Height != Hdr.OutputExtent.Height) {

            ResizeScene();

        }

        DestroyRenderFinishedSemaphores();
        CreateRenderFinishedSemaphores();

        _recreateRequested = false;
        SwapchainRecreations++;

        return true;

    }

    private void CreateRenderFinishedSemaphores() {

        _renderFinished = new VkSemaphore[Swapchain.ImageCount];

        for (var i = 0; i < _renderFinished.Length; i++) {

            _renderFinished[i] = _context.Device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);

        }

    }

    private void DestroyRenderFinishedSemaphores() {

        foreach (var semaphore in _renderFinished) {

            _context.Device.DestroySemaphore(semaphore, null);

        }

    }

    public void Dispose() {

        var device = _context.Device;

        device.WaitIdle();

        for (var i = _passes.Count - 1; i >= 0; i--) {

            _passes[i].Dispose();

        }

        DestroyRenderFinishedSemaphores();

        for (var i = 0; i < FramesInFlight; i++) {

            device.DestroyFence(_inFlight[i], null);
            device.DestroySemaphore(_imageAvailable[i], null);

        }

        device.DestroyCommandPool(_commandPool, null);

        Capture.Dispose();
        Profiler.Dispose();
        Frames.Dispose();
        Hdr.Dispose();
        Swapchain.Dispose();

    }

}
