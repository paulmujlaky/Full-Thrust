using Brutal.GlfwApi;
using Brutal.Logging;
using Brutal.Pointers.Extensions;
using Brutal.Strings;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace FullThrust.Game.Rendering;

public sealed class VulkanContext : IDisposable {

    private static readonly LogCategory Log = LogCategory.Make("Render");

    private readonly VkDebugUtilsMessengerEXT _messenger;

    public Instance Instance { get; }

    public VkSurfaceKHR Surface { get; }

    public PhysicalDevice PhysicalDevice { get; }

    public DeviceEx Device { get; }

    public Queue GraphicsQueue { get; }

    public int GraphicsFamily { get; }

    public string DeviceName { get; }

    public bool ValidationEnabled { get; }

    // 1 when anisotropic filtering is unavailable.
    public float SamplerAnisotropy { get; }

    // Pixels across one texel of a shading rate image, or zero where the GPU cannot vary its rate by one.
    public int ShadingRateTexel { get; }

    // TAA's jitter averages the extra aliasing back out, so material textures can afford half a mip of extra detail, and more when it upscales.
    public static float MaterialLodBias { get; private set; } = -0.5f;

    // Samplers take the bias when created, so this comes before any material loads.
    public static void SetRenderScale(float scale) => MaterialLodBias = -0.5f + MathF.Log2(Math.Clamp(scale, 0.25f, 1.0f));

    public unsafe VulkanContext(GlfwWindow window, bool enableValidation) {

        var extensions = new HashSet<string>();
        var layers = new HashSet<string>();

        var required = Glfw.GetRequiredInstanceExtensions(out var count);

        for (var i = 0; i < count; i++) {

            extensions.Add(Utf8.GetString(required[i]));

        }

        VulkanHelpers.AddPlatformRequiredExtensions(extensions);

        ValidationEnabled = enableValidation && VulkanHelpers.Validation.IsSupported;

        if (ValidationEnabled) {

            VulkanHelpers.AddValidationLayers(layers);
            extensions.Add(VK.EXT_DEBUG_UTILS_EXTENSION_NAME);

        } else if (enableValidation) {

            Log.Warning("Vulkan validation layers requested but not installed; install the Vulkan SDK to enable them.");

        }

        Instance = Vulkan.CreateInstance(new Instance.CreateInfo {

            AppInfo = new VkApplicationInfo {

                ApplicationName = "Full Thrust"u8.AsPointer(),
                EngineName = "BRUTAL"u8.AsPointer(),
                ApiVersion = (int)VulkanHelpers.Api.VERSION_1_3,

            },

            Flags = VulkanHelpers.GetPlatformRequiredInstanceCreateFlags(),
            EnabledExtensions = extensions,
            EnabledLayers = layers,

        });

        if (ValidationEnabled) {

            var messengerInfo = VulkanHelpers.BuildDefaultDebugMessengerCreateInfo(
                new PfnVkDebugUtilsMessengerCallbackEXT(&VulkanHelpers.DebugUtilsMessengerCallbacks.Default));

            _messenger = Instance.CreateDebugUtilsMessengerEXT(messengerInfo, null);

        }

        if (Glfw.CreateWindowSurface(Instance.VkHandle, window, out var surface) != 0) {

            throw new InvalidOperationException("Failed to create a Vulkan window surface.");

        }

        Surface = new VkSurfaceKHR((nint)surface);

        (PhysicalDevice, GraphicsFamily) = PickPhysicalDevice();
        DeviceName = PhysicalDevice.GetDeviceName();

        Log.Info($"Using GPU {DeviceName}");

        var priority = 1.0f;

        var queueInfo = new VkDeviceQueueCreateInfo {

            QueueFamilyIndex = GraphicsFamily,
            QueueCount = 1,
            QueuePriorities = &priority,

        };

        var supported = PhysicalDevice.GetFeatures();
        if (!supported.GeometryShader || !supported.DepthClamp || !supported.ShaderStorageImageExtendedFormats || !supported.TextureCompressionBC || !supported.MultiDrawIndirect || !supported.DrawIndirectFirstInstance) {

            throw new InvalidOperationException("The GPU lacks geometry shaders, depth clamping, extended storage image formats, BC texture compression or multi-draw indirect, which shadows, compute effects, terrain imagery and ground scatter need.");

        }

        var features = new VkPhysicalDeviceFeatures {

            SamplerAnisotropy = supported.SamplerAnisotropy,
            DepthClamp = true,
            ShaderStorageImageExtendedFormats = true,
            TextureCompressionBC = true,
            MultiDrawIndirect = true,
            DrawIndirectFirstInstance = true,
            ShaderSampledImageArrayDynamicIndexing = true,

            // Shaders may ask which triangle they draw only with this.
            GeometryShader = true,

        };

        SamplerAnisotropy = supported.SamplerAnisotropy ? Math.Min(16.0f, PhysicalDevice.GetProperties().Limits.MaxSamplerAnisotropy) : 1.0f;

        // Ground scatter picks each draw's textures from one array by material.
        var features12 = new VkPhysicalDeviceVulkan12Features { ShaderSampledImageArrayNonUniformIndexing = true };
        var features13 = new VkPhysicalDeviceVulkan13Features { Synchronization2 = true, ShaderDemoteToHelperInvocation = true, Next = &features12 };

        var shadingRate = new VkPhysicalDeviceFragmentShadingRateFeaturesKHR { PipelineFragmentShadingRate = true, AttachmentFragmentShadingRate = true };

        ShadingRateTexel = FindShadingRateTexel();

        if (ShadingRateTexel > 0) {

            features12.Next = &shadingRate;

        }

        var deviceExtensions = new HashSet<string>();

        VulkanHelpers.AddSwapchainExtensions(deviceExtensions);
        VulkanHelpers.AddMandatoryIfSupportedDeviceExtensions(deviceExtensions, PhysicalDevice);

        if (ShadingRateTexel > 0) {

            deviceExtensions.Add(VK.KHR_FRAGMENT_SHADING_RATE_EXTENSION_NAME);

        }

        Device = PhysicalDevice.CreateDevice(new DeviceEx.CreateInfo {

            Extensions = deviceExtensions,
            Features = &features,
            QueueCreateInfos = new ReadOnlySpan<VkDeviceQueueCreateInfo>(&queueInfo, 1),
            Next = &features13,

        });

        GraphicsQueue = Device.GetQueue(GraphicsFamily, 0);
    }

    private unsafe int FindShadingRateTexel() {

        if (!PhysicalDevice.SupportsExtension(VK.KHR_FRAGMENT_SHADING_RATE_EXTENSION_NAME)) {

            return 0;

        }

        var rate = new VkPhysicalDeviceFragmentShadingRateFeaturesKHR();
        var features = new VkPhysicalDeviceFeatures2 { Next = &rate };

        PhysicalDevice.GetFeatures2(ref features);

        if (!rate.PipelineFragmentShadingRate || !rate.AttachmentFragmentShadingRate) {

            return 0;

        }

        var limits = new VkPhysicalDeviceFragmentShadingRatePropertiesKHR();
        var properties = new VkPhysicalDeviceProperties2 { Next = &limits };

        PhysicalDevice.GetProperties2(ref properties);

        // The image replaces the pipeline's own rate, which only such combiners can.
        return limits.FragmentShadingRateNonTrivialCombinerOps ? Math.Clamp(16, limits.MinFragmentShadingRateAttachmentTexelSize.Width, limits.MaxFragmentShadingRateAttachmentTexelSize.Width) : 0;

    }

    private (PhysicalDevice Device, int Family) PickPhysicalDevice() {

        PhysicalDevice? best = null;

        var bestFamily = -1;
        var bestScore = int.MinValue;

        foreach (var candidate in Instance.PhysicalDevices) {

            var properties = candidate.GetProperties();

            if (properties.ApiVersion < (int)VulkanHelpers.Api.VERSION_1_3) {

                continue;

            }

            if (!candidate.SupportsExtension(VK.KHR_SWAPCHAIN_EXTENSION_NAME)) {

                continue;

            }

            var family = FindPresentableGraphicsFamily(candidate);

            if (family < 0) {

                continue;

            }

            var score = properties.DeviceType switch {

                VkPhysicalDeviceType.DiscreteGpu => 1000,
                VkPhysicalDeviceType.IntegratedGpu => 100,
                _ => 0,

            };

            if (score > bestScore) {

                best = candidate;
                bestFamily = family;
                bestScore = score;

            }

        }

        if (best is null) {

            throw new InvalidOperationException("No Vulkan 1.3 GPU with graphics and present support was found.");

        }

        return (best, bestFamily);

    }

    private int FindPresentableGraphicsFamily(PhysicalDevice candidate) {

        var count = candidate.GetQueueFamilyProperties_Count();

        Span<VkQueueFamilyProperties> families = stackalloc VkQueueFamilyProperties[count];

        candidate.GetQueueFamilyProperties_Write(families);

        for (var i = 0; i < count; i++) {

            if (families[i].QueueFlags.HasFlag(VkQueueFlags.GraphicsBit) && candidate.GetSurfaceSupportKHR(i, Surface)) {

                return i;

            }

        }

        return -1;

    }

    public void Dispose() {

        Device.WaitIdle();
        Device.Dispose();

        Instance.DestroySurfaceKHR(Surface, null);

        if (!_messenger.IsNull()) {

            Instance.DestroyDebugUtilsMessengerEXT(_messenger, null);

        }

        Instance.Dispose();

    }

}
