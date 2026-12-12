using System.Runtime.InteropServices;
using System.Text;
using Brutal;
using Brutal.GlfwApi;
using Brutal.Numerics;
using Brutal.VulkanApi;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Studio.Assets;
using MuteEngine.Studio.Audio;
using MuteEngine.Studio.Editor;
using MuteEngine.Studio.Rendering;

namespace MuteEngine.Studio;

public static unsafe class Program
{
    private const int AttachParentProcess = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    public static int Main(string[] args)
    {
        if (args.Length > 0 && OperatingSystem.IsWindows())
        {
            try
            {
                AttachConsole(AttachParentProcess);
            }
            catch
            {
                // Ignore if no parent console exists
            }
        }

        try
        {
            return RunMainCore(args);
        }
        catch (Exception ex)
        {
            WriteCrashReport(ex);
            throw;
        }
    }

    public static string WriteCrashReport(Exception ex, string? customDirectory = null)
    {
        try
        {
            string targetDir = !string.IsNullOrWhiteSpace(customDirectory)
                ? Path.GetFullPath(customDirectory)
                : Settings.MuteStudioSettings.GetProductionUserDataDirectory();

            Directory.CreateDirectory(targetDir);
            string logPath = Path.Combine(targetDir, "crash.log");

            var sb = new StringBuilder();
            sb.AppendLine("=== Mute Engine Studio Crash Report ===");
            sb.AppendLine($"Timestamp (UTC): {DateTime.UtcNow:O}");
            sb.AppendLine($"OS: {Environment.OSVersion}");
            sb.AppendLine($".NET Runtime: {Environment.Version}");
            sb.AppendLine("Exception:");
            sb.AppendLine(ex.ToString());
            sb.AppendLine();

            File.AppendAllText(logPath, sb.ToString());
            return logPath;
        }
        catch
        {
            try
            {
                string fallbackPath = Path.Combine(Path.GetTempPath(), "mute_engine_crash.log");
                File.AppendAllText(fallbackPath, ex.ToString() + Environment.NewLine);
                return fallbackPath;
            }
            catch
            {
                return string.Empty;
            }
        }
    }

    private static int RunMainCore(string[] args)
    {
        bool forceOpenGl = args.Contains("--opengl");
        bool smokeWindow = args.Contains("--smoke-window");
        bool stressTest = args.Contains("--stress-test");
        string? projectArg = args.FirstOrDefault(a => !a.StartsWith('-'));

        string? stressTempDir = null;
        string? smokeSettingsTempDir = null;
        Settings.MuteStudioSettings studioSettings;
        MuteProject initialProject;
        if (stressTest)
        {
            stressTempDir = Path.Combine(Path.GetTempPath(), "mute_gpu_stress_" + Guid.NewGuid().ToString("N")[..8]);
            studioSettings = Settings.MuteStudioSettings.Load(stressTempDir);
            initialProject = MuteProject.LoadOrCreate(stressTempDir);
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(initialProject);
        }
        else if (smokeWindow)
        {
            smokeSettingsTempDir = Path.Combine(Path.GetTempPath(), "mute_smoke_settings_" + Guid.NewGuid().ToString("N")[..8]);
            studioSettings = Settings.MuteStudioSettings.Load(smokeSettingsTempDir);
            string targetDir = !string.IsNullOrWhiteSpace(projectArg)
                ? projectArg
                : Path.Combine(FindRepositoryRoot(), "samples", "MuteSampleProject");
            initialProject = Directory.Exists(targetDir)
                ? MuteProject.LoadExisting(targetDir)
                : MuteProject.CreateNew(targetDir);
        }
        else
        {
            studioSettings = Settings.MuteStudioSettings.Load();
            string defaultSampleProjectDir = Path.Combine(
                FindRepositoryRoot(),
                "samples",
                "MuteSampleProject");

            if (!string.IsNullOrWhiteSpace(projectArg))
            {
                initialProject = Directory.Exists(projectArg)
                    ? MuteProject.LoadExisting(projectArg)
                    : MuteProject.CreateNew(projectArg);
            }
            else if (!string.IsNullOrWhiteSpace(studioSettings.LastProjectPath) &&
                     Directory.Exists(studioSettings.LastProjectPath))
            {
                initialProject = MuteProject.LoadExisting(studioSettings.LastProjectPath);
            }
            else
            {
                if (Directory.Exists(defaultSampleProjectDir))
                {
                    initialProject = MuteProject.LoadExisting(defaultSampleProjectDir);
                }
                else
                {
                    try
                    {
                        initialProject = MuteProject.CreateNew(defaultSampleProjectDir);
                    }
                    catch
                    {
                        string fallbackDir = Path.Combine(
                            Settings.MuteStudioSettings.GetProductionUserDataDirectory(),
                            "MuteSampleProject");
                        initialProject = MuteProject.LoadOrCreate(fallbackDir);
                    }
                }
            }
        }

        if (!Glfw.Init())
        {
            var code = Glfw.GetError(out var msg);
            throw new InvalidOperationException($"Failed to initialize GLFW: {code}, {msg}");
        }

        using var audio = new MuteAudioService(enableHardwareAudio: !smokeWindow);
        GlfwWindow? window = null;
        IMuteRenderer? renderer = null;

        try
        {
            bool useVulkan = !forceOpenGl && Glfw.VulkanSupported();
            if (useVulkan)
            {
                try
                {
                    _ = Vulkan.GetInstanceProcAddr;
                    Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_NO_API);
                    Glfw.WindowHint(GlfwWindowHint.Resizable, Glfw.Constants.GLFW_TRUE);

                    window = Glfw.CreateWindow(new GlfwWindow.CreateInfo
                    {
                        Title = "Mute Engine - Visual Novel Studio (Vulkan)",
                        Size = new int2(1480, 860)
                    });
                    TryApplyWindowIcon(window);

                    renderer = new VulkanMuteRenderer(window);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[MuteEngine] Vulkan initialization failed ({ex.Message}); falling back to OpenGL...");
                    renderer?.Dispose();
                    window?.Dispose();
                    renderer = null;
                    window = null;
                    useVulkan = false;
                }
            }

            if (!useVulkan || renderer == null || window == null)
            {
                Glfw.DefaultWindowHints();
                Glfw.WindowHint(GlfwWindowHint.ClientApi, Glfw.Constants.GLFW_OPENGL_API);
                Glfw.WindowHint(GlfwWindowHint.ContextVersionMajor, 4);
                Glfw.WindowHint(GlfwWindowHint.ContextVersionMinor, 1);
                Glfw.WindowHint(GlfwWindowHint.OpenGlProfile, Glfw.Constants.GLFW_OPENGL_CORE_PROFILE);
                Glfw.WindowHint(GlfwWindowHint.Resizable, Glfw.Constants.GLFW_TRUE);

                if (Platform.IsMacOS)
                    Glfw.WindowHint(GlfwWindowHint.OpenGlForwardCompat, 1);

                window = Glfw.CreateWindow(new GlfwWindow.CreateInfo
                {
                    Title = "Mute Engine - Visual Novel Studio (OpenGL)",
                    Size = new int2(1480, 860)
                });
                TryApplyWindowIcon(window);

                renderer = new OpenGlMuteRenderer(window);
            }

            using var studioApp = new MuteStudioApp(
                window,
                renderer,
                audio,
                initialProject,
                enableNativeDialogs: !smokeWindow && !stressTest,
                settings: studioSettings);

            int frameCount = 0;
            while (!studioApp.IsQuitRequested)
            {
                Glfw.PollEvents();

                if (window.ShouldClose && !studioApp.IsQuitRequested)
                {
                    window.ShouldClose = false;
                    studioApp.RequestCloseApplication();
                    if (studioApp.IsQuitRequested)
                        break;
                }

                if (stressTest)
                {
                    RunStressBotStep(frameCount, window, studioApp, audio);
                }

                studioApp.StepFrame();
                frameCount++;

                if (smokeWindow && frameCount >= 5)
                {
                    Console.WriteLine($"[MuteEngine Studio Smoke Test] PASS: Rendered {frameCount} frames via {renderer.BackendName} + Dear ImGui cleanly!");
                    break;
                }

                if (stressTest && frameCount >= 60)
                {
                    Console.WriteLine($"[MuteEngine GPU & UI Stress Bot] PASS: Executed {frameCount} interactive stress frames on {renderer.BackendName} with 0 crashes!");
                    break;
                }
            }
        }
        finally
        {
            renderer?.Dispose();
            window?.Dispose();
            Glfw.Terminate();

            if (stressTempDir != null)
            {
                try
                {
                    if (Directory.Exists(stressTempDir))
                        Directory.Delete(stressTempDir, recursive: true);
                }
                catch
                {
                    // Ignore temp cleanup error
                }
            }

            if (smokeSettingsTempDir != null)
            {
                try
                {
                    if (Directory.Exists(smokeSettingsTempDir))
                        Directory.Delete(smokeSettingsTempDir, recursive: true);
                }
                catch
                {
                    // Ignore temp cleanup error
                }
            }
        }

        return 0;
    }

    private static void RunStressBotStep(int frame, GlfwWindow window, MuteStudioApp app, MuteAudioService audio)
    {
        switch (frame)
        {
            case 2:
                // Scrub down through every beat in the starter script
                for (int i = 0; i < 16; i++)
                    app.EnqueueKey(GlfwKey.Down);
                break;
            case 5:
                // Type lone '*' and partial directives (exact crash regression scenario)
                app.EnqueueKey(GlfwKey.Enter);
                app.EnqueueChar('*');
                break;
            case 6:
                // Autocomplete while inside '*'
                app.EnqueueKey(GlfwKey.Tab);
                app.EnqueueChar('*');
                app.EnqueueChar(' ');
                app.EnqueueText("\"Testing live GPU typing!\"");
                break;
            case 10:
                // Type `mina *` and `**`
                app.EnqueueKey(GlfwKey.Enter);
                app.EnqueueText("mina *");
                break;
            case 12:
                app.EnqueueText("expression.smirk* \" Smirk beat.\" *");
                break;
            case 14:
                app.EnqueueChar('*');
                break;
            case 18:
                // Dynamic window resize to stress Vulkan swapchain recreation & OpenGL viewport
                window.Size = new int2(1024, 620);
                app.SetSplitterRatios(0.35f, 0.40f, 0.70f);
                break;
            case 24:
                window.Size = new int2(1360, 800);
                app.SetSplitterRatios(0.65f, 0.75f, 0.45f);
                app.SetPreviewResolution(Settings.MutePreviewResolution.P360);
                app.SetPreviewCrispUi(false);
                audio.IsMuted = true;
                break;
            case 27:
                app.SetPreviewScaleMode(Settings.MutePreviewScaleMode.OneToOne);
                app.SetPreviewResolution(Settings.MutePreviewResolution.P1080);
                app.SetPreviewCrispUi(true);
                break;
            case 30:
                app.SetPreviewScaleMode(Settings.MutePreviewScaleMode.Fit);
                app.SetPreviewResolution(Settings.MutePreviewResolution.P480);
                audio.IsMuted = false;
                app.SaveActiveProject();
                break;
            case 32:
            {
                app.SetPreviewResolution(Settings.MutePreviewResolution.ProjectBase);
                app.ProjectDirectory.SetFilterQuery("mina");
                string dropDir = app.SelectedDirectoryRelative;
                app.ProjectDirectory.SelectSingle(app.Project, "assets/bg/classroom.png", ref dropDir);
                app.SelectedDirectoryRelative = dropDir;
                break;
            }
            case 33:
            {
                app.ProjectDirectory.SetFilterQuery(string.Empty);
                string dropDir = app.SelectedDirectoryRelative;
                app.ProjectDirectory.SelectSingle(app.Project, "assets/bgm/rain_loop.wav", ref dropDir);
                app.SelectedDirectoryRelative = dropDir;
                app.FormatActiveScript();
                app.ProjectDirectory.CollapseAll(app.Project);
                break;
            }
            case 34:
            {
                app.ProjectDirectory.ExpandAll();
                app.FileInspector.IsExpanded = false;
                string dropDir = app.SelectedDirectoryRelative;
                app.ProjectDirectory.SelectSingle(app.Project, "scripts/main.mscript", ref dropDir);
                app.SelectedDirectoryRelative = dropDir;
                app.ProjectDirectory.BeginInlineRename("scripts/main.mscript");
                break;
            }
            case 35:
                app.FileInspector.IsExpanded = true;
                app.ProjectDirectory.CancelInlineRename();
                // Close all open tabs and type while 0 tabs are open
                while (app.Tabs.Count > 0)
                    app.CloseTabAt(0);
                app.EnqueueChar('*');
                app.EnqueueKey(GlfwKey.Backspace);
                app.EnqueueKey(GlfwKey.Down);
                break;
            case 40:
                // Re-open main.mscript and scrub up/down
                string mainScript = Path.Combine(app.Project.ScriptsDirectory, "main.mscript");
                app.OpenOrFocusScriptTab(mainScript);
                for (int i = 0; i < 10; i++)
                    app.EnqueueKey(GlfwKey.Up);
                break;
            case 46:
                // Exercise Play Live, stage click advance, Fullscreen Play Live, and Esc return to Code Inspect on GPU
                app.StartPlayLive();
                break;
            case 49:
                app.HandleStageCanvasClick();
                app.EnterFullscreenPlayLive();
                break;
            case 53:
                app.EnqueueKey(GlfwKey.Escape);
                break;
            case 56:
            {
                // Exercise Art Studio full dynamic upload on GPU
                app.SwitchWorkspaceTab(Editor.Modals.MuteWorkspaceTab.ArtStudio);
                app.ArtStudio.CreateNewArtTab(app.Project, "assets/sprites/gpu_stress.mart", 256, 256, transparentBackground: true, saveImmediately: false);
                break;
            }
            case 57:
            {
                // Exercise Art Studio partial dirty-rect GPU upload (batched Vulkan staging / OpenGL glTexSubImage2D)
                if (app.ArtStudio.ActiveTab is { } artTab && artTab.Document.GetActiveLayer() is { } layer)
                {
                    var bounds = MuteEngine.Core.Art.MuteArtRasterizer.StampBrushDabWithBounds(
                        layer.PixelsRgba,
                        artTab.Document.Width,
                        artTab.Document.Height,
                        96.5f,
                        112.5f,
                        app.ArtStudio.ActiveBrushPreset,
                        1.0f,
                        255,
                        90,
                        40,
                        isEraser: false);
                    artTab.MarkEditedRegion(bounds, layer.Id, dirtyThumbnail: false);
                }
                break;
            }
            case 58:
            {
                // Second partial GPU upload + thumbnail refresh
                if (app.ArtStudio.ActiveTab is { } artTab && artTab.Document.GetActiveLayer() is { } layer)
                {
                    var bounds = MuteEngine.Core.Art.MuteArtRasterizer.DrawEllipseShapeWithBounds(
                        layer.PixelsRgba,
                        artTab.Document.Width,
                        artTab.Document.Height,
                        new float2(30, 30),
                        new float2(180, 160),
                        MuteEngine.Core.Art.MuteShapeDrawMode.StrokeOnly,
                        3.0f,
                        80,
                        200,
                        255,
                        1.0f,
                        isEraser: false);
                    artTab.MarkEditedRegion(bounds, layer.Id, dirtyThumbnail: true);
                }
                break;
            }
            case 59:
                // Open Project Settings modal & render final frame with modal open
                app.SwitchWorkspaceTab(Editor.Modals.MuteWorkspaceTab.StoryWriting);
                app.TriggerProjectSettingsModal();
                break;
        }
    }

    private static void TryApplyWindowIcon(GlfwWindow window)
    {
        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "assets", "icon_app.webp");
            if (!File.Exists(iconPath))
            {
                iconPath = Path.Combine(FindRepositoryRoot(), "assets", "icon_app.webp");
            }

            if (File.Exists(iconPath) &&
                MuteImageDecoder.TryDecodeRgba32(iconPath, out byte[] rgbaPixels, out int width, out int height) &&
                width > 0 && height > 0 && rgbaPixels.Length >= width * height * 4)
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
        }
        catch
        {
            // Ignore window icon errors on headless or unsupported platforms
        }
    }

    private static string FindRepositoryRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "ProjectMuteEngine.sln")) ||
                File.Exists(Path.Combine(dir, "Directory.Build.props")))
            {
                return dir;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }

        string baseSamples = Path.Combine(AppContext.BaseDirectory, "samples", "MuteSampleProject");
        if (Directory.Exists(baseSamples))
            return AppContext.BaseDirectory;

        return AppContext.BaseDirectory;
    }
}
