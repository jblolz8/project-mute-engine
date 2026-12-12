using System.Runtime.InteropServices;
using System.Text;
using Brutal.GlfwApi;
using Brutal.Numerics;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Audio;
using MuteEngine.Runtime.Rendering;

namespace MuteEngine.Player;

public static class Program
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
            Console.Error.WriteLine($"[MutePlayer] Fatal error: {ex.Message}");
            return 1;
        }
    }

    private static int RunMainCore(string[] args)
    {
        var launchConfig = MutePlayerLaunchConfig.Parse(args, AppContext.BaseDirectory);
        var (assetProvider, project, scriptIndex) = launchConfig.OpenProject();

        using (assetProvider)
        {
            string gameId = !string.IsNullOrWhiteSpace(launchConfig.GameIdOverride)
                ? launchConfig.GameIdOverride
                : project.Settings.Title;
            var (dataDir, savesDir) = launchConfig.ResolveStoragePaths(gameId);

            var saveStore = new MuteSaveStore(savesDir);
            var persistentStore = MutePersistentStore.LoadFromDirectory(dataDir);
            var preferences = MutePlayerPreferences.Load(dataDir);
            bool initialSessionFullscreen = launchConfig.ResolveInitialSessionFullscreen(preferences);

            var skin = MutePlayerSkin.Resolve(project);
            byte[]? customFontBytes = skin.TryReadDialogueFontBytes(project, out byte[] loadedFont)
                ? loadedFont
                : null;

            if (!Glfw.Init())
            {
                var code = Glfw.GetError(out var msg);
                throw new InvalidOperationException($"Failed to initialize GLFW: {code}, {msg}");
            }

            using var audio = new MuteAudioService(enableHardwareAudio: !launchConfig.SmokeFrameLimit.HasValue);
            GlfwWindow? window = null;
            IMuteRenderer? renderer = null;

            int2 windowedPos = new(100, 100);
            int2 windowedSize = new(
                Math.Clamp(project.Settings.BaseWidth, 640, 1920),
                Math.Clamp(project.Settings.BaseHeight, 360, 1080));
            bool isWindowFullscreen = false;

            try
            {
                string windowTitle = !string.IsNullOrWhiteSpace(launchConfig.ManifestTitle)
                    ? launchConfig.ManifestTitle
                    : (!string.IsNullOrWhiteSpace(project.Settings.Title) ? project.Settings.Title : "Mute Player");

                (window, renderer) = MuteWindowFactory.CreateWindowAndRenderer(
                    windowTitleBase: windowTitle,
                    initialSize: windowedSize,
                    forceOpenGl: launchConfig.ForceOpenGl,
                    appendBackendToTitle: false,
                    customDialogueFontTtf: customFontBytes,
                    onWindowCreated: win => TryApplyPlayerWindowIcon(win, project, skin));

                void ApplyBorderlessFullscreen(bool enable)
                {
                    if (window == null || isWindowFullscreen == enable)
                        return;

                    try
                    {
                        if (enable)
                        {
                            var monitor = MuteWindowFactory.FindMonitorContainingWindow(window);
                            if (monitor.IsNull())
                                return;

                            var vid = monitor.VideoMode;
                            int2 mPos = monitor.Position;
                            windowedPos = window.Position;
                            windowedSize = window.Size;
                            window.SetAttribute(GlfwWindowAttribute.Decorated, 0);
                            window.Position = mPos;
                            window.Size = new int2(Math.Max(640, vid.Width), Math.Max(360, vid.Height));
                            window.Focus();
                            isWindowFullscreen = true;
                        }
                        else
                        {
                            window.SetAttribute(GlfwWindowAttribute.Decorated, 1);
                            window.Position = windowedPos;
                            window.Size = new int2(Math.Max(640, windowedSize.X), Math.Max(360, windowedSize.Y));
                            window.Focus();
                            isWindowFullscreen = false;
                        }
                    }
                    catch
                    {
                        // Ignore monitor/window attribute errors on headless or disconnected display transitions
                    }
                }

                if (initialSessionFullscreen)
                    ApplyBorderlessFullscreen(true);

                using var playerApp = new MutePlayerApp(
                    window,
                    renderer,
                    audio,
                    project,
                    scriptIndex,
                    saveStore,
                    persistentStore,
                    preferences,
                    clockSeconds: null,
                    onSetFullscreen: ApplyBorderlessFullscreen,
                    initialFullscreenOverride: initialSessionFullscreen);

                int frameCount = 0;
                while (!playerApp.IsQuitRequested && !window.ShouldClose)
                {
                    Glfw.PollEvents();
                    playerApp.StepFrame();
                    frameCount++;

                    if (launchConfig.SmokeFrameLimit is int limit && frameCount >= limit)
                    {
                        Console.WriteLine($"[MutePlayer Smoke Test] PASS: Rendered {frameCount} frames via {renderer.BackendName}.");
                        break;
                    }
                }

                persistentStore.Save();
            }
            finally
            {
                renderer?.Dispose();
                window?.Dispose();
                Glfw.Terminate();
            }
        }

        return 0;
    }

    private static void TryApplyPlayerWindowIcon(GlfwWindow window, MuteProject project, MutePlayerSkin skin)
    {
        if (skin.TryOpenWindowIconStream(project, out Stream? iconStream) && iconStream != null)
        {
            using (iconStream)
            {
                MuteWindowFactory.TryApplyWindowIconFromStream(window, iconStream);
                return;
            }
        }

        string fallbackIcon = Path.Combine(AppContext.BaseDirectory, "assets", "icon_app.webp");
        MuteWindowFactory.TryApplyWindowIconFromFile(window, fallbackIcon);
    }

    private static void WriteCrashReport(Exception ex)
    {
        try
        {
            string logPath = Path.Combine(Path.GetTempPath(), "mute_player_crash.log");
            var sb = new StringBuilder();
            sb.AppendLine("=== Mute Player Crash Report ===");
            sb.AppendLine($"Timestamp (UTC): {DateTime.UtcNow:O}");
            sb.AppendLine(ex.ToString());
            sb.AppendLine();
            File.AppendAllText(logPath, sb.ToString());
        }
        catch
        {
            // Ignore crash-log write failures
        }
    }
}
