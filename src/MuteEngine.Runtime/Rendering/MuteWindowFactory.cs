using Brutal;
using Brutal.GlfwApi;
using Brutal.Numerics;
using Brutal.VulkanApi;

namespace MuteEngine.Runtime.Rendering;

/// <summary>
/// Shared GLFW window + dual Vulkan 1.3 / OpenGL 4.1 Core renderer factory and window icon helper
/// used by both Mute Studio and Mute Player.
/// </summary>
public static unsafe class MuteWindowFactory
{
    public static (GlfwWindow Window, IMuteRenderer Renderer) CreateWindowAndRenderer(
        string windowTitleBase,
        int2 initialSize,
        bool forceOpenGl,
        bool appendBackendToTitle = false,
        byte[]? customDialogueFontTtf = null,
        Action<GlfwWindow>? onWindowCreated = null)
    {
        GlfwWindow? window = null;
        IMuteRenderer? renderer = null;

        bool useVulkan = !forceOpenGl && Glfw.VulkanSupported();
        if (useVulkan)
        {
            try
            {
                _ = Vulkan.GetInstanceProcAddr;
                Glfw.DefaultWindowHints();
                Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
                Glfw.WindowHint(GlfwWindowHint.Resizable, Glfw.Constants.GLFW_TRUE);

                string title = appendBackendToTitle ? $"{windowTitleBase} (Vulkan)" : windowTitleBase;
                window = Glfw.CreateWindow(new GlfwWindow.CreateInfo
                {
                    Title = title,
                    Size = initialSize
                });
                onWindowCreated?.Invoke(window);
                renderer = new VulkanMuteRenderer(window, customDialogueFontTtf);
                return (window, renderer);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MuteEngine] Vulkan initialization failed ({ex.Message}); falling back to OpenGL...");
                renderer?.Dispose();
                window?.Dispose();
                renderer = null;
                window = null;
            }
        }

        Glfw.DefaultWindowHints();
        Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_OPENGL_API);
        Glfw.WindowHint(GlfwWindowHint.ContextVersionMajor, 4);
        Glfw.WindowHint(GlfwWindowHint.ContextVersionMinor, 1);
        Glfw.WindowHint(GlfwWindowHint.OpenGlProfile, Glfw.Constants.GLFW_OPENGL_CORE_PROFILE);
        Glfw.WindowHint(GlfwWindowHint.Resizable, Glfw.Constants.GLFW_TRUE);

        if (Platform.IsMacOS)
            Glfw.WindowHint(GlfwWindowHint.OpenGlForwardCompat, 1);

        string glTitle = appendBackendToTitle ? $"{windowTitleBase} (OpenGL)" : windowTitleBase;
        window = Glfw.CreateWindow(new GlfwWindow.CreateInfo
        {
            Title = glTitle,
            Size = initialSize
        });
        onWindowCreated?.Invoke(window);
        renderer = new OpenGlMuteRenderer(window, customDialogueFontTtf);
        return (window, renderer);
    }

    public static void TryApplyWindowIconFromFile(GlfwWindow window, string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath))
            return;

        try
        {
            if (MuteImageDecoder.TryDecodeRgba32(iconPath, out byte[] rgbaPixels, out int width, out int height))
            {
                TryApplyWindowIconFromRgba(window, rgbaPixels, width, height);
            }
        }
        catch
        {
            // Ignore window icon errors on headless or unsupported platforms
        }
    }

    public static void TryApplyWindowIconFromStream(GlfwWindow window, Stream? stream)
    {
        if (stream == null)
            return;

        try
        {
            if (MuteImageDecoder.TryDecodeRgba32(stream, out byte[] rgbaPixels, out int width, out int height))
            {
                TryApplyWindowIconFromRgba(window, rgbaPixels, width, height);
            }
        }
        catch
        {
            // Ignore window icon errors on headless or unsupported platforms
        }
    }

    public static void TryApplyWindowIconFromRgba(GlfwWindow window, byte[] rgbaPixels, int width, int height)
    {
        if (width <= 0 || height <= 0 || rgbaPixels.Length < width * height * 4)
            return;

        try
        {
            fixed (byte* pPixels = rgbaPixels)
            {
                var img = new GlfwImage
                {
                    Width = width,
                    Height = height,
                    Pixels = pPixels
                };
                Glfw.PInvoke.SetWindowIcon(window, 1, &img);
            }
        }
        catch
        {
            // Ignore window icon errors on headless or unsupported platforms
        }
    }

    public static GlfwMonitor FindMonitorContainingWindow(GlfwWindow window)
    {
        int2 pos = window.Position;
        int2 size = window.Size;
        int cx = pos.X + size.X / 2;
        int cy = pos.Y + size.Y / 2;

        var monitors = Glfw.GetMonitors();
        for (int i = 0; i < monitors.Length; i++)
        {
            var m = monitors[i];
            if (m.IsNull())
                continue;
            int2 mp = m.Position;
            var vid = m.VideoMode;
            if (cx >= mp.X && cx < mp.X + vid.Width &&
                cy >= mp.Y && cy < mp.Y + vid.Height)
            {
                return m;
            }
        }

        return Glfw.PrimaryMonitor;
    }
}
