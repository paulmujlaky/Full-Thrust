using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.VulkanApi;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Debug;

public sealed class DebugUi : IDisposable {

    private readonly GlfwBackend _platform;

    private const float FontSize = 15;

    public DebugUi(GlfwWindow window, VulkanContext context, Swapchain swapchain, string font) {

        ImGui.CreateContext();

        var io = ImGui.GetIO();

        io.ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;

        io.Fonts.AddFontFromFileTTF(font, FontSize);

        ImGui.StyleColorsDark();

        // Platform backend must exist first: it installs the surface hook the Vulkan backend asserts on.
        _platform = new GlfwBackend(window, GlfwBackend.ClientApi.Vulkan);

        Renderer = new VulkanBackend(new VulkanBackend.CreateInfo {

            Device = context.Device,
            GraphicsQueue = context.GraphicsQueue,
            RenderPass = swapchain.RenderPass,
            SubPass = 0,
            MinImageCount = swapchain.MinImageCount,
            ImageCount = Math.Max(swapchain.ImageCount, swapchain.MinImageCount),
            SampleCount = VkSampleCountFlags._1Bit,
            DescriptorPoolSize = 64,

        });

    }

    public VulkanBackend Renderer { get; }

    public bool Visible { get; set; }

    public DebugPanel? Panel { get; set; }

    public bool WantsMouse => ImGui.GetIO().WantCaptureMouse;

    public bool WantsKeyboard => ImGui.GetIO().WantCaptureKeyboard;

    public void BuildFrame() {

        Renderer.NewFrame();
        _platform.NewFrame();
        ImGui.NewFrame();

        if (Visible) {

            Panel?.Draw();

        }

        ImGui.Render();

    }

    // Interpolated ImGui strings live in a shared arena that is never reset automatically.
    public void EndFrame() => ImString.SharedStorage.Clear();

    public void Dispose() {

        Renderer.Dispose();
        _platform.Dispose();

        ImGui.DestroyContext();

    }

}
