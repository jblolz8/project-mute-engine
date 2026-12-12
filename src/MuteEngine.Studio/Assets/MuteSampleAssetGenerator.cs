using System.Runtime.InteropServices;
using System.Text;
using Brutal.Numerics;
using MuteEngine.Core.Project;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Studio.Assets;

public static class MuteSampleAssetGenerator
{
    public static void PopulateSampleAssetsIfMissing(MuteProject project)
    {
        project.EnsureFolderStructure();

        // 1. Sample Background: assets/bg/classroom.png (640x360 stylized dusk classroom window)
        string classroomBg = Path.Combine(project.BackgroundsDirectory, "classroom.png");
        if (!File.Exists(classroomBg))
        {
            WriteClassroomBackgroundPng(classroomBg, 640, 360);
        }

        // 2. Sample Sprites:
        //    assets/sprites/mina/annoyed.png
        //    assets/sprites/mina/smirk.png
        //    assets/sprites/mute/neutral.png
        string minaDir = Path.Combine(project.SpritesDirectory, "mina");
        Directory.CreateDirectory(minaDir);
        string minaAnnoyed = Path.Combine(minaDir, "annoyed.png");
        if (!File.Exists(minaAnnoyed))
        {
            WriteCharacterSpritePng(minaAnnoyed, 300, 480, new byte4(225, 95, 110, 255), isSmirk: false, isAnnoyed: true);
        }

        string minaSmirk = Path.Combine(minaDir, "smirk.png");
        if (!File.Exists(minaSmirk))
        {
            WriteCharacterSpritePng(minaSmirk, 300, 480, new byte4(235, 115, 125, 255), isSmirk: true, isAnnoyed: false);
        }

        string muteDir = Path.Combine(project.SpritesDirectory, "mute");
        Directory.CreateDirectory(muteDir);
        string muteNeutral = Path.Combine(muteDir, "neutral.png");
        if (!File.Exists(muteNeutral))
        {
            WriteCharacterSpritePng(muteNeutral, 300, 480, new byte4(95, 175, 225, 255), isSmirk: false, isAnnoyed: false);
        }

        // 3. Sample Audio: assets/bgm/rain_loop.wav and assets/sfx/chair.wav
        string rainBgm = Path.Combine(project.BgmDirectory, "rain_loop.wav");
        if (!File.Exists(rainBgm))
        {
            WriteSampleWav(rainBgm, sampleRate: 22050, durationSeconds: 1.5f, isRainAmbience: true);
        }

        string chairSfx = Path.Combine(project.SfxDirectory, "chair.wav");
        if (!File.Exists(chairSfx))
        {
            WriteSampleWav(chairSfx, sampleRate: 22050, durationSeconds: 0.35f, isRainAmbience: false);
        }

        project.RefreshAssetRegistry();
    }

    private static void WriteClassroomBackgroundPng(string path, int width, int height)
    {
        var pixels = new byte4[width * height];
        for (int y = 0; y < height; y++)
        {
            float v = (float)y / height;
            for (int x = 0; x < width; x++)
            {
                float u = (float)x / width;

                // Moody rainy classroom gradient with window panes & rain streaks
                byte r = (byte)Math.Clamp(26 + v * 28, 0, 255);
                byte g = (byte)Math.Clamp(34 + v * 36, 0, 255);
                byte b = (byte)Math.Clamp(52 + v * 48, 0, 255);

                // Window light frames on left/center
                bool inWindowX = (u > 0.08f && u < 0.42f) || (u > 0.48f && u < 0.82f);
                bool inWindowY = v > 0.10f && v < 0.68f;
                bool isMullion = MathF.Abs(u - 0.25f) < 0.008f || MathF.Abs(u - 0.65f) < 0.008f || MathF.Abs(v - 0.39f) < 0.012f;

                if (inWindowX && inWindowY && !isMullion)
                {
                    r = (byte)Math.Clamp(48 + (1.0f - v) * 40, 0, 255);
                    g = (byte)Math.Clamp(68 + (1.0f - v) * 55, 0, 255);
                    b = (byte)Math.Clamp(98 + (1.0f - v) * 70, 0, 255);

                    // Subtle diagonal rain streaks
                    int rainHash = ((x + y * 3) * 2654435761u).GetHashCode();
                    if ((rainHash & 127) == 0)
                    {
                        r = (byte)Math.Min(255, r + 45);
                        g = (byte)Math.Min(255, g + 55);
                        b = (byte)Math.Min(255, b + 65);
                    }
                }
                else if (v > 0.72f)
                {
                    // Warm dark wood desks
                    r = (byte)(38 + (x % 32 == 0 ? 8 : 0));
                    g = 28;
                    b = 24;
                }

                pixels[y * width + x] = new byte4(r, g, b, 255);
            }
        }

        WriteRgbaPng(path, width, height, MemoryMarshal.AsBytes(pixels.AsSpan()));
    }

    private static void WriteCharacterSpritePng(string path, int width, int height, byte4 accentColor, bool isSmirk, bool isAnnoyed)
    {
        var pixels = new byte4[width * height];
        float cx = width * 0.5f;
        float headCy = height * 0.24f;
        float headRadius = width * 0.20f;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float dx = x - cx;
                float dyHead = y - headCy;
                float distHead = MathF.Sqrt(dx * dx + dyHead * dyHead);

                // Shoulders / Coat silhouette
                float torsoHalfWidth = width * 0.16f + MathF.Max(0, (y - height * 0.36f) * 0.25f);
                bool inTorso = y >= height * 0.36f && MathF.Abs(dx) <= Math.Min(width * 0.40f, torsoHalfWidth);
                bool inHead = distHead <= headRadius;
                bool inHairHalo = distHead <= headRadius * 1.16f && (dyHead < headRadius * 0.35f || MathF.Abs(dx) > headRadius * 0.65f);

                if (inHead)
                {
                    // Face skin tone with soft outline
                    byte4 col = distHead > headRadius * 0.92f
                        ? new byte4(35, 28, 34, 255)
                        : new byte4(242, 222, 210, 255);

                    // Hair bangs
                    if (dyHead < -headRadius * 0.18f)
                    {
                        col = accentColor;
                    }

                    // Eyes
                    float eyeY = headCy - headRadius * 0.02f;
                    float leftEyeX = cx - headRadius * 0.36f;
                    float rightEyeX = cx + headRadius * 0.36f;
                    if (MathF.Abs(y - eyeY) < 6 && (MathF.Abs(x - leftEyeX) < 8 || MathF.Abs(x - rightEyeX) < 8))
                    {
                        col = new byte4(32, 28, 38, 255);
                    }

                    // Eyebrows (slanted inward for annoyed, arched for smirk, flat for neutral)
                    float browOffset = isAnnoyed ? MathF.Abs(dx) * 0.22f : (isSmirk && dx > 0 ? -4.0f : 0.0f);
                    float browY = eyeY - 14.0f + browOffset;
                    if (MathF.Abs(y - browY) < 2.8f && (MathF.Abs(x - leftEyeX) < 12 || MathF.Abs(x - rightEyeX) < 12))
                    {
                        col = new byte4(45, 32, 40, 255);
                    }

                    // Mouth
                    float mouthY = headCy + headRadius * 0.42f;
                    if (isSmirk)
                    {
                        float smirkCurve = mouthY - (dx * 0.18f);
                        if (MathF.Abs(dx) < 16 && MathF.Abs(y - smirkCurve) < 2.5f)
                            col = new byte4(48, 30, 38, 255);
                    }
                    else if (isAnnoyed)
                    {
                        float frownCurve = mouthY + (dx * dx) * 0.015f;
                        if (MathF.Abs(dx) < 15 && MathF.Abs(y - frownCurve) < 2.5f)
                            col = new byte4(48, 30, 38, 255);
                    }
                    else
                    {
                        if (MathF.Abs(dx) < 12 && MathF.Abs(y - mouthY) < 2.2f)
                            col = new byte4(48, 30, 38, 255);
                    }

                    pixels[y * width + x] = col;
                }
                else if (inHairHalo)
                {
                    pixels[y * width + x] = new byte4(
                        (byte)(accentColor.R * 0.78f),
                        (byte)(accentColor.G * 0.78f),
                        (byte)(accentColor.B * 0.78f),
                        255);
                }
                else if (inTorso)
                {
                    bool isLapel = MathF.Abs(dx) < 18 && y < height * 0.68f;
                    pixels[y * width + x] = isLapel
                        ? accentColor
                        : new byte4(46, 50, 62, 255);
                }
                else
                {
                    pixels[y * width + x] = new byte4(0, 0, 0, 0);
                }
            }
        }

        WriteRgbaPng(path, width, height, MemoryMarshal.AsBytes(pixels.AsSpan()));
    }

    private static void WriteRgbaPng(string path, int width, int height, ReadOnlySpan<byte> rgbaBytes)
    {
        using var img = Image.LoadPixelData<Rgba32>(rgbaBytes, width, height);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        img.Save(fs, new PngEncoder
        {
            ColorType = PngColorType.RgbWithAlpha,
            CompressionLevel = PngCompressionLevel.BestSpeed
        });
    }

    private static void WriteSampleWav(string path, int sampleRate, float durationSeconds, bool isRainAmbience)
    {
        int numSamples = (int)(sampleRate * durationSeconds);
        short[] pcm = new short[numSamples];
        var rng = new Random(1337);
        float prev = 0f;

        for (int i = 0; i < numSamples; i++)
        {
            float t = (float)i / sampleRate;
            float sample;
            if (isRainAmbience)
            {
                // Soft low-passed pink-ish rain noise
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                prev = prev * 0.88f + white * 0.12f;
                sample = prev * 0.18f;
            }
            else
            {
                // Short low thud / chair scrape
                float env = MathF.Exp(-t * 10.0f);
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0) * 0.35f;
                float thud = MathF.Sin(2.0f * MathF.PI * 115.0f * t) * 0.65f;
                sample = (noise + thud) * env * 0.4f;
            }

            pcm[i] = (short)Math.Clamp(sample * short.MaxValue, short.MinValue, short.MaxValue);
        }

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);

        int dataBytes = numSamples * sizeof(short);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);               // PCM chunk size
        bw.Write((short)1);         // AudioFormat = 1 (PCM)
        bw.Write((short)1);         // NumChannels = 1 (Mono)
        bw.Write(sampleRate);       // SampleRate
        bw.Write(sampleRate * 2);   // ByteRate
        bw.Write((short)2);         // BlockAlign
        bw.Write((short)16);        // BitsPerSample
        bw.Write("data"u8);
        bw.Write(dataBytes);
        bw.Write(MemoryMarshal.AsBytes(pcm.AsSpan()));
    }
}
