using System.Buffers.Binary;
using Brutal.SdlApi;
using Brutal.SdlApi.Mixer;

namespace MuteEngine.Runtime.Audio;

public sealed class MuteAudioWaveformData
{
    public required float[] MinPeaks { get; init; }
    public required float[] MaxPeaks { get; init; }
    public required float MaxAbsPeak { get; init; }
    public required int SampleRate { get; init; }
    public required int Channels { get; init; }
    public required long TotalFrames { get; init; }
    public required double DurationSeconds { get; init; }
    public required string FormatSummary { get; init; }
    public DateTime LastWriteTimeUtc { get; init; }
}

public unsafe sealed class MuteAudioWaveformCache
{
    public const int DefaultBucketCount = 256;
    private const int MaxStreamingBlocks = 4096;

    private readonly Dictionary<string, MuteAudioWaveformData> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime WriteTimeUtc, bool SdlMixerInitialized)> _failedDecodes = new(StringComparer.OrdinalIgnoreCase);

    public int CachedCount => _cache.Count;
    public int DecodeAttemptCount { get; private set; }

    public void Clear()
    {
        _cache.Clear();
        _failedDecodes.Clear();
        DecodeAttemptCount = 0;
    }

    public void Invalidate(string fullPath)
    {
        if (!string.IsNullOrWhiteSpace(fullPath))
        {
            string norm = Path.GetFullPath(fullPath);
            _cache.Remove(norm);
            _failedDecodes.Remove(norm);
        }
    }

    public void PruneStale()
    {
        List<string>? staleKeys = null;
        foreach (var kv in _cache)
        {
            bool valid = false;
            try
            {
                if (File.Exists(kv.Key) && File.GetLastWriteTimeUtc(kv.Key) == kv.Value.LastWriteTimeUtc)
                    valid = true;
            }
            catch
            {
                valid = false;
            }

            if (!valid)
            {
                staleKeys ??= new List<string>();
                staleKeys.Add(kv.Key);
            }
        }

        if (staleKeys != null)
        {
            foreach (string k in staleKeys)
                _cache.Remove(k);
            staleKeys.Clear();
        }

        foreach (var kv in _failedDecodes)
        {
            bool valid = false;
            try
            {
                if (File.Exists(kv.Key) && File.GetLastWriteTimeUtc(kv.Key) == kv.Value.WriteTimeUtc)
                    valid = true;
            }
            catch
            {
                valid = false;
            }

            if (!valid)
            {
                staleKeys ??= new List<string>();
                staleKeys.Add(kv.Key);
            }
        }

        if (staleKeys != null)
        {
            foreach (string k in staleKeys)
                _failedDecodes.Remove(k);
        }
    }

    public bool TryGetOrDecode(string fullPath, bool sdlMixerInitialized, out MuteAudioWaveformData? waveform)
    {
        waveform = null;
        if (string.IsNullOrWhiteSpace(fullPath))
            return false;

        string normalized;
        try
        {
            normalized = Path.GetFullPath(fullPath);
        }
        catch
        {
            return false;
        }

        if (!File.Exists(normalized))
        {
            _cache.Remove(normalized);
            _failedDecodes.Remove(normalized);
            return false;
        }

        DateTime writeTimeUtc;
        try
        {
            writeTimeUtc = File.GetLastWriteTimeUtc(normalized);
        }
        catch
        {
            writeTimeUtc = DateTime.MinValue;
        }

        if (_cache.TryGetValue(normalized, out var cached) && cached.LastWriteTimeUtc == writeTimeUtc)
        {
            waveform = cached;
            return true;
        }

        if (_failedDecodes.TryGetValue(normalized, out var failed) &&
            failed.WriteTimeUtc == writeTimeUtc &&
            (!sdlMixerInitialized || failed.SdlMixerInitialized))
        {
            return false;
        }

        DecodeAttemptCount++;

        if (TryDecodeRiffWav(normalized, writeTimeUtc, out var wavData))
        {
            _failedDecodes.Remove(normalized);
            _cache[normalized] = wavData;
            waveform = wavData;
            return true;
        }

        if (sdlMixerInitialized && TryDecodeViaSdlMixer(normalized, writeTimeUtc, out var sdlData))
        {
            _failedDecodes.Remove(normalized);
            _cache[normalized] = sdlData;
            waveform = sdlData;
            return true;
        }

        _failedDecodes[normalized] = (writeTimeUtc, sdlMixerInitialized);
        return false;
    }

    private static bool TryDecodeRiffWav(string fullPath, DateTime writeTimeUtc, out MuteAudioWaveformData data)
    {
        data = null!;
        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return TryDecodeRiffWav(fs, writeTimeUtc, out data);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryDecodeRiffWav(Stream fs, DateTime writeTimeUtc, out MuteAudioWaveformData data)
    {
        data = null!;
        try
        {
            if (fs == null || !fs.CanSeek || fs.Length < 44)
                return false;

            Span<byte> header = stackalloc byte[12];
            if (fs.Read(header) < 12)
                return false;

            // "RIFF" .... "WAVE"
            if (header[0] != (byte)'R' || header[1] != (byte)'I' || header[2] != (byte)'F' || header[3] != (byte)'F' ||
                header[8] != (byte)'W' || header[9] != (byte)'A' || header[10] != (byte)'V' || header[11] != (byte)'E')
            {
                return false;
            }

            ushort audioFormat = 0;
            ushort channels = 0;
            int sampleRate = 0;
            ushort bitsPerSample = 0;
            ushort blockAlign = 0;
            long dataOffset = -1;
            long dataSize = 0;

            Span<byte> chunkHeader = stackalloc byte[8];
            Span<byte> fmtBuf = stackalloc byte[64];

            while (fs.Position + 8 <= fs.Length)
            {
                if (fs.Read(chunkHeader) < 8)
                    break;

                uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader[4..8]);
                long chunkStart = fs.Position;

                bool isFmt = chunkHeader[0] == (byte)'f' && chunkHeader[1] == (byte)'m' &&
                             chunkHeader[2] == (byte)'t' && chunkHeader[3] == (byte)' ';
                bool isData = chunkHeader[0] == (byte)'d' && chunkHeader[1] == (byte)'a' &&
                              chunkHeader[2] == (byte)'t' && chunkHeader[3] == (byte)'a';

                if (isFmt && chunkSize >= 16)
                {
                    int toRead = (int)Math.Min(chunkSize, (uint)fmtBuf.Length);
                    int got = fs.Read(fmtBuf[..toRead]);
                    if (got >= 16)
                    {
                        audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(fmtBuf[0..2]);
                        channels = BinaryPrimitives.ReadUInt16LittleEndian(fmtBuf[2..4]);
                        sampleRate = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmtBuf[4..8]);
                        blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(fmtBuf[12..14]);
                        bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmtBuf[14..16]);

                        // WAVE_FORMAT_EXTENSIBLE (0xFFFE) stores actual format tag in SubFormat first 2 bytes at offset 24
                        if (audioFormat == 0xFFFE && got >= 26)
                        {
                            audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(fmtBuf[24..26]);
                        }
                    }
                }
                else if (isData)
                {
                    dataOffset = chunkStart;
                    dataSize = Math.Min((long)chunkSize, fs.Length - chunkStart);
                    break;
                }

                long nextPos = chunkStart + chunkSize + (chunkSize & 1);
                if (nextPos <= chunkStart || nextPos > fs.Length)
                    break;
                if (fs.Position != nextPos)
                    fs.Position = nextPos;
            }

            // Only handle uncompressed PCM (1) or IEEE Float (3) here; compressed WAVs fall back to SDL3_mixer
            if (dataOffset < 0 || channels == 0 || sampleRate <= 0 ||
                (audioFormat != 1 && audioFormat != 3) ||
                (audioFormat == 1 && bitsPerSample is not (8 or 16 or 24 or 32)) ||
                (audioFormat == 3 && bitsPerSample != 32))
            {
                return false;
            }

            int bytesPerSample = bitsPerSample / 8;
            int frameStride = blockAlign >= channels * bytesPerSample
                ? blockAlign
                : channels * bytesPerSample;
            if (frameStride <= 0)
                return false;

            long totalFrames = dataSize / frameStride;
            float[] minPeaks = new float[DefaultBucketCount];
            float[] maxPeaks = new float[DefaultBucketCount];
            float maxAbs = 0.0f;

            if (totalFrames > 0)
            {
                fs.Position = dataOffset;
                int framesPerChunk = 4096;
                byte[] buffer = new byte[framesPerChunk * frameStride];
                long frameIndex = 0;

                while (frameIndex < totalFrames)
                {
                    long framesRemaining = totalFrames - frameIndex;
                    int wantFrames = (int)Math.Min(framesPerChunk, framesRemaining);
                    int wantBytes = wantFrames * frameStride;
                    int bytesRead = fs.ReadAtLeast(buffer.AsSpan(0, wantBytes), wantBytes, throwOnEndOfStream: false);
                    int gotFrames = bytesRead / frameStride;
                    if (gotFrames <= 0)
                        break;

                    for (int f = 0; f < gotFrames; f++)
                    {
                        int frameOffset = f * frameStride;
                        float mixed = ReadWavFrameMono(buffer, frameOffset, channels, audioFormat, bitsPerSample, bytesPerSample);
                        int bucket = (int)((frameIndex * DefaultBucketCount) / totalFrames);
                        if ((uint)bucket >= DefaultBucketCount)
                            bucket = DefaultBucketCount - 1;

                        if (mixed < minPeaks[bucket])
                            minPeaks[bucket] = mixed;
                        if (mixed > maxPeaks[bucket])
                            maxPeaks[bucket] = mixed;

                        float abs = MathF.Abs(mixed);
                        if (abs > maxAbs)
                            maxAbs = abs;

                        frameIndex++;
                    }
                }
            }

            double durationSeconds = sampleRate > 0 ? (double)totalFrames / sampleRate : 0.0;
            data = new MuteAudioWaveformData
            {
                MinPeaks = minPeaks,
                MaxPeaks = maxPeaks,
                MaxAbsPeak = maxAbs,
                SampleRate = sampleRate,
                Channels = channels,
                TotalFrames = totalFrames,
                DurationSeconds = durationSeconds,
                FormatSummary = BuildFormatSummary(sampleRate, channels, $"WAV {bitsPerSample}-bit"),
                LastWriteTimeUtc = writeTimeUtc
            };
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static float ReadWavFrameMono(
        byte[] buffer,
        int frameOffset,
        int channels,
        ushort audioFormat,
        ushort bitsPerSample,
        int bytesPerSample)
    {
        float sum = 0.0f;
        for (int ch = 0; ch < channels; ch++)
        {
            int off = frameOffset + ch * bytesPerSample;
            float s = 0.0f;
            if (audioFormat == 3 && bitsPerSample == 32)
            {
                s = BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(off, 4));
            }
            else if (bitsPerSample == 8)
            {
                s = (buffer[off] - 128) / 128.0f;
            }
            else if (bitsPerSample == 16)
            {
                short v = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(off, 2));
                s = v / 32768.0f;
            }
            else if (bitsPerSample == 24)
            {
                int v = buffer[off] | (buffer[off + 1] << 8) | ((sbyte)buffer[off + 2] << 16);
                s = v / 8388608.0f;
            }
            else if (bitsPerSample == 32)
            {
                int v = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(off, 4));
                s = v / 2147483648.0f;
            }

            sum += Math.Clamp(s, -1.0f, 1.0f);
        }

        return sum / channels;
    }

    private static bool TryDecodeViaSdlMixer(string fullPath, DateTime writeTimeUtc, out MuteAudioWaveformData data)
    {
        data = null!;
        MixAudioDecoder decoder = default;
        try
        {
            decoder = SdlMixer.CreateAudioDecoder(fullPath, 0);
            if (decoder.Equals(default))
                return false;

            SdlAudioSpec nativeSpec = default;
            decoder.GetFormat(&nativeSpec);

            int channels = Math.Clamp(nativeSpec.channels > 0 ? nativeSpec.channels : 2, 1, 8);
            int sampleRate = nativeSpec.freq > 0 ? nativeSpec.freq : 44100;

            SdlAudioSpec desired = new()
            {
                format = SdlAudioFormat.F32,
                channels = channels,
                freq = sampleRate
            };

            float[] blockMins = new float[MaxStreamingBlocks];
            float[] blockMaxs = new float[MaxStreamingBlocks];
            int blockCount = 0;
            long framesPerBlock = 16;
            long currentBlockFrames = 0;
            float curMin = 0.0f;
            float curMax = 0.0f;
            float maxAbs = 0.0f;
            long totalFrames = 0;

            int chunkFrames = 2048;
            float[] sampleBuf = new float[chunkFrames * channels];

            fixed (float* pSampleBuf = sampleBuf)
            {
                int bufByteLen = sampleBuf.Length * sizeof(float);
                while (true)
                {
                    int decodedBytes = decoder.DecodeAudio(pSampleBuf, bufByteLen, &desired);
                    if (decodedBytes <= 0)
                        break;

                    int decodedFloats = decodedBytes / sizeof(float);
                    int gotFrames = decodedFloats / channels;
                    if (gotFrames <= 0)
                        break;

                    for (int f = 0; f < gotFrames; f++)
                    {
                        float sum = 0.0f;
                        int baseIdx = f * channels;
                        for (int c = 0; c < channels; c++)
                        {
                            sum += Math.Clamp(pSampleBuf[baseIdx + c], -1.0f, 1.0f);
                        }
                        float mixed = sum / channels;

                        if (mixed < curMin)
                            curMin = mixed;
                        if (mixed > curMax)
                            curMax = mixed;

                        float abs = MathF.Abs(mixed);
                        if (abs > maxAbs)
                            maxAbs = abs;

                        currentBlockFrames++;
                        totalFrames++;

                        if (currentBlockFrames >= framesPerBlock)
                        {
                            if (blockCount >= MaxStreamingBlocks)
                            {
                                DecimateBlocksInPlace(blockMins, blockMaxs, ref blockCount, ref framesPerBlock);
                            }

                            blockMins[blockCount] = curMin;
                            blockMaxs[blockCount] = curMax;
                            blockCount++;
                            currentBlockFrames = 0;
                            curMin = 0.0f;
                            curMax = 0.0f;
                        }
                    }
                }
            }

            if (currentBlockFrames > 0)
            {
                if (blockCount >= MaxStreamingBlocks)
                {
                    DecimateBlocksInPlace(blockMins, blockMaxs, ref blockCount, ref framesPerBlock);
                }

                blockMins[blockCount] = curMin;
                blockMaxs[blockCount] = curMax;
                blockCount++;
            }

            float[] minPeaks = new float[DefaultBucketCount];
            float[] maxPeaks = new float[DefaultBucketCount];

            if (blockCount > 0)
            {
                for (int b = 0; b < DefaultBucketCount; b++)
                {
                    int startIdx = (b * blockCount) / DefaultBucketCount;
                    int endIdx = Math.Max(startIdx + 1, ((b + 1) * blockCount) / DefaultBucketCount);
                    endIdx = Math.Min(endIdx, blockCount);

                    float bMin = 0.0f;
                    float bMax = 0.0f;
                    for (int k = startIdx; k < endIdx; k++)
                    {
                        if (blockMins[k] < bMin)
                            bMin = blockMins[k];
                        if (blockMaxs[k] > bMax)
                            bMax = blockMaxs[k];
                    }

                    minPeaks[b] = bMin;
                    maxPeaks[b] = bMax;
                }
            }

            string extTag = Path.GetExtension(fullPath).TrimStart('.').ToUpperInvariant();
            if (string.IsNullOrEmpty(extTag))
                extTag = "AUDIO";

            double durationSeconds = sampleRate > 0 ? (double)totalFrames / sampleRate : 0.0;
            data = new MuteAudioWaveformData
            {
                MinPeaks = minPeaks,
                MaxPeaks = maxPeaks,
                MaxAbsPeak = maxAbs,
                SampleRate = sampleRate,
                Channels = channels,
                TotalFrames = totalFrames,
                DurationSeconds = durationSeconds,
                FormatSummary = BuildFormatSummary(sampleRate, channels, extTag),
                LastWriteTimeUtc = writeTimeUtc
            };
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (!decoder.Equals(default))
            {
                try
                {
                    decoder.Dispose();
                }
                catch
                {
                    // Ignore dispose errors
                }
            }
        }
    }

    private static void DecimateBlocksInPlace(float[] mins, float[] maxs, ref int blockCount, ref long framesPerBlock)
    {
        int half = blockCount / 2;
        for (int i = 0; i < half; i++)
        {
            int src0 = i * 2;
            int src1 = src0 + 1;
            mins[i] = MathF.Min(mins[src0], mins[src1]);
            maxs[i] = MathF.Max(maxs[src0], maxs[src1]);
        }

        blockCount = half;
        framesPerBlock *= 2;
    }

    private static string BuildFormatSummary(int sampleRate, int channels, string codecLabel)
    {
        string rateStr = (sampleRate % 1000 == 0)
            ? $"{sampleRate / 1000} kHz"
            : $"{sampleRate / 1000.0:0.##} kHz";
        string chStr = channels switch
        {
            1 => "Mono",
            2 => "Stereo",
            _ => $"{channels}ch"
        };
        return $"{codecLabel} • {rateStr} • {chStr}";
    }
}
