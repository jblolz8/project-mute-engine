using System.Buffers.Binary;
using MuteEngine.Core.Packaging;
using MuteEngine.Core.Project;
using MuteEngine.Studio.Assets;
using MuteEngine.Runtime.Audio;

namespace MuteEngine.Tests;

public sealed class AudioServiceAndWaveformVfsTests
{
    [Fact]
    public void MuteAudioService_ImplicitProjectProvider_IdempotentSetProvider_Isolation_AndMpakWavDuration()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            // Arrange: populate sample project + edge-case audio files, pack to .mpak, then delete source folder
            string projDir = Path.Combine(tempRoot, "project");
            var proj = MuteProject.CreateNew(projDir, "VfsAudioTest");
            MuteSampleAssetGenerator.PopulateSampleAssetsIfMissing(proj);
            File.WriteAllBytes(Path.Combine(proj.BgmDirectory, "empty.wav"), Array.Empty<byte>());
            File.WriteAllBytes(
                Path.Combine(proj.SfxDirectory, "corrupt.ogg"),
                new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x00 });

            string mpakPath = Path.Combine(tempRoot, "game.mpak");
            string passphrase = proj.Settings.ArchivePassphrase;
            MuteArchivePacker.PackProject(proj, mpakPath);
            Directory.Delete(projDir, recursive: true);

            string outsideWav = Path.Combine(tempRoot, "outside.wav");
            File.WriteAllBytes(outsideWav, CreatePcm16MonoWav(sampleRate: 8000, frameCount: 8000, frequencyHz: 440.0));

            using var provider = MpakMuteAssetProvider.Open(mpakPath, passphrase);
            var mpakProject = MuteProject.LoadFromAssetProvider(provider);

            using var audio = new MuteAudioService(enableHardwareAudio: false);

            // Act & Assert (Implicit Project Provider without calling SetAssetProvider)
            Assert.Null(audio.AssetProvider);

            audio.IsMuted = true;
            audio.SyncStageAudio(mpakProject, "rain_loop", "chair");
            Assert.True(audio.IsBgmPlaying);
            Assert.Equal("rain_loop", audio.CurrentBgmKey);
            Assert.Equal(1, audio.BgmSwitchCount);
            Assert.Equal(0, audio.SfxPlayCount);

            audio.IsMuted = false;
            audio.SyncStageAudio(mpakProject, "rain_loop", "chair");
            Assert.Equal(1, audio.SfxPlayCount);
            Assert.Equal("chair", audio.LastPlayedSfxKey);

            audio.PruneStaleCache(mpakProject);
            Assert.True(audio.IsBgmPlaying);

            audio.SyncStageAudio(mpakProject, "empty", "corrupt");
            Assert.True(audio.IsBgmPlaying);
            Assert.Equal(2, audio.SfxPlayCount);

            // Act & Assert (Explicit Provider Binding, VFS Isolation, Idempotent SetAssetProvider, & WAV Duration)
            audio.SetAssetProvider(provider);

            Assert.False(audio.PlayAudition(outsideWav));
            Assert.False(audio.PlayAudition("   "));
            Assert.False(audio.PlayAudition("mpak://../secret.wav"));

            Assert.True(audio.PlayAudition("assets/bgm/empty.wav", 0.0));
            Assert.Equal(0.0, audio.GetAuditionPositionSeconds("assets/bgm/empty.wav", 0.0));

            Assert.True(audio.PlayAudition(mpakProject.ResolvedAssetPaths["bgm.rain_loop"], 0.0));
            audio.SetAssetProvider(provider); // Same reference: must be an idempotent no-op
            Assert.True(audio.IsAuditioning);

            Assert.False(audio.TogglePlayPauseAudition("assets/bgm/rain_loop.wav"));
            Assert.True(audio.IsAuditionPaused);

            audio.SeekAuditionNormalized("assets/bgm/rain_loop.wav", 0.5f, knownDurationSeconds: 0.0);
            double seekPos = audio.GetAuditionPositionSeconds("mpak://assets/bgm/rain_loop.wav", 0.0);
            Assert.InRange(seekPos, 0.70, 0.80);

            audio.AuditionLoop = false;
            audio.ResumeAudition();
            audio.Update(1.0);
            Assert.False(audio.IsAuditioning);
        }
        finally
        {
            DeleteDirectoryIfExists(tempRoot);
        }
    }

    [Fact]
    public void MuteAudioService_ArchiveAuditionSeekPause_StalePrune_ProviderSwap_AndDoubleDispose()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            // Arrange: create two archives with distinct rain_loop.wav lengths (1.5s vs 0.5s) and chair.wav only in A
            string dirA = Path.Combine(tempRoot, "projA");
            var projDiskA = MuteProject.CreateNew(dirA, "ArchiveA");
            File.WriteAllBytes(
                Path.Combine(projDiskA.BgmDirectory, "rain_loop.wav"),
                CreatePcm16MonoWav(sampleRate: 16000, frameCount: 24000, frequencyHz: 330.0));
            File.WriteAllBytes(
                Path.Combine(projDiskA.SfxDirectory, "chair.wav"),
                CreatePcm16MonoWav(sampleRate: 16000, frameCount: 4800, frequencyHz: 220.0));
            string mpakPathA = Path.Combine(tempRoot, "a.mpak");
            string passphraseA = projDiskA.Settings.ArchivePassphrase;
            MuteArchivePacker.PackProject(projDiskA, mpakPathA);
            Directory.Delete(dirA, recursive: true);

            string dirB = Path.Combine(tempRoot, "projB");
            var projDiskB = MuteProject.CreateNew(dirB, "ArchiveB");
            File.WriteAllBytes(
                Path.Combine(projDiskB.BgmDirectory, "rain_loop.wav"),
                CreatePcm16MonoWav(sampleRate: 16000, frameCount: 8000, frequencyHz: 440.0));
            string mpakPathB = Path.Combine(tempRoot, "b.mpak");
            string passphraseB = projDiskB.Settings.ArchivePassphrase;
            MuteArchivePacker.PackProject(projDiskB, mpakPathB);
            Directory.Delete(dirB, recursive: true);

            using var providerA = MpakMuteAssetProvider.Open(mpakPathA, passphraseA);
            var projA = MuteProject.LoadFromAssetProvider(providerA);
            using var providerB = MpakMuteAssetProvider.Open(mpakPathB, passphraseB);
            var projB = MuteProject.LoadFromAssetProvider(providerB);

            using var audio = new MuteAudioService(enableHardwareAudio: false);

            // Act & Assert: providerA stage sync + audition state machine
            audio.SetAssetProvider(providerA);
            audio.SyncStageAudio(projA, "rain_loop", "chair");
            Assert.True(audio.IsBgmPlaying);
            Assert.Equal(1, audio.SfxPlayCount);

            Assert.True(audio.PlayAudition("assets/bgm/rain_loop.wav", 0.1));
            Assert.Equal("mpak://assets/bgm/rain_loop.wav", audio.AuditioningFilePath);
            Assert.False(audio.IsBgmPlaying);
            Assert.Null(audio.CurrentBgmKey);
            Assert.True(audio.IsAuditionActivelyPlaying);

            audio.SeekAuditionNormalized("mpak://assets/bgm/rain_loop.wav", 0.5f, 0.0);
            Assert.InRange(audio.GetAuditionPositionSeconds("mpak://assets/bgm/rain_loop.wav", 0.0), 0.70, 0.80);

            audio.PauseAudition();
            audio.Update(10.0);
            Assert.True(audio.IsAuditionPaused);
            Assert.True(audio.IsAuditioning);
            Assert.InRange(audio.GetAuditionPositionSeconds("mpak://assets/bgm/rain_loop.wav", 0.0), 0.70, 0.80);

            Assert.True(audio.TogglePlayPauseAudition("assets/bgm/rain_loop.wav"));
            audio.AuditionLoop = false;
            audio.Update(2.0);
            Assert.False(audio.IsAuditioning);

            // Act & Assert: fallback to implicit project provider + stale prune on mismatched length in projB
            audio.SetAssetProvider(null);
            audio.SyncStageAudio(projA, "rain_loop", null);
            Assert.True(audio.IsBgmPlaying);

            audio.PruneStaleCache(projB);
            Assert.False(audio.IsBgmPlaying);
            Assert.Null(audio.CurrentBgmKey);

            // Act & Assert: swap to providerB + missing SFX + shorter 0.5s WAV completion + double dispose
            audio.SetAssetProvider(providerB);
            int sfxBeforeB = audio.SfxPlayCount;
            audio.SyncStageAudio(projB, "rain_loop", "chair");
            Assert.True(audio.IsBgmPlaying);
            Assert.Equal(sfxBeforeB, audio.SfxPlayCount);

            Assert.True(audio.PlayAudition("assets/bgm/rain_loop.wav", 0.0));
            audio.AuditionLoop = false;
            audio.Update(0.6);
            Assert.False(audio.IsAuditioning);

            audio.Dispose();
            audio.Dispose();
            Assert.False(audio.IsBgmPlaying);
            Assert.False(audio.IsAuditioning);
        }
        finally
        {
            DeleteDirectoryIfExists(tempRoot);
        }
    }

    [Fact]
    public void MuteAudioService_AndRiffWaveform_MpakSoak_CapsTimeWrapDriftAndMultiChunkBuckets()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            // Arrange: generate 6 BGM and 6 SFX WAVs including a 10,000-frame (1.0s @ 10kHz) multi-chunk bgm0.wav
            string projDir = Path.Combine(tempRoot, "soak_project");
            var proj = MuteProject.CreateNew(projDir, "SoakArchive");

            byte[] bgm0DiskBytes = CreatePcm16MonoWav(sampleRate: 10000, frameCount: 10000, frequencyHz: 440.0);
            File.WriteAllBytes(Path.Combine(proj.BgmDirectory, "bgm0.wav"), bgm0DiskBytes);

            for (int i = 1; i < 6; i++)
            {
                File.WriteAllBytes(
                    Path.Combine(proj.BgmDirectory, $"bgm{i}.wav"),
                    CreatePcm16MonoWav(sampleRate: 8000, frameCount: 4000 + i * 500, frequencyHz: 220.0 + i * 55.0));
            }

            for (int i = 0; i < 6; i++)
            {
                File.WriteAllBytes(
                    Path.Combine(proj.SfxDirectory, $"sfx{i}.wav"),
                    CreatePcm16MonoWav(sampleRate: 8000, frameCount: 1200 + i * 300, frequencyHz: 500.0 + i * 80.0));
            }

            string mpakPath = Path.Combine(tempRoot, "soak.mpak");
            string passphrase = proj.Settings.ArchivePassphrase;
            MuteArchivePacker.PackProject(proj, mpakPath);
            Directory.Delete(projDir, recursive: true);

            using var provider = MpakMuteAssetProvider.Open(mpakPath, passphrase);
            var mpakProject = MuteProject.LoadFromAssetProvider(provider);

            // Act & Assert 1: RIFF waveform parity across archive stream vs pre-pack disk WAV bytes
            using var archiveStream = provider.OpenRead("assets/bgm/bgm0.wav");
            Assert.True(MuteAudioWaveformCache.TryDecodeRiffWav(archiveStream, DateTime.UnixEpoch, out var archiveWf));

            using var diskStream = new MemoryStream(bgm0DiskBytes, writable: false);
            Assert.True(MuteAudioWaveformCache.TryDecodeRiffWav(diskStream, DateTime.UnixEpoch, out var diskWf));

            Assert.Equal(10_000L, archiveWf.TotalFrames);
            Assert.True(Math.Abs(archiveWf.DurationSeconds - 1.0) < 1e-9);
            Assert.Equal(MuteAudioWaveformCache.DefaultBucketCount, archiveWf.MinPeaks.Length);
            Assert.Equal(MuteAudioWaveformCache.DefaultBucketCount, archiveWf.MaxPeaks.Length);

            for (int b = 0; b < MuteAudioWaveformCache.DefaultBucketCount; b++)
            {
                Assert.Equal(
                    BitConverter.SingleToInt32Bits(diskWf.MinPeaks[b]),
                    BitConverter.SingleToInt32Bits(archiveWf.MinPeaks[b]));
                Assert.Equal(
                    BitConverter.SingleToInt32Bits(diskWf.MaxPeaks[b]),
                    BitConverter.SingleToInt32Bits(archiveWf.MaxPeaks[b]));
            }

            // Act & Assert 2: Two independent seeded runs must stay bounded, drift-free, and bit-identical
            SoakRunResult run1 = ExecuteSeededSoak(provider, mpakProject);
            SoakRunResult run2 = ExecuteSeededSoak(provider, mpakProject);

            Assert.Equal(run1.BgmSwitchCount, run2.BgmSwitchCount);
            Assert.Equal(run1.SfxPlayCount, run2.SfxPlayCount);
            Assert.Equal(run1.CurrentBgmKey, run2.CurrentBgmKey);
            Assert.Equal(run1.LastPlayedSfxKey, run2.LastPlayedSfxKey);
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(run1.PostLoopPositionSeconds),
                BitConverter.DoubleToInt64Bits(run2.PostLoopPositionSeconds));
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(run1.QuarterSeekPositionSeconds),
                BitConverter.DoubleToInt64Bits(run2.QuarterSeekPositionSeconds));
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(run1.EndSeekPositionSeconds),
                BitConverter.DoubleToInt64Bits(run2.EndSeekPositionSeconds));
        }
        finally
        {
            DeleteDirectoryIfExists(tempRoot);
        }
    }

    [Fact]
    public void MuteAudioService_DegenerateNaNAndInfinityInputs_KeepVolumeAndPositionFinite()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            // Arrange
            string projDir = Path.Combine(tempRoot, "degenerate_proj");
            var proj = MuteProject.CreateNew(projDir, "DegenerateAudioTest");
            File.WriteAllBytes(
                Path.Combine(proj.BgmDirectory, "tone.wav"),
                CreatePcm16MonoWav(sampleRate: 8000, frameCount: 8000, frequencyHz: 440.0));
            File.WriteAllBytes(
                Path.Combine(proj.BgmDirectory, "nonwav.ogg"),
                new byte[] { 0x4F, 0x67, 0x67, 0x53, 0x00 });

            string mpakPath = Path.Combine(tempRoot, "degenerate.mpak");
            string passphrase = proj.Settings.ArchivePassphrase;
            MuteArchivePacker.PackProject(proj, mpakPath);
            Directory.Delete(projDir, recursive: true);

            using var provider = MpakMuteAssetProvider.Open(mpakPath, passphrase);
            using var audio = new MuteAudioService(enableHardwareAudio: false);
            audio.SetAssetProvider(provider);

            // Act & Assert: Volume clamps negatives/infinity and resists NaN
            audio.Volume = -0.5f;
            Assert.Equal(0.0f, audio.Volume);

            audio.Volume = float.PositiveInfinity;
            Assert.Equal(1.0f, audio.Volume);

            audio.Volume = float.NaN;
            Assert.True(float.IsFinite(audio.Volume) && audio.Volume is >= 0.0f and <= 1.0f);
            Assert.True(float.IsFinite(audio.EffectiveGain));

            // Act & Assert: Degenerate startSeconds and SeekAuditionNormalized keep position finite
            audio.PlayAudition("assets/bgm/tone.wav", double.NaN);
            double toneNaNPos = audio.GetAuditionPositionSeconds("assets/bgm/tone.wav", 0.0);
            Assert.True(double.IsFinite(toneNaNPos) && toneNaNPos >= 0.0);

            audio.PlayAudition("assets/bgm/nonwav.ogg", double.PositiveInfinity);
            double nonWavInfPos = audio.GetAuditionPositionSeconds("assets/bgm/nonwav.ogg", 0.0);
            Assert.True(double.IsFinite(nonWavInfPos));

            audio.SeekAuditionNormalized("assets/bgm/tone.wav", float.NaN, knownDurationSeconds: 2.0);
            double seekNaNPos = audio.GetAuditionPositionSeconds("assets/bgm/tone.wav", 2.0);
            Assert.True(double.IsFinite(seekNaNPos));

            // Act & Assert: Degenerate Update deltas keep looping audition position finite and non-negative
            audio.AuditionLoop = true;
            audio.PlayAudition("assets/bgm/tone.wav", 0.0);
            audio.Update(double.PositiveInfinity);
            audio.Update(double.NaN);
            audio.Update(-1.0);
            double postUpdatePos = audio.GetAuditionPositionSeconds("assets/bgm/tone.wav", 0.0);
            Assert.True(double.IsFinite(postUpdatePos) && postUpdatePos >= 0.0);
        }
        finally
        {
            DeleteDirectoryIfExists(tempRoot);
        }
    }

    private static SoakRunResult ExecuteSeededSoak(IMuteAssetProvider provider, MuteProject mpakProject)
    {
        var rng = new Random(9001);
        using var audio = new MuteAudioService(enableHardwareAudio: false);
        audio.SetAssetProvider(provider);

        for (int step = 0; step < 500; step++)
        {
            string? desiredBgm = rng.Next(7) == 6 ? null : $"bgm{rng.Next(6)}";
            string? triggerSfx = rng.Next(4) == 3 ? null : $"sfx{rng.Next(6)}";
            audio.Volume = (float)rng.NextDouble();
            audio.IsMuted = rng.Next(10) == 0;
            audio.SyncStageAudio(mpakProject, desiredBgm, triggerSfx);

            if ((step + 1) % 50 == 0)
            {
                audio.PruneStaleCache(mpakProject);
            }
        }

        int bgmSwitchCount = audio.BgmSwitchCount;
        int sfxPlayCount = audio.SfxPlayCount;
        string? currentBgmKey = audio.CurrentBgmKey;
        string? lastPlayedSfxKey = audio.LastPlayedSfxKey;

        audio.IsMuted = false;
        audio.AuditionLoop = true;
        Assert.True(audio.PlayAudition("assets/bgm/bgm0.wav", 0.0));

        double loopPos = 0.0;
        for (int frame = 0; frame < 1200; frame++)
        {
            audio.Update(1.0 / 60.0);
            loopPos = audio.GetAuditionPositionSeconds("assets/bgm/bgm0.wav", 0.0);
            Assert.True(!double.IsNaN(loopPos) && !double.IsInfinity(loopPos) && loopPos >= 0.0 && loopPos < 1.0);
        }

        Assert.True(Math.Min(loopPos, 1.0 - loopPos) < 1e-6);

        audio.AuditionLoop = false;

        audio.SeekAuditionNormalized("assets/bgm/bgm0.wav", -0.5f, 0.0);
        Assert.Equal(0.0, audio.GetAuditionPositionSeconds("assets/bgm/bgm0.wav", 0.0));

        audio.SeekAuditionNormalized("assets/bgm/bgm0.wav", 0.0f, 0.0);
        Assert.Equal(0.0, audio.GetAuditionPositionSeconds("assets/bgm/bgm0.wav", 0.0));

        audio.SeekAuditionNormalized("assets/bgm/bgm0.wav", 0.25f, 0.0);
        double quarterPos = audio.GetAuditionPositionSeconds("assets/bgm/bgm0.wav", 0.0);
        Assert.InRange(quarterPos, 0.249, 0.251);

        audio.SeekAuditionNormalized("assets/bgm/bgm0.wav", 1.0f, 0.0);
        double endPos = audio.GetAuditionPositionSeconds("assets/bgm/bgm0.wav", 0.0);
        Assert.Equal(1.0, endPos);

        audio.SeekAuditionNormalized("assets/bgm/bgm0.wav", 2.5f, 0.0);
        Assert.Equal(1.0, audio.GetAuditionPositionSeconds("assets/bgm/bgm0.wav", 0.0));

        return new SoakRunResult(
            bgmSwitchCount,
            sfxPlayCount,
            currentBgmKey,
            lastPlayedSfxKey,
            loopPos,
            quarterPos,
            endPos);
    }

    private sealed record SoakRunResult(
        int BgmSwitchCount,
        int SfxPlayCount,
        string? CurrentBgmKey,
        string? LastPlayedSfxKey,
        double PostLoopPositionSeconds,
        double QuarterSeekPositionSeconds,
        double EndSeekPositionSeconds);

    private static byte[] CreatePcm16MonoWav(int sampleRate, int frameCount, double frequencyHz)
    {
        int dataBytes = frameCount * sizeof(short);
        byte[] wav = new byte[44 + dataBytes];
        Span<byte> span = wav;

        "RIFF"u8.CopyTo(span[0..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..8], (uint)(36 + dataBytes));
        "WAVE"u8.CopyTo(span[8..12]);

        "fmt "u8.CopyTo(span[12..16]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..20], 16u);
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..22], 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..24], 1); // Mono
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..28], (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..32], (uint)(sampleRate * sizeof(short)));
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..34], sizeof(short));
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..36], 16);

        "data"u8.CopyTo(span[36..40]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..44], (uint)dataBytes);

        for (int i = 0; i < frameCount; i++)
        {
            double t = (double)i / sampleRate;
            double ramp = frameCount > 1 ? 0.25 + 0.75 * ((double)i / (frameCount - 1)) : 1.0;
            double signal = Math.Sin(2.0 * Math.PI * frequencyHz * t) * ramp;
            short sample = (short)Math.Clamp(Math.Round(signal * short.MaxValue), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(span[(44 + i * 2)..(46 + i * 2)], sample);
        }

        return wav;
    }

    private static string CreateTempRoot() =>
        Path.Combine(Path.GetTempPath(), "mute_audio_vfs_tests_" + Guid.NewGuid().ToString("N"));

    private static void DeleteDirectoryIfExists(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }
}
