using Brutal;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.Memory;
using Brutal.Numerics;
using Brutal.Strings;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Brutal.VulkanApi.Vma;
using static Brutal.VulkanApi.VkFormat;
using static Brutal.VulkanApi.VkImageUsageFlags;

namespace MuteEngine.Studio.Rendering;

public unsafe sealed class VulkanMuteRenderer : IMuteRenderer
{
    private const long HotReloadCheckIntervalMs = 1500;
    private const long AnimationRestartGapMs = 250;

    private sealed class VulkanCachedTexture
    {
        public required VkImage Image { get; init; }
        public required VmaAllocation Allocation { get; init; }
        public required VkImageView ImageView { get; init; }
        public required MuteGpuTexture GpuTexture { get; init; }
        public required MuteDecodedImage? Animation { get; init; }
        public required List<MuteMipLevel>? MipBuffers { get; init; }
        public required long NextCheckTickMs { get; set; }
        public int CurrentFrameIndex { get; set; }
        public long AnimationOriginTickMs { get; set; }
        public long LastSampledTickMs { get; set; }
    }

    private readonly GlfwWindow _window;
    private Instance _instance = null!;
    private VkSurfaceKHR _surface;
    private PhysicalDevice _physicalDevice = null!;
    private DeviceEx _device = null!;
    private Queue _queue = null!;
    private int _queueFamilyIndex;

    private VkSwapchainKHR _swapchain;
    private VkFormat _swapchainFormat;
    private VkExtent2D _swapchainExtent;
    private VkImage[] _swapchainImages = [];
    private VkImageView[] _swapchainImageViews = [];

    private VmaAllocator _allocator = default!;
    private VkCommandPool _commandPool;
    private CommandBuffer _commandBuffer;
    private CommandBuffer _uploadCommandBuffer;
    private VkSemaphore _imageAvailableSemaphore;
    private VkSemaphore[] _renderFinishedSemaphores = [];
    private VkFence _inFlightFence;
    private VkFence _uploadFence;
    private readonly record struct PendingImageRegionUpload(
        VkImage Image,
        nuint BufferOffset,
        int X,
        int Y,
        int Width,
        int Height,
        bool DiscardPreviousContents);

    private VkBuffer _uploadStagingBuffer;
    private VmaAllocation _uploadStagingAlloc;
    private byte* _uploadStagingMappedPtr;
    private nuint _uploadStagingCapacity;
    private nuint _frameStagingUsedBytes;
    private bool _hasUploadStagingBuffer;
    private bool _isBuildingRenderFrame;
    private readonly List<PendingImageRegionUpload> _pendingFrameUploads = new(8);
    private VkSampler _linearSampler;
    private VkSampler _stageUpscaleSampler;

    private ImGuiContextPtr _imguiContext;
    private MuteFontFamily _stageDialogueFonts;
    private GlfwBackend _imguiGlfwBackend = null!;
    private VulkanBackend _imguiVulkanBackend = null!;
    private VkRenderPass _imguiRenderPass;
    private VkFramebuffer[] _imguiFramebuffers = [];

    private ImGuiContextPtr _stageImGuiContext;
    private MuteFontFamily _stageContextDialogueFonts;
    private bool _isRenderingOffscreenStage;
    private VulkanBackend _stageVulkanBackend = null!;
    private VkRenderPass _stageRenderPass;
    private VkImage _stageImage;
    private VmaAllocation _stageAllocation;
    private VkImageView _stageImageView;
    private VkFramebuffer _stageFramebuffer;
    private ImTextureRef _stageTexRef;
    private bool _hasStageTarget;
    private int _stageTargetWidth;
    private int _stageTargetHeight;
    private MuteDrawStageCallback? _pendingStageCallback;
    private int _pendingStageWidth;
    private int _pendingStageHeight;

    private readonly Dictionary<string, VulkanCachedTexture> _textures = new(StringComparer.OrdinalIgnoreCase);

    public string BackendName => "Vulkan 1.3";
    public int2 FramebufferSize => new(_swapchainExtent.Width, _swapchainExtent.Height);
    public ImFontPtr StageDialogueFont => _isRenderingOffscreenStage ? _stageContextDialogueFonts.Regular : _stageDialogueFonts.Regular;
    public MuteFontFamily StageDialogueFonts => _isRenderingOffscreenStage ? _stageContextDialogueFonts : _stageDialogueFonts;

    public VulkanMuteRenderer(GlfwWindow window)
    {
        _window = window;
        InitializeVulkan();
        CreateSwapchain();
        InitializeImGui();
    }

    private void InitializeVulkan()
    {
        var instanceExtensions = new HashSet<string>();
        VulkanHelpers.AddPlatformRequiredExtensions(instanceExtensions);
        var glfwExtensions = Glfw.GetRequiredInstanceExtensions(out var glfwExtensionCount);
        for (int i = 0; i < glfwExtensionCount; i++)
            instanceExtensions.Add(Utf8.GetString(glfwExtensions[i]));

        _instance = Vulkan.CreateInstance(new Instance.CreateInfo
        {
            AppInfo = new VkApplicationInfo { ApiVersion = (int)VulkanHelpers.Api.VERSION_1_3 },
            Flags = VulkanHelpers.GetPlatformRequiredInstanceCreateFlags(),
            EnabledExtensions = instanceExtensions,
            EnabledLayers = []
        });

        if (Glfw.CreateWindowSurface(_instance.VkHandle, _window, out var surfaceHandle) != (int)VkResult.Success)
            throw new InvalidOperationException("Failed to create GLFW Vulkan surface.");
        _surface = new VkSurfaceKHR((nint)surfaceHandle);

        PhysicalDevice? selectedDevice = null;
        int selectedFamily = -1;
        foreach (var candidate in _instance.PhysicalDevices)
        {
            var families = new VkQueueFamilyProperties[candidate.GetQueueFamilyProperties_Count()];
            candidate.GetQueueFamilyProperties_Write(families);

            for (int i = 0; i < families.Length && selectedDevice is null; i++)
            {
                if ((families[i].QueueFlags & VkQueueFlags.GraphicsBit) != 0 && candidate.GetSurfaceSupportKHR(i, _surface))
                    (selectedDevice, selectedFamily) = (candidate, i);
            }
        }

        _physicalDevice = selectedDevice ?? throw new InvalidOperationException("No suitable Vulkan GPU found.");
        _queueFamilyIndex = selectedFamily;

        var deviceExtensions = new HashSet<string>();
        VulkanHelpers.AddSwapchainExtensions(deviceExtensions);
        VulkanHelpers.AddMandatoryIfSupportedDeviceExtensions(deviceExtensions, _physicalDevice);

        float priority = 1.0f;
        var vulkan13Features = new VkPhysicalDeviceVulkan13Features { DynamicRendering = true };

        _device = _physicalDevice.CreateDevice(new DeviceEx.CreateInfo
        {
            Extensions = deviceExtensions,
            QueueCreateInfos =
            [
                new VkDeviceQueueCreateInfo
                {
                    QueueFamilyIndex = _queueFamilyIndex,
                    QueueCount = 1,
                    QueuePriorities = &priority
                }
            ],
            Next = &vulkan13Features
        });

        _queue = _device.GetQueue(_queueFamilyIndex, 0);

        _allocator = _device.CreateVmaAllocator(new VmaAllocatorCreateInfo
        {
            Instance = _instance,
            PhysicalDevice = _physicalDevice,
            Device = _device,
            VulkanApiVersion = (uint)VulkanHelpers.Api.VERSION_1_3
        });

        _commandPool = _device.CreateCommandPool(new VkCommandPoolCreateInfo
        {
            Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = _queueFamilyIndex
        }, null);

        _commandBuffer = _device.AllocateCommandBuffer(new VkCommandBufferAllocateInfo
        {
            CommandPool = _commandPool,
            Level = VkCommandBufferLevel.Primary
        });

        _uploadCommandBuffer = _device.AllocateCommandBuffer(new VkCommandBufferAllocateInfo
        {
            CommandPool = _commandPool,
            Level = VkCommandBufferLevel.Primary
        });

        _imageAvailableSemaphore = _device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
        _inFlightFence = _device.CreateFence(VkFenceCreateFlags.SignaledBit, null);
        _uploadFence = _device.CreateFence(VkFenceCreateFlags.None, null);

        _linearSampler = _device.CreateSampler(new VkSamplerCreateInfo
        {
            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Linear,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,
            MinLod = 0.0f,
            MaxLod = 16.0f,
            MaxAnisotropy = 1.0f
        }, null);

        _stageUpscaleSampler = _device.CreateSampler(new VkSamplerCreateInfo
        {
            MagFilter = VkFilter.Linear,
            MinFilter = VkFilter.Linear,
            MipmapMode = VkSamplerMipmapMode.Nearest,
            AddressModeU = VkSamplerAddressMode.ClampToEdge,
            AddressModeV = VkSamplerAddressMode.ClampToEdge,
            AddressModeW = VkSamplerAddressMode.ClampToEdge,
            MinLod = 0.0f,
            MaxLod = 0.0f,
            MaxAnisotropy = 1.0f
        }, null);
    }

    private void CreateSwapchain()
    {
        var capabilities = _physicalDevice.GetSurfaceCapabilitiesKHR(_surface);
        _swapchainExtent = capabilities.CurrentExtent;
        if (_swapchainExtent.Width == -1 && _swapchainExtent.Height == -1)
        {
            _swapchainExtent = new VkExtent2D(
                Math.Clamp(_window.FramebufferSize.X, capabilities.MinImageExtent.Width, capabilities.MaxImageExtent.Width),
                Math.Clamp(_window.FramebufferSize.Y, capabilities.MinImageExtent.Height, capabilities.MaxImageExtent.Height));
        }

        int imageCount = Math.Max(capabilities.MinImageCount, 2);
        if (capabilities.MaxImageCount > 0)
            imageCount = Math.Min(imageCount, capabilities.MaxImageCount);

        VkCompositeAlphaFlagsKHR[] alphaModes =
        [
            VkCompositeAlphaFlagsKHR.OpaqueBitKHR,
            VkCompositeAlphaFlagsKHR.PreMultipliedBitKHR,
            VkCompositeAlphaFlagsKHR.PostMultipliedBitKHR,
            VkCompositeAlphaFlagsKHR.InheritBitKHR
        ];
        var compositeAlpha = alphaModes.First(m => (capabilities.SupportedCompositeAlpha & m) != 0);

        Span<VkSurfaceFormatKHR> surfaceFormats = stackalloc VkSurfaceFormatKHR[_physicalDevice.GetSurfaceFormatsKHR_Count(_surface)];
        _physicalDevice.GetSurfaceFormatsKHR_Write(_surface, surfaceFormats);
        _swapchainFormat = surfaceFormats[0].Format;

        _swapchain = _device.CreateSwapchainKHR(new VkSwapchainCreateInfoKHR
        {
            Surface = _surface,
            MinImageCount = imageCount,
            ImageFormat = _swapchainFormat,
            ImageColorSpace = surfaceFormats[0].ColorSpace,
            ImageExtent = _swapchainExtent,
            ImageArrayLayers = 1,
            ImageUsage = ColorAttachmentBit,
            ImageSharingMode = VkSharingMode.Exclusive,
            PreTransform = capabilities.CurrentTransform,
            CompositeAlpha = compositeAlpha,
            PresentMode = VkPresentModeKHR.FifoKHR,
            Clipped = true
        }, null);

        _swapchainImages = new VkImage[_device.GetSwapchainImagesKHR_Count(_swapchain)];
        _device.GetSwapchainImagesKHR_Write(_swapchain, _swapchainImages);

        var colorRange = new VkImageSubresourceRange
        {
            AspectMask = VkImageAspectFlags.ColorBit,
            BaseMipLevel = 0,
            LevelCount = 1,
            BaseArrayLayer = 0,
            LayerCount = 1
        };

        _swapchainImageViews = new VkImageView[_swapchainImages.Length];
        _renderFinishedSemaphores = new VkSemaphore[_swapchainImages.Length];
        for (int i = 0; i < _swapchainImages.Length; i++)
        {
            _swapchainImageViews[i] = _device.CreateImageView(new VkImageViewCreateInfo
            {
                Image = _swapchainImages[i],
                ViewType = VkImageViewType._2D,
                Format = _swapchainFormat,
                SubresourceRange = colorRange
            }, null);
            _renderFinishedSemaphores[i] = _device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
        }
    }

    private void InitializeImGui()
    {
        CreateStageOffscreenRenderPass();
        CreateImGuiRenderPassAndFramebuffers();

        var capabilities = _physicalDevice.GetSurfaceCapabilitiesKHR(_surface);
        int minImgCount = Math.Max(capabilities.MinImageCount, 2);

        // 1. Offscreen Stage ImGui Context (for true debug-resolution stage rendering)
        _stageImGuiContext = ImGui.CreateContext();
        ImGui.SetCurrentContext(_stageImGuiContext);
        var stageIo = ImGui.GetIO();
        stageIo.IniFilename = null;
        stageIo.ConfigFlags &= ~ImGuiConfigFlags.NavEnableKeyboard;
        _stageContextDialogueFonts = LoadStageDialogueFontFamily(stageIo);
        _stageVulkanBackend = new VulkanBackend(new VulkanBackend.CreateInfo
        {
            Device = _device,
            GraphicsQueue = _queue,
            RenderPass = _stageRenderPass,
            SubPass = 0,
            MinImageCount = minImgCount,
            ImageCount = _swapchainImages.Length,
            SampleCount = VkSampleCountFlags._1Bit,
            DescriptorPoolSize = 128
        });
        ApplyStudioStyle();

        // 2. Main Studio Workspace ImGui Context (stays active by default for GLFW input callbacks)
        _imguiContext = ImGui.CreateContext();
        ImGui.SetCurrentContext(_imguiContext);
        var io = ImGui.GetIO();
        io.IniFilename = null;
        io.ConfigFlags &= ~ImGuiConfigFlags.NavEnableKeyboard;
        _stageDialogueFonts = LoadStageDialogueFontFamily(io);

        _imguiGlfwBackend = new GlfwBackend(_window, GlfwBackend.ClientApi.Vulkan);
        _imguiVulkanBackend = new VulkanBackend(new VulkanBackend.CreateInfo
        {
            Device = _device,
            GraphicsQueue = _queue,
            RenderPass = _imguiRenderPass,
            SubPass = 0,
            MinImageCount = minImgCount,
            ImageCount = _swapchainImages.Length,
            SampleCount = VkSampleCountFlags._1Bit,
            DescriptorPoolSize = 256
        });

        ApplyStudioStyle();
    }

    public static void ApplyStudioStyle()
    {
        // Barebones base Dear ImGui dark theme — no custom rounding, padding, or margin overrides.
        ImGui.StyleColorsDark();
    }

    public static MuteFontFamily LoadStageDialogueFontFamily(ImGuiIOPtr io)
    {
        // Keep Font 0 as ImGui's default crisp monospace font for the Studio IDE & Script Editor
        io.Fonts.AddFontDefault(default);

        (string Regular, string Bold, string Italic, string BoldItalic)[] families =
        [
            (
                @"C:\Windows\Fonts\segoeui.ttf",
                @"C:\Windows\Fonts\segoeuib.ttf",
                @"C:\Windows\Fonts\segoeuii.ttf",
                @"C:\Windows\Fonts\segoeuiz.ttf"
            ),
            (
                @"C:\Windows\Fonts\arial.ttf",
                @"C:\Windows\Fonts\arialbd.ttf",
                @"C:\Windows\Fonts\ariali.ttf",
                @"C:\Windows\Fonts\arialbi.ttf"
            ),
            (
                "/System/Library/Fonts/Supplemental/Arial.ttf",
                "/System/Library/Fonts/Supplemental/Arial Bold.ttf",
                "/System/Library/Fonts/Supplemental/Arial Italic.ttf",
                "/System/Library/Fonts/Supplemental/Arial Bold Italic.ttf"
            ),
            (
                "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-Oblique.ttf",
                "/usr/share/fonts/truetype/dejavu/DejaVuSans-BoldOblique.ttf"
            )
        ];

        static ImFontPtr TryAddFont(ImGuiIOPtr ioPtr, string path)
        {
            if (!File.Exists(path))
                return default;
            try
            {
                return ioPtr.Fonts.AddFontFromFileTTF(path, 45.0f, default, default);
            }
            catch
            {
                return default;
            }
        }

        foreach (var fam in families)
        {
            var reg = TryAddFont(io, fam.Regular);
            if (!reg.IsNull())
            {
                var bold = TryAddFont(io, fam.Bold);
                var italic = TryAddFont(io, fam.Italic);
                var boldItalic = TryAddFont(io, fam.BoldItalic);
                return new MuteFontFamily(
                    Regular: reg,
                    Bold: bold.IsNull() ? reg : bold,
                    Italic: italic.IsNull() ? reg : italic,
                    BoldItalic: boldItalic.IsNull() ? (!bold.IsNull() ? bold : reg) : boldItalic);
            }
        }

        return default;
    }

    public static void RecordOffscreenStageWindow(
        int width,
        int height,
        ImFontPtr stageDialogueFont,
        MuteDrawStageCallback callback)
    {
        ImGui.SetNextWindowPos(new float2(0, 0), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
                    ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoInputs;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0.0f);

        if (ImGui.Begin("##OffscreenStageTargetHost"u8, flags))
        {
            var dl = ImGui.GetWindowDrawList();
            callback(dl, new float2(0, 0), new float2(width, height), stageDialogueFont);
        }
        ImGui.End();

        ImGui.PopStyleVar(2);
    }

    private void CreateStageOffscreenRenderPass()
    {
        var attachment = new VkAttachmentDescription
        {
            Format = R8G8B8A8UNorm,
            Samples = VkSampleCountFlags._1Bit,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store,
            StencilLoadOp = VkAttachmentLoadOp.DontCare,
            StencilStoreOp = VkAttachmentStoreOp.DontCare,
            InitialLayout = VkImageLayout.Undefined,
            FinalLayout = VkImageLayout.ShaderReadOnlyOptimal
        };

        var colorRef = new VkAttachmentReference
        {
            Attachment = 0,
            Layout = VkImageLayout.ColorAttachmentOptimal
        };

        var subpass = new VkSubpassDescription
        {
            PipelineBindPoint = VkPipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            ColorAttachments = &colorRef
        };

        VkSubpassDependency* deps = stackalloc VkSubpassDependency[2];
        deps[0] = new VkSubpassDependency
        {
            SrcSubpass = VK.SUBPASS_EXTERNAL,
            DstSubpass = 0,
            SrcStageMask = VkPipelineStageFlags.FragmentShaderBit | VkPipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = VkAccessFlags.ShaderReadBit,
            DstAccessMask = VkAccessFlags.ColorAttachmentWriteBit
        };
        deps[1] = new VkSubpassDependency
        {
            SrcSubpass = 0,
            DstSubpass = VK.SUBPASS_EXTERNAL,
            SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = VkPipelineStageFlags.FragmentShaderBit,
            SrcAccessMask = VkAccessFlags.ColorAttachmentWriteBit,
            DstAccessMask = VkAccessFlags.ShaderReadBit
        };

        _stageRenderPass = _device.CreateRenderPass(new VkRenderPassCreateInfo
        {
            AttachmentCount = 1,
            Attachments = &attachment,
            SubpassCount = 1,
            Subpasses = &subpass,
            DependencyCount = 2,
            Dependencies = deps
        }, null);
    }

    public MuteStageRenderTarget AcquireStageRenderTarget(int width, int height, MuteDrawStageCallback drawStageCallback)
    {
        int targetW = Math.Clamp(width, 16, 4096);
        int targetH = Math.Clamp(height, 16, 4096);

        EnsureStageRenderTarget(targetW, targetH);
        _pendingStageCallback = drawStageCallback;
        _pendingStageWidth = targetW;
        _pendingStageHeight = targetH;

        return new MuteStageRenderTarget(
            IsValid: _hasStageTarget,
            TextureRef: _stageTexRef,
            Width: targetW,
            Height: targetH,
            Uv0: new float2(0.0f, 0.0f),
            Uv1: new float2(1.0f, 1.0f));
    }

    private void EnsureStageRenderTarget(int width, int height)
    {
        if (_hasStageTarget && _stageTargetWidth == width && _stageTargetHeight == height)
            return;

        _device.WaitIdle();
        DestroyStageRenderTarget();

        _allocator.CreateImage(
            new VkImageCreateInfo
            {
                ImageType = VkImageType._2D,
                Format = R8G8B8A8UNorm,
                Extent = new VkExtent3D(width, height, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = VkSampleCountFlags._1Bit,
                Tiling = VkImageTiling.Optimal,
                Usage = ColorAttachmentBit | SampledBit,
                SharingMode = VkSharingMode.Exclusive,
                InitialLayout = VkImageLayout.Undefined
            },
            new VmaAllocationCreateInfo { Usage = VmaMemoryUsage.AutoPreferDevice },
            out _stageImage,
            out _stageAllocation,
            out _);

        _stageImageView = _device.CreateImageView(new VkImageViewCreateInfo
        {
            Image = _stageImage,
            ViewType = VkImageViewType._2D,
            Format = R8G8B8A8UNorm,
            Components = new VkComponentMapping
            {
                R = VkComponentSwizzle.Identity,
                G = VkComponentSwizzle.Identity,
                B = VkComponentSwizzle.Identity,
                A = VkComponentSwizzle.One
            },
            SubresourceRange = new VkImageSubresourceRange
            {
                AspectMask = VkImageAspectFlags.ColorBit,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 1
            }
        }, null);

        var viewCopy = _stageImageView;
        _stageFramebuffer = _device.CreateFramebuffer(new VkFramebufferCreateInfo
        {
            RenderPass = _stageRenderPass,
            AttachmentCount = 1,
            Attachments = &viewCopy,
            Width = width,
            Height = height,
            Layers = 1
        }, null);

        _stageTexRef = AddTextureOnMainBackend(_stageUpscaleSampler, _stageImageView, VkImageLayout.ShaderReadOnlyOptimal);
        _stageTargetWidth = width;
        _stageTargetHeight = height;
        _hasStageTarget = true;
    }

    private void DestroyStageRenderTarget()
    {
        if (!_hasStageTarget)
            return;

        RemoveTextureOnMainBackend(_stageTexRef);
        _device.DestroyFramebuffer(_stageFramebuffer, null);
        _device.DestroyImageView(_stageImageView, null);
        _allocator.DestroyImage(_stageImage, _stageAllocation);

        _stageTexRef = default;
        _stageFramebuffer = default;
        _stageImageView = default;
        _stageImage = default;
        _stageAllocation = default;
        _stageTargetWidth = 0;
        _stageTargetHeight = 0;
        _hasStageTarget = false;
    }

    private ImTextureRef AddTextureOnMainBackend(VkSampler sampler, VkImageView view, VkImageLayout layout)
    {
        var prev = ImGui.GetCurrentContext();
        bool switched = !prev.Equals(_imguiContext);
        if (switched)
            ImGui.SetCurrentContext(_imguiContext);
        try
        {
            return _imguiVulkanBackend.AddTexture(sampler, view, layout);
        }
        finally
        {
            if (switched)
                ImGui.SetCurrentContext(prev);
        }
    }

    private void RemoveTextureOnMainBackend(ImTextureRef texRef)
    {
        var prev = ImGui.GetCurrentContext();
        bool switched = !prev.Equals(_imguiContext);
        if (switched)
            ImGui.SetCurrentContext(_imguiContext);
        try
        {
            _imguiVulkanBackend.RemoveTexture(texRef);
        }
        finally
        {
            if (switched)
                ImGui.SetCurrentContext(prev);
        }
    }

    private void CreateImGuiRenderPassAndFramebuffers()
    {
        var attachment = new VkAttachmentDescription
        {
            Format = _swapchainFormat,
            Samples = VkSampleCountFlags._1Bit,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store,
            StencilLoadOp = VkAttachmentLoadOp.DontCare,
            StencilStoreOp = VkAttachmentStoreOp.DontCare,
            InitialLayout = VkImageLayout.Undefined,
            FinalLayout = VkImageLayout.PresentSrcKHR
        };

        var colorRef = new VkAttachmentReference
        {
            Attachment = 0,
            Layout = VkImageLayout.ColorAttachmentOptimal
        };

        var subpass = new VkSubpassDescription
        {
            PipelineBindPoint = VkPipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            ColorAttachments = &colorRef
        };

        var dependency = new VkSubpassDependency
        {
            SrcSubpass = VK.SUBPASS_EXTERNAL,
            DstSubpass = 0,
            SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = VkAccessFlags.None,
            DstAccessMask = VkAccessFlags.ColorAttachmentWriteBit
        };

        _imguiRenderPass = _device.CreateRenderPass(new VkRenderPassCreateInfo
        {
            AttachmentCount = 1,
            Attachments = &attachment,
            SubpassCount = 1,
            Subpasses = &subpass,
            DependencyCount = 1,
            Dependencies = &dependency
        }, null);

        CreateImGuiFramebuffers();
    }

    private void CreateImGuiFramebuffers()
    {
        _imguiFramebuffers = new VkFramebuffer[_swapchainImageViews.Length];
        for (int i = 0; i < _swapchainImageViews.Length; i++)
        {
            var view = _swapchainImageViews[i];
            _imguiFramebuffers[i] = _device.CreateFramebuffer(new VkFramebufferCreateInfo
            {
                RenderPass = _imguiRenderPass,
                AttachmentCount = 1,
                Attachments = &view,
                Width = _swapchainExtent.Width,
                Height = _swapchainExtent.Height,
                Layers = 1
            }, null);
        }
    }

    private void RecreateSwapchainAndDependents()
    {
        if (_window.FramebufferSize.X <= 0 || _window.FramebufferSize.Y <= 0)
            return;

        _device.WaitIdle();

        foreach (var fb in _imguiFramebuffers)
            _device.DestroyFramebuffer(fb, null);

        foreach (var sem in _renderFinishedSemaphores)
            _device.DestroySemaphore(sem, null);

        foreach (var iv in _swapchainImageViews)
            _device.DestroyImageView(iv, null);

        _device.DestroySwapchainKHR(_swapchain, null);

        CreateSwapchain();
        CreateImGuiFramebuffers();
    }

    public bool TryGetOrLoadTexture(string fullPath, out MuteGpuTexture texture)
    {
        texture = default;
        long nowMs = Environment.TickCount64;

        if (_textures.TryGetValue(fullPath, out var cached))
        {
            bool stillValid = true;
            if (nowMs >= cached.NextCheckTickMs)
            {
                if (File.Exists(fullPath) && File.GetLastWriteTimeUtc(fullPath) == cached.GpuTexture.LastWriteUtc)
                {
                    cached.NextCheckTickMs = nowMs + HotReloadCheckIntervalMs;
                }
                else
                {
                    _device.WaitIdle();
                    DestroyCachedTexture(cached);
                    _textures.Remove(fullPath);
                    stillValid = false;
                }
            }

            if (stillValid)
            {
                if (cached.Animation is { IsAnimated: true } anim && cached.MipBuffers != null)
                {
                    if (nowMs - cached.LastSampledTickMs > AnimationRestartGapMs)
                    {
                        cached.AnimationOriginTickMs = nowMs;
                    }

                    cached.LastSampledTickMs = nowMs;
                    int nextFrame = anim.GetFrameIndexAt(nowMs - cached.AnimationOriginTickMs);
                    if (nextFrame != cached.CurrentFrameIndex)
                    {
                        MuteImageDecoder.UpdateAlphaWeightedMipChainInPlace(anim.Frames[nextFrame].Rgba, cached.MipBuffers);
                        UploadMipChainToVkImage(cached.Image, cached.MipBuffers);
                        cached.CurrentFrameIndex = nextFrame;
                    }
                }

                texture = cached.GpuTexture;
                return true;
            }
        }

        if (!File.Exists(fullPath))
            return false;

        DateTime lastWrite = File.GetLastWriteTimeUtc(fullPath);
        if (!MuteImageDecoder.TryDecodeImage(fullPath, out var decoded) || decoded.Frames.Length == 0)
            return false;

        int width = decoded.Width;
        int height = decoded.Height;
        var mipChain = MuteImageDecoder.BuildAlphaWeightedMipChain(decoded.Frames[0].Rgba, width, height);
        int mipLevels = mipChain.Count;

        _device.WaitIdle();

        _allocator.CreateImage(
            new VkImageCreateInfo
            {
                ImageType = VkImageType._2D,
                Format = R8G8B8A8UNorm,
                Extent = new VkExtent3D(width, height, 1),
                MipLevels = mipLevels,
                ArrayLayers = 1,
                Samples = VkSampleCountFlags._1Bit,
                Tiling = VkImageTiling.Optimal,
                Usage = SampledBit | TransferDstBit,
                SharingMode = VkSharingMode.Exclusive,
                InitialLayout = VkImageLayout.Undefined
            },
            new VmaAllocationCreateInfo { Usage = VmaMemoryUsage.AutoPreferDevice },
            out var img,
            out var alloc,
            out _);

        var view = _device.CreateImageView(new VkImageViewCreateInfo
        {
            Image = img,
            ViewType = VkImageViewType._2D,
            Format = R8G8B8A8UNorm,
            SubresourceRange = new VkImageSubresourceRange
            {
                AspectMask = VkImageAspectFlags.ColorBit,
                BaseMipLevel = 0,
                LevelCount = mipLevels,
                BaseArrayLayer = 0,
                LayerCount = 1
            }
        }, null);

        UploadMipChainToVkImage(img, mipChain);

        var texRef = AddTextureOnMainBackend(
            _linearSampler,
            view,
            VkImageLayout.ShaderReadOnlyOptimal);

        texture = new MuteGpuTexture(texRef, width, height, lastWrite, decoded.Frames.Length, decoded.TotalDurationMs);
        _textures[fullPath] = new VulkanCachedTexture
        {
            Image = img,
            Allocation = alloc,
            ImageView = view,
            GpuTexture = texture,
            Animation = decoded.IsAnimated ? decoded : null,
            MipBuffers = decoded.IsAnimated ? mipChain : null,
            NextCheckTickMs = nowMs + HotReloadCheckIntervalMs,
            CurrentFrameIndex = 0,
            AnimationOriginTickMs = nowMs,
            LastSampledTickMs = nowMs
        };
        return true;
    }

    private void EnsureUploadStagingBuffer(nuint minBytes)
    {
        if (_hasUploadStagingBuffer && _uploadStagingCapacity >= minBytes)
            return;

        // Grow in sensible steps (at least 256 KB, or 1.5x previous capacity) to avoid repeated reallocation
        nuint grownCap = _uploadStagingCapacity > 0
            ? _uploadStagingCapacity + (_uploadStagingCapacity >> 1)
            : 0;
        nuint newCapacity = Math.Max(minBytes, Math.Max(grownCap, 256u * 1024u));

        _allocator.CreateBuffer(
            new VkBufferCreateInfo
            {
                Size = new ByteSize(newCapacity),
                Usage = VkBufferUsageFlags.TransferSrcBit
            },
            new VmaAllocationCreateInfo
            {
                Usage = VmaMemoryUsage.Auto,
                Flags = VmaAllocationCreateFlags.HostAccessSequentialWriteBit | VmaAllocationCreateFlags.MappedBit
            },
            out var newBuffer,
            out var newAlloc,
            out var stagingInfo);

        byte* newMappedPtr = (byte*)stagingInfo.PMappedData;

        // Preserve any bytes already staged during the current frame before freeing the old buffer
        if (_hasUploadStagingBuffer)
        {
            if (_frameStagingUsedBytes > 0 && _uploadStagingMappedPtr != null && newMappedPtr != null)
            {
                nuint copyBytes = Math.Min(_frameStagingUsedBytes, _uploadStagingCapacity);
                Buffer.MemoryCopy(_uploadStagingMappedPtr, newMappedPtr, (long)newCapacity, (long)copyBytes);
            }
            _allocator.DestroyBuffer(_uploadStagingBuffer, _uploadStagingAlloc);
        }

        _uploadStagingBuffer = newBuffer;
        _uploadStagingAlloc = newAlloc;
        _uploadStagingMappedPtr = newMappedPtr;
        _uploadStagingCapacity = newCapacity;
        _hasUploadStagingBuffer = true;
    }

    private void DestroyUploadStagingBuffer()
    {
        if (!_hasUploadStagingBuffer)
            return;

        _allocator.DestroyBuffer(_uploadStagingBuffer, _uploadStagingAlloc);
        _uploadStagingBuffer = default;
        _uploadStagingAlloc = default;
        _uploadStagingMappedPtr = null;
        _uploadStagingCapacity = 0;
        _frameStagingUsedBytes = 0;
        _hasUploadStagingBuffer = false;
    }

    private void UploadMipChainToVkImage(VkImage targetImage, IReadOnlyList<MuteMipLevel> mipChain)
    {
        if (mipChain.Count == 0)
            return;

        int totalBytes = 0;
        for (int i = 0; i < mipChain.Count; i++)
            totalBytes += mipChain[i].Rgba.Length;

        if (totalBytes <= 0)
            return;

        nuint baseOffset = (_frameStagingUsedBytes + 3u) & ~3u;
        nuint requiredBytes = (nuint)totalBytes;
        EnsureUploadStagingBuffer(baseOffset + requiredBytes);

        var copyRegions = new VkBufferImageCopy[mipChain.Count];
        nuint runningOffset = baseOffset;
        byte* dstBase = _uploadStagingMappedPtr;

        for (int level = 0; level < mipChain.Count; level++)
        {
            var mip = mipChain[level];
            mip.Rgba.AsSpan().CopyTo(new Span<byte>(dstBase + runningOffset, mip.Rgba.Length));

            copyRegions[level] = new VkBufferImageCopy
            {
                BufferOffset = new ByteSize(runningOffset),
                BufferRowLength = 0,
                BufferImageHeight = 0,
                ImageSubresource = new VkImageSubresourceLayers
                {
                    AspectMask = VkImageAspectFlags.ColorBit,
                    MipLevel = level,
                    BaseArrayLayer = 0,
                    LayerCount = 1
                },
                ImageOffset = new VkOffset3D(0, 0, 0),
                ImageExtent = new VkExtent3D(mip.Width, mip.Height, 1)
            };

            runningOffset += (nuint)mip.Rgba.Length;
        }

        if (_isBuildingRenderFrame)
            _frameStagingUsedBytes = runningOffset;

        _allocator.FlushAllocation(_uploadStagingAlloc, new ByteSize(baseOffset), new ByteSize(requiredBytes));

        _uploadCommandBuffer.Reset();
        _uploadCommandBuffer.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);

        var subresourceRange = new VkImageSubresourceRange
        {
            AspectMask = VkImageAspectFlags.ColorBit,
            BaseMipLevel = 0,
            LevelCount = mipChain.Count,
            BaseArrayLayer = 0,
            LayerCount = 1
        };

        _uploadCommandBuffer.PipelineBarrier(
            VkPipelineStageFlags.TopOfPipeBit,
            VkPipelineStageFlags.TransferBit,
            VkDependencyFlags.None,
            [],
            [],
            [
                new VkImageMemoryBarrier
                {
                    SrcAccessMask = VkAccessFlags.None,
                    DstAccessMask = VkAccessFlags.TransferWriteBit,
                    OldLayout = VkImageLayout.Undefined,
                    NewLayout = VkImageLayout.TransferDstOptimal,
                    SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    Image = targetImage,
                    SubresourceRange = subresourceRange
                }
            ]);

        _uploadCommandBuffer.CopyBufferToImage(
            _uploadStagingBuffer,
            targetImage,
            VkImageLayout.TransferDstOptimal,
            copyRegions);

        _uploadCommandBuffer.PipelineBarrier(
            VkPipelineStageFlags.TransferBit,
            VkPipelineStageFlags.FragmentShaderBit,
            VkDependencyFlags.None,
            [],
            [],
            [
                new VkImageMemoryBarrier
                {
                    SrcAccessMask = VkAccessFlags.TransferWriteBit,
                    DstAccessMask = VkAccessFlags.ShaderReadBit,
                    OldLayout = VkImageLayout.TransferDstOptimal,
                    NewLayout = VkImageLayout.ShaderReadOnlyOptimal,
                    SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    Image = targetImage,
                    SubresourceRange = subresourceRange
                }
            ]);

        _uploadCommandBuffer.End();

        _device.ResetFences([_uploadFence]);
        _queue.Submit([], [], [_uploadCommandBuffer], [], _uploadFence);
        _device.WaitForFence(_uploadFence, -1);
    }

    private void StageOrSubmitImageRegionUpload(
        VkImage targetImage,
        int fullWidth,
        int fullHeight,
        ReadOnlySpan<byte> fullRgbaPixels,
        int regionX,
        int regionY,
        int regionWidth,
        int regionHeight,
        bool isInitialFullUpload)
    {
        int x0 = Math.Max(0, regionX);
        int y0 = Math.Max(0, regionY);
        int x1 = Math.Min(fullWidth, regionX + regionWidth);
        int y1 = Math.Min(fullHeight, regionY + regionHeight);
        int rw = x1 - x0;
        int rh = y1 - y0;
        if (rw <= 0 || rh <= 0)
            return;

        int regionBytes = rw * rh * 4;
        nuint baseOffset = (_frameStagingUsedBytes + 3u) & ~3u;
        nuint requiredBytes = (nuint)regionBytes;
        EnsureUploadStagingBuffer(baseOffset + requiredBytes);

        byte* dstPtr = _uploadStagingMappedPtr + baseOffset;
        if (x0 == 0 && rw == fullWidth)
        {
            int srcStart = y0 * fullWidth * 4;
            fullRgbaPixels.Slice(srcStart, regionBytes).CopyTo(new Span<byte>(dstPtr, regionBytes));
        }
        else
        {
            int rowBytes = rw * 4;
            for (int r = 0; r < rh; r++)
            {
                int srcOffset = ((y0 + r) * fullWidth + x0) * 4;
                fullRgbaPixels.Slice(srcOffset, rowBytes).CopyTo(new Span<byte>(dstPtr + r * rowBytes, rowBytes));
            }
        }

        bool discardPrev = isInitialFullUpload && x0 == 0 && y0 == 0 && rw == fullWidth && rh == fullHeight;

        if (_isBuildingRenderFrame)
        {
            _frameStagingUsedBytes = baseOffset + requiredBytes;
            _pendingFrameUploads.Add(new PendingImageRegionUpload(
                targetImage,
                baseOffset,
                x0,
                y0,
                rw,
                rh,
                discardPrev));
            return;
        }

        // Immediate fallback when called outside RenderFrame
        _allocator.FlushAllocation(_uploadStagingAlloc, new ByteSize(baseOffset), new ByteSize(requiredBytes));

        var copyRegion = new VkBufferImageCopy
        {
            BufferOffset = new ByteSize(baseOffset),
            BufferRowLength = 0,
            BufferImageHeight = 0,
            ImageSubresource = new VkImageSubresourceLayers
            {
                AspectMask = VkImageAspectFlags.ColorBit,
                MipLevel = 0,
                BaseArrayLayer = 0,
                LayerCount = 1
            },
            ImageOffset = new VkOffset3D(x0, y0, 0),
            ImageExtent = new VkExtent3D(rw, rh, 1)
        };

        _uploadCommandBuffer.Reset();
        _uploadCommandBuffer.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);

        var subresourceRange = new VkImageSubresourceRange
        {
            AspectMask = VkImageAspectFlags.ColorBit,
            BaseMipLevel = 0,
            LevelCount = 1,
            BaseArrayLayer = 0,
            LayerCount = 1
        };

        _uploadCommandBuffer.PipelineBarrier(
            discardPrev ? VkPipelineStageFlags.TopOfPipeBit : VkPipelineStageFlags.FragmentShaderBit,
            VkPipelineStageFlags.TransferBit,
            VkDependencyFlags.None,
            [],
            [],
            [
                new VkImageMemoryBarrier
                {
                    SrcAccessMask = discardPrev ? VkAccessFlags.None : VkAccessFlags.ShaderReadBit,
                    DstAccessMask = VkAccessFlags.TransferWriteBit,
                    OldLayout = discardPrev ? VkImageLayout.Undefined : VkImageLayout.ShaderReadOnlyOptimal,
                    NewLayout = VkImageLayout.TransferDstOptimal,
                    SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    Image = targetImage,
                    SubresourceRange = subresourceRange
                }
            ]);

        _uploadCommandBuffer.CopyBufferToImage(
            _uploadStagingBuffer,
            targetImage,
            VkImageLayout.TransferDstOptimal,
            [copyRegion]);

        _uploadCommandBuffer.PipelineBarrier(
            VkPipelineStageFlags.TransferBit,
            VkPipelineStageFlags.FragmentShaderBit,
            VkDependencyFlags.None,
            [],
            [],
            [
                new VkImageMemoryBarrier
                {
                    SrcAccessMask = VkAccessFlags.TransferWriteBit,
                    DstAccessMask = VkAccessFlags.ShaderReadBit,
                    OldLayout = VkImageLayout.TransferDstOptimal,
                    NewLayout = VkImageLayout.ShaderReadOnlyOptimal,
                    SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    Image = targetImage,
                    SubresourceRange = subresourceRange
                }
            ]);

        _uploadCommandBuffer.End();

        _device.ResetFences([_uploadFence]);
        _queue.Submit([], [], [_uploadCommandBuffer], [], _uploadFence);
        _device.WaitForFence(_uploadFence, -1);
    }

    private void RecordPendingFrameUploads(CommandBuffer cmd)
    {
        if (_pendingFrameUploads.Count == 0)
            return;

        if (_frameStagingUsedBytes > 0)
        {
            _allocator.FlushAllocation(_uploadStagingAlloc, new ByteSize(0), new ByteSize(_frameStagingUsedBytes));
        }

        var subresourceRange = new VkImageSubresourceRange
        {
            AspectMask = VkImageAspectFlags.ColorBit,
            BaseMipLevel = 0,
            LevelCount = 1,
            BaseArrayLayer = 0,
            LayerCount = 1
        };

        int count = _pendingFrameUploads.Count;
        Span<bool> processed = count <= 64 ? stackalloc bool[count] : new bool[count];
        List<VkBufferImageCopy>? multiRegions = null;

        for (int i = 0; i < count; i++)
        {
            if (processed[i])
                continue;

            var first = _pendingFrameUploads[i];
            processed[i] = true;
            bool discardPrev = first.DiscardPreviousContents;

            // Check if any subsequent uploads in the same frame target the same VkImage
            int extraForSameImage = 0;
            for (int j = i + 1; j < count; j++)
            {
                if (!processed[j] && _pendingFrameUploads[j].Image.Equals(first.Image))
                {
                    extraForSameImage++;
                    if (_pendingFrameUploads[j].DiscardPreviousContents)
                        discardPrev = true;
                }
            }

            cmd.PipelineBarrier(
                discardPrev ? VkPipelineStageFlags.TopOfPipeBit : VkPipelineStageFlags.FragmentShaderBit,
                VkPipelineStageFlags.TransferBit,
                VkDependencyFlags.None,
                [],
                [],
                [
                    new VkImageMemoryBarrier
                    {
                        SrcAccessMask = discardPrev ? VkAccessFlags.None : VkAccessFlags.ShaderReadBit,
                        DstAccessMask = VkAccessFlags.TransferWriteBit,
                        OldLayout = discardPrev ? VkImageLayout.Undefined : VkImageLayout.ShaderReadOnlyOptimal,
                        NewLayout = VkImageLayout.TransferDstOptimal,
                        SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                        DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                        Image = first.Image,
                        SubresourceRange = subresourceRange
                    }
                ]);

            if (extraForSameImage == 0)
            {
                var copyRegion = new VkBufferImageCopy
                {
                    BufferOffset = new ByteSize(first.BufferOffset),
                    BufferRowLength = 0,
                    BufferImageHeight = 0,
                    ImageSubresource = new VkImageSubresourceLayers
                    {
                        AspectMask = VkImageAspectFlags.ColorBit,
                        MipLevel = 0,
                        BaseArrayLayer = 0,
                        LayerCount = 1
                    },
                    ImageOffset = new VkOffset3D(first.X, first.Y, 0),
                    ImageExtent = new VkExtent3D(first.Width, first.Height, 1)
                };

                cmd.CopyBufferToImage(
                    _uploadStagingBuffer,
                    first.Image,
                    VkImageLayout.TransferDstOptimal,
                    [copyRegion]);
            }
            else
            {
                multiRegions ??= new List<VkBufferImageCopy>(extraForSameImage + 1);
                multiRegions.Clear();
                multiRegions.Add(new VkBufferImageCopy
                {
                    BufferOffset = new ByteSize(first.BufferOffset),
                    BufferRowLength = 0,
                    BufferImageHeight = 0,
                    ImageSubresource = new VkImageSubresourceLayers
                    {
                        AspectMask = VkImageAspectFlags.ColorBit,
                        MipLevel = 0,
                        BaseArrayLayer = 0,
                        LayerCount = 1
                    },
                    ImageOffset = new VkOffset3D(first.X, first.Y, 0),
                    ImageExtent = new VkExtent3D(first.Width, first.Height, 1)
                });

                for (int j = i + 1; j < count; j++)
                {
                    if (!processed[j] && _pendingFrameUploads[j].Image.Equals(first.Image))
                    {
                        processed[j] = true;
                        var u = _pendingFrameUploads[j];
                        multiRegions.Add(new VkBufferImageCopy
                        {
                            BufferOffset = new ByteSize(u.BufferOffset),
                            BufferRowLength = 0,
                            BufferImageHeight = 0,
                            ImageSubresource = new VkImageSubresourceLayers
                            {
                                AspectMask = VkImageAspectFlags.ColorBit,
                                MipLevel = 0,
                                BaseArrayLayer = 0,
                                LayerCount = 1
                            },
                            ImageOffset = new VkOffset3D(u.X, u.Y, 0),
                            ImageExtent = new VkExtent3D(u.Width, u.Height, 1)
                        });
                    }
                }

                cmd.CopyBufferToImage(
                    _uploadStagingBuffer,
                    first.Image,
                    VkImageLayout.TransferDstOptimal,
                    multiRegions.ToArray());
            }

            cmd.PipelineBarrier(
                VkPipelineStageFlags.TransferBit,
                VkPipelineStageFlags.FragmentShaderBit,
                VkDependencyFlags.None,
                [],
                [],
                [
                    new VkImageMemoryBarrier
                    {
                        SrcAccessMask = VkAccessFlags.TransferWriteBit,
                        DstAccessMask = VkAccessFlags.ShaderReadBit,
                        OldLayout = VkImageLayout.TransferDstOptimal,
                        NewLayout = VkImageLayout.ShaderReadOnlyOptimal,
                        SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                        DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                        Image = first.Image,
                        SubresourceRange = subresourceRange
                    }
                ]);
        }

        _pendingFrameUploads.Clear();
    }

    public bool TryUpdateDynamicTexture(string key, int width, int height, ReadOnlySpan<byte> rgbaPixels, out MuteGpuTexture texture) =>
        TryUpdateDynamicTextureRegion(key, width, height, rgbaPixels, 0, 0, width, height, out texture);

    public bool TryUpdateDynamicTextureRegion(
        string key,
        int fullWidth,
        int fullHeight,
        ReadOnlySpan<byte> fullRgbaPixels,
        int dirtyX,
        int dirtyY,
        int dirtyWidth,
        int dirtyHeight,
        out MuteGpuTexture texture)
    {
        texture = default;
        if (string.IsNullOrEmpty(key) || fullWidth <= 0 || fullHeight <= 0 || fullRgbaPixels.Length < fullWidth * fullHeight * 4)
            return false;

        string dynKey = "__dyn__:" + key;
        DateTime nowUtc = DateTime.UtcNow;

        if (_textures.TryGetValue(dynKey, out var existing))
        {
            if (existing.GpuTexture.Width == fullWidth && existing.GpuTexture.Height == fullHeight)
            {
                StageOrSubmitImageRegionUpload(
                    existing.Image,
                    fullWidth,
                    fullHeight,
                    fullRgbaPixels,
                    dirtyX,
                    dirtyY,
                    dirtyWidth,
                    dirtyHeight,
                    isInitialFullUpload: false);
                texture = existing.GpuTexture with { LastWriteUtc = nowUtc };
                return true;
            }

            if (!_isBuildingRenderFrame)
                _device.WaitIdle();
            DestroyCachedTexture(existing);
            _textures.Remove(dynKey);
        }

        if (!_isBuildingRenderFrame)
            _device.WaitIdle();

        _allocator.CreateImage(
            new VkImageCreateInfo
            {
                ImageType = VkImageType._2D,
                Format = R8G8B8A8UNorm,
                Extent = new VkExtent3D(fullWidth, fullHeight, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = VkSampleCountFlags._1Bit,
                Tiling = VkImageTiling.Optimal,
                Usage = SampledBit | TransferDstBit,
                SharingMode = VkSharingMode.Exclusive,
                InitialLayout = VkImageLayout.Undefined
            },
            new VmaAllocationCreateInfo { Usage = VmaMemoryUsage.AutoPreferDevice },
            out var img,
            out var alloc,
            out _);

        var view = _device.CreateImageView(new VkImageViewCreateInfo
        {
            Image = img,
            ViewType = VkImageViewType._2D,
            Format = R8G8B8A8UNorm,
            SubresourceRange = new VkImageSubresourceRange
            {
                AspectMask = VkImageAspectFlags.ColorBit,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 1
            }
        }, null);

        StageOrSubmitImageRegionUpload(
            img,
            fullWidth,
            fullHeight,
            fullRgbaPixels,
            0,
            0,
            fullWidth,
            fullHeight,
            isInitialFullUpload: true);

        var texRef = AddTextureOnMainBackend(
            _linearSampler,
            view,
            VkImageLayout.ShaderReadOnlyOptimal);

        texture = new MuteGpuTexture(texRef, fullWidth, fullHeight, nowUtc);
        _textures[dynKey] = new VulkanCachedTexture
        {
            Image = img,
            Allocation = alloc,
            ImageView = view,
            GpuTexture = texture,
            Animation = null,
            MipBuffers = null,
            NextCheckTickMs = long.MaxValue,
            CurrentFrameIndex = 0,
            AnimationOriginTickMs = 0,
            LastSampledTickMs = 0
        };
        return true;
    }

    private bool _pendingStaleFilePrune;

    public void RemoveDynamicTexture(string key)
    {
        if (string.IsNullOrEmpty(key))
            return;
        string dynKey = "__dyn__:" + key;
        if (_textures.Remove(dynKey, out var cached))
        {
            if (!_isBuildingRenderFrame)
                _device.WaitIdle();
            DestroyCachedTexture(cached);
        }
    }

    public void InvalidateTexture(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return;

        string normalized = Path.GetFullPath(fullPath);
        if (_isBuildingRenderFrame)
        {
            if (_textures.TryGetValue(fullPath, out var activeCached))
                activeCached.NextCheckTickMs = 0;
            if (_textures.TryGetValue(normalized, out var activeNorm))
                activeNorm.NextCheckTickMs = 0;
            _pendingStaleFilePrune = true;
            return;
        }

        if (_textures.Remove(fullPath, out var cached))
        {
            _device.WaitIdle();
            DestroyCachedTexture(cached);
            return;
        }

        if (_textures.Remove(normalized, out cached))
        {
            _device.WaitIdle();
            DestroyCachedTexture(cached);
        }
    }

    public void PruneStaleFileTextures()
    {
        foreach (var kv in _textures)
        {
            if (!kv.Key.StartsWith("__dyn__:", StringComparison.Ordinal))
                kv.Value.NextCheckTickMs = 0;
        }

        if (_isBuildingRenderFrame)
        {
            _pendingStaleFilePrune = true;
            return;
        }

        ExecuteStaleFileTexturePrune(needWaitIdle: true);
    }

    private void ExecuteStaleFileTexturePrune(bool needWaitIdle)
    {
        _pendingStaleFilePrune = false;
        long nowMs = Environment.TickCount64;
        List<string>? keysToRemove = null;
        foreach (var kv in _textures)
        {
            if (kv.Key.StartsWith("__dyn__:", StringComparison.Ordinal))
                continue;

            if (File.Exists(kv.Key) && File.GetLastWriteTimeUtc(kv.Key) == kv.Value.GpuTexture.LastWriteUtc)
            {
                kv.Value.NextCheckTickMs = nowMs + HotReloadCheckIntervalMs;
                continue;
            }

            keysToRemove ??= new List<string>();
            keysToRemove.Add(kv.Key);
        }

        if (keysToRemove != null)
        {
            if (needWaitIdle)
                _device.WaitIdle();

            foreach (string k in keysToRemove)
            {
                if (_textures.Remove(k, out var cached))
                    DestroyCachedTexture(cached);
            }
        }
    }

    public void ClearTextureCache()
    {
        if (!_isBuildingRenderFrame)
            _device.WaitIdle();

        List<string>? keysToRemove = null;
        foreach (var kv in _textures)
        {
            if (kv.Key.StartsWith("__dyn__:", StringComparison.Ordinal))
                continue;

            DestroyCachedTexture(kv.Value);
            keysToRemove ??= new List<string>();
            keysToRemove.Add(kv.Key);
        }

        if (keysToRemove != null)
        {
            foreach (string k in keysToRemove)
                _textures.Remove(k);
        }
    }

    private void DestroyCachedTexture(in VulkanCachedTexture cached)
    {
        for (int i = _pendingFrameUploads.Count - 1; i >= 0; i--)
        {
            if (_pendingFrameUploads[i].Image.Equals(cached.Image))
                _pendingFrameUploads.RemoveAt(i);
        }

        RemoveTextureOnMainBackend(cached.GpuTexture.TextureRef);
        _device.DestroyImageView(cached.ImageView, null);
        _allocator.DestroyImage(cached.Image, cached.Allocation);
    }

    public void RenderFrame(Action buildImGuiAction)
    {
        if (_window.FramebufferSize.X <= 0 || _window.FramebufferSize.Y <= 0)
            return;

        _device.WaitForFence(_inFlightFence, -1);

        if (_pendingStaleFilePrune)
        {
            ExecuteStaleFileTexturePrune(needWaitIdle: false);
        }

        if (_window.FramebufferSize.X != _swapchainExtent.Width ||
            _window.FramebufferSize.Y != _swapchainExtent.Height)
        {
            RecreateSwapchainAndDependents();
            if (_window.FramebufferSize.X <= 0 || _window.FramebufferSize.Y <= 0)
                return;
        }

        int imageIndex;
        try
        {
            var acquireResult = _device.AcquireNextImageKHR(
                _swapchain,
                -1,
                _imageAvailableSemaphore,
                default,
                out imageIndex);

            if (acquireResult == VkResult.ErrorOutOfDateKHR)
            {
                RecreateSwapchainAndDependents();
                return;
            }
        }
        catch (VkResultError)
        {
            RecreateSwapchainAndDependents();
            return;
        }

        _device.ResetFences([_inFlightFence]);

        _pendingStageCallback = null;
        _pendingStageWidth = 0;
        _pendingStageHeight = 0;
        _frameStagingUsedBytes = 0;
        _pendingFrameUploads.Clear();
        _isBuildingRenderFrame = true;

        ImDrawDataPtr mainDrawData;
        bool renderOffscreenStage;
        ImDrawDataPtr stageDrawData = default;

        try
        {
            ImGui.SetCurrentContext(_imguiContext);
            _imguiGlfwBackend.NewFrame();
            _imguiVulkanBackend.NewFrame();
            ImGui.NewFrame();
            ImString.SharedStorage.Reset();

            buildImGuiAction();

            ImGui.Render();
            mainDrawData = ImGui.GetDrawData();

            renderOffscreenStage = _pendingStageCallback != null && _hasStageTarget &&
                                   _pendingStageWidth > 0 && _pendingStageHeight > 0;

            // Build offscreen stage draw lists BEFORE recording _commandBuffer so any lazy texture uploads
            // inside _pendingStageCallback execute cleanly first.
            if (renderOffscreenStage)
            {
                _isRenderingOffscreenStage = true;
                ImGui.SetCurrentContext(_stageImGuiContext);
                var stageIo = ImGui.GetIO();
                stageIo.DisplaySize = new float2(_pendingStageWidth, _pendingStageHeight);
                stageIo.DisplayFramebufferScale = new float2(1.0f, 1.0f);
                stageIo.DeltaTime = 1.0f / 60.0f;

                _stageVulkanBackend.NewFrame();
                ImGui.NewFrame();
                ImString.SharedStorage.Reset();

                RecordOffscreenStageWindow(
                    _pendingStageWidth,
                    _pendingStageHeight,
                    _stageContextDialogueFonts.Regular,
                    _pendingStageCallback!);

                ImGui.Render();
                stageDrawData = ImGui.GetDrawData();
                ImGui.SetCurrentContext(_imguiContext);
                _isRenderingOffscreenStage = false;
            }
        }
        finally
        {
            _isBuildingRenderFrame = false;
        }

        _commandBuffer.Reset();
        _commandBuffer.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);
        RecordPendingFrameUploads(_commandBuffer);

        // Pass 1: Render offscreen game stage at exact target resolution (e.g. 640x360, 1280x720, 1920x1080)
        if (renderOffscreenStage)
        {
            ImGui.SetCurrentContext(_stageImGuiContext);
            var stageClearVal = new VkClearValue
            {
                Color = new VkClearColorValue { Float32 = new float4(20.0f / 255.0f, 22.0f / 255.0f, 28.0f / 255.0f, 1.0f) }
            };

            _commandBuffer.BeginRenderPass(
                new VkRenderPassBeginInfo
                {
                    RenderPass = _stageRenderPass,
                    Framebuffer = _stageFramebuffer,
                    RenderArea = new VkRect2D(new VkExtent2D(_pendingStageWidth, _pendingStageHeight)),
                    ClearValueCount = 1,
                    ClearValues = &stageClearVal
                },
                VkSubpassContents.Inline);

            _stageVulkanBackend.RenderDrawData(stageDrawData, _commandBuffer);
            _commandBuffer.EndRenderPass();
            ImGui.SetCurrentContext(_imguiContext);
        }

        // Pass 2: Render Studio IDE & upscaled/1:1 stage texture onto swapchain image
        var clearVal = new VkClearValue
        {
            Color = new VkClearColorValue { Float32 = new float4(0.10f, 0.11f, 0.13f, 1.0f) }
        };

        _commandBuffer.BeginRenderPass(
            new VkRenderPassBeginInfo
            {
                RenderPass = _imguiRenderPass,
                Framebuffer = _imguiFramebuffers[imageIndex],
                RenderArea = new VkRect2D(_swapchainExtent),
                ClearValueCount = 1,
                ClearValues = &clearVal
            },
            VkSubpassContents.Inline);

        _imguiVulkanBackend.RenderDrawData(mainDrawData, _commandBuffer);
        _commandBuffer.EndRenderPass();
        _commandBuffer.End();

        var waitStage = VkPipelineStageFlags.ColorAttachmentOutputBit;
        var renderFinishedSem = _renderFinishedSemaphores[imageIndex];
        _queue.Submit(
            [_imageAvailableSemaphore],
            [waitStage],
            [_commandBuffer],
            [renderFinishedSem],
            _inFlightFence);

        try
        {
            var swapchainCopy = _swapchain;
            int idxCopy = imageIndex;
            var presentResult = _queue.PresentKHR(new VkPresentInfoKHR
            {
                WaitSemaphoreCount = 1,
                WaitSemaphores = &renderFinishedSem,
                SwapchainCount = 1,
                Swapchains = &swapchainCopy,
                ImageIndices = &idxCopy
            });

            if (presentResult is VkResult.ErrorOutOfDateKHR or VkResult.SuboptimalKHR)
            {
                RecreateSwapchainAndDependents();
            }
        }
        catch (VkResultError)
        {
            RecreateSwapchainAndDependents();
        }
    }

    public void Dispose()
    {
        _device.WaitIdle();
        DestroyStageRenderTarget();
        ClearTextureCache();
        DestroyUploadStagingBuffer();

        ImGui.SetCurrentContext(_stageImGuiContext);
        _stageVulkanBackend.Dispose();
        ImGui.DestroyContext(_stageImGuiContext);

        ImGui.SetCurrentContext(_imguiContext);
        _imguiVulkanBackend.Dispose();
        _imguiGlfwBackend.Dispose();
        ImGui.DestroyContext(_imguiContext);

        foreach (var fb in _imguiFramebuffers)
            _device.DestroyFramebuffer(fb, null);
        _device.DestroyRenderPass(_imguiRenderPass, null);
        _device.DestroyRenderPass(_stageRenderPass, null);

        _device.DestroySampler(_stageUpscaleSampler, null);
        _device.DestroySampler(_linearSampler, null);
        _device.DestroyFence(_uploadFence, null);
        _device.DestroyFence(_inFlightFence, null);
        _device.DestroySemaphore(_imageAvailableSemaphore, null);
        foreach (var sem in _renderFinishedSemaphores)
            _device.DestroySemaphore(sem, null);

        _device.DestroyCommandPool(_commandPool, null);

        foreach (var iv in _swapchainImageViews)
            _device.DestroyImageView(iv, null);
        _device.DestroySwapchainKHR(_swapchain, null);

        _device.DestroyVmaAllocator(_allocator);
        _device.Dispose();
        _instance.DestroySurfaceKHR(_surface, null);
        _instance.Dispose();
    }
}
