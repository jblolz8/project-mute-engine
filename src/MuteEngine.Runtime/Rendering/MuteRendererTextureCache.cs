namespace MuteEngine.Runtime.Rendering;

using Brutal.ImGuiApi;
using MuteEngine.Core.Project;

public delegate bool MuteTryGetFileLastWriteUtc(string fullPath, out DateTime lastWriteUtc);
public delegate bool MuteTryDecodeImage(string fullPath, out MuteDecodedImage decoded);

/// <summary>
/// Backend-specific GPU texture allocation, upload, and retirement hooks used by
/// <see cref="MuteRendererTextureCache{THandle}"/>.
/// </summary>
public interface IMuteTextureCacheBackend<THandle>
{
    bool TryCreateFileTexture(
        IReadOnlyList<MuteMipLevel> mipChain,
        out THandle handle,
        out ImTextureRef textureRef);

    void UpdateFileTextureMipChain(
        THandle handle,
        IReadOnlyList<MuteMipLevel> mipChain);

    bool TryCreateDynamicTexture(
        int width,
        int height,
        ReadOnlySpan<byte> rgbaPixels,
        out THandle handle,
        out ImTextureRef textureRef);

    void UpdateDynamicTextureRegion(
        THandle handle,
        int fullWidth,
        int fullHeight,
        ReadOnlySpan<byte> fullRgbaPixels,
        int dirtyX,
        int dirtyY,
        int dirtyWidth,
        int dirtyHeight);

    void OnBeforeRetireBatch(bool isBuildingRenderFrame, bool gpuAlreadyIdle) { }

    void RetireTexture(THandle handle, bool isBuildingRenderFrame, bool gpuAlreadyIdle);
}

/// <summary>
/// Shared headless-testable texture cache, hot-reload, animated mip-chain stepping,
/// dynamic texture region upload, and deferred stale-file pruning coordinator used by
/// both Vulkan 1.3 and OpenGL 4.1 Core renderers.
/// </summary>
public sealed class MuteRendererTextureCache<THandle>
{
    public const long HotReloadCheckIntervalMs = 1500;
    public const long AnimationRestartGapMs = 250;
    public const string DynamicTextureKeyPrefix = "__dyn__:";

    private sealed class CachedTexture
    {
        public required THandle Handle { get; init; }
        public required MuteGpuTexture GpuTexture { get; set; }
        public required MuteDecodedImage? Animation { get; init; }
        public required List<MuteMipLevel>? MipBuffers { get; init; }
        public required long NextCheckTickMs { get; set; }
        public int CurrentFrameIndex { get; set; }
        public long AnimationOriginTickMs { get; set; }
        public long LastSampledTickMs { get; set; }
        public bool ForceInvalidate { get; set; }
    }

    private readonly IMuteTextureCacheBackend<THandle> _backend;
    private readonly Func<long> _clockMs;
    private readonly Func<DateTime> _utcNow;
    private readonly MuteTryGetFileLastWriteUtc _fileStatProvider;
    private readonly MuteTryDecodeImage _imageDecoder;
    private readonly Dictionary<string, CachedTexture> _textures = new(StringComparer.OrdinalIgnoreCase);

    private IMuteAssetProvider? _assetProvider;
    private bool _pendingStaleFilePrune;

    public IMuteAssetProvider? AssetProvider => _assetProvider;
    public bool IsBuildingRenderFrame { get; set; }
    public bool HasPendingStaleFilePrune => _pendingStaleFilePrune;
    public int CachedCount => _textures.Count;

    public MuteRendererTextureCache(
        IMuteTextureCacheBackend<THandle> backend,
        Func<long>? clockMs = null,
        Func<DateTime>? utcNow = null,
        MuteTryGetFileLastWriteUtc? fileStatProvider = null,
        MuteTryDecodeImage? imageDecoder = null,
        IMuteAssetProvider? assetProvider = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _clockMs = clockMs ?? (static () => Environment.TickCount64);
        _utcNow = utcNow ?? (static () => DateTime.UtcNow);
        _fileStatProvider = fileStatProvider ?? DefaultTryGetFileLastWriteUtc;
        _imageDecoder = imageDecoder ?? MuteImageDecoder.TryDecodeImage;
        _assetProvider = assetProvider;
    }

    public void SetAssetProvider(IMuteAssetProvider? assetProvider, bool clearFileCache = true)
    {
        if (ReferenceEquals(_assetProvider, assetProvider))
            return;

        _assetProvider = assetProvider;
        if (clearFileCache)
            ClearTextureCache();
    }

    public bool TryGetOrLoadTexture(string fullPath, out MuteGpuTexture texture)
    {
        texture = default;
        if (string.IsNullOrWhiteSpace(fullPath) ||
            fullPath.StartsWith(DynamicTextureKeyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string cacheKey = _assetProvider != null ? TryNormalizePath(fullPath) : fullPath;
        long nowMs = _clockMs();

        if (_textures.TryGetValue(cacheKey, out var cached))
        {
            bool stillValid = true;
            if (cached.ForceInvalidate || nowMs >= cached.NextCheckTickMs)
            {
                if (!cached.ForceInvalidate &&
                    TryStatTexture(cacheKey, out var currentWriteUtc) &&
                    currentWriteUtc == cached.GpuTexture.LastWriteUtc)
                {
                    cached.NextCheckTickMs = IsImmutableArchiveProvider ? long.MaxValue : nowMs + HotReloadCheckIntervalMs;
                }
                else
                {
                    _textures.Remove(cacheKey);
                    _backend.OnBeforeRetireBatch(IsBuildingRenderFrame, gpuAlreadyIdle: false);
                    _backend.RetireTexture(cached.Handle, IsBuildingRenderFrame, gpuAlreadyIdle: false);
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
                        _backend.UpdateFileTextureMipChain(cached.Handle, cached.MipBuffers);
                        cached.CurrentFrameIndex = nextFrame;
                    }
                }

                texture = cached.GpuTexture;
                return true;
            }
        }

        if (!TryStatTexture(cacheKey, out var lastWriteUtc))
            return false;

        if (!TryDecodeTexture(cacheKey, out var decoded) ||
            decoded.Width <= 0 ||
            decoded.Height <= 0 ||
            decoded.Frames.Length == 0)
        {
            return false;
        }

        int width = decoded.Width;
        int height = decoded.Height;
        var mipChain = MuteImageDecoder.BuildAlphaWeightedMipChain(decoded.Frames[0].Rgba, width, height);

        if (!_backend.TryCreateFileTexture(mipChain, out var handle, out var texRef))
            return false;

        texture = new MuteGpuTexture(texRef, width, height, lastWriteUtc, decoded.Frames.Length, decoded.TotalDurationMs);
        _textures[cacheKey] = new CachedTexture
        {
            Handle = handle,
            GpuTexture = texture,
            Animation = decoded.IsAnimated ? decoded : null,
            MipBuffers = decoded.IsAnimated ? mipChain : null,
            NextCheckTickMs = IsImmutableArchiveProvider ? long.MaxValue : nowMs + HotReloadCheckIntervalMs,
            CurrentFrameIndex = 0,
            AnimationOriginTickMs = nowMs,
            LastSampledTickMs = nowMs
        };
        return true;
    }

    public bool TryUpdateDynamicTexture(
        string key,
        int width,
        int height,
        ReadOnlySpan<byte> rgbaPixels,
        out MuteGpuTexture texture) =>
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
        if (string.IsNullOrEmpty(key) ||
            fullWidth <= 0 ||
            fullHeight <= 0 ||
            (long)fullWidth * fullHeight * 4L > fullRgbaPixels.Length)
        {
            return false;
        }

        string dynKey = DynamicTextureKeyPrefix + key;
        DateTime nowUtc = _utcNow();

        if (_textures.TryGetValue(dynKey, out var existing))
        {
            if (existing.GpuTexture.Width == fullWidth && existing.GpuTexture.Height == fullHeight)
            {
                int x0 = Math.Clamp(dirtyX, 0, fullWidth);
                int y0 = Math.Clamp(dirtyY, 0, fullHeight);
                int x1 = (int)Math.Clamp((long)dirtyX + dirtyWidth, 0L, fullWidth);
                int y1 = (int)Math.Clamp((long)dirtyY + dirtyHeight, 0L, fullHeight);
                int rw = x1 - x0;
                int rh = y1 - y0;

                if (rw > 0 && rh > 0)
                {
                    _backend.UpdateDynamicTextureRegion(
                        existing.Handle,
                        fullWidth,
                        fullHeight,
                        fullRgbaPixels,
                        x0,
                        y0,
                        rw,
                        rh);
                }

                var updated = existing.GpuTexture with { LastWriteUtc = nowUtc };
                existing.GpuTexture = updated;
                texture = updated;
                return true;
            }

            _textures.Remove(dynKey);
            _backend.OnBeforeRetireBatch(IsBuildingRenderFrame, gpuAlreadyIdle: false);
            _backend.RetireTexture(existing.Handle, IsBuildingRenderFrame, gpuAlreadyIdle: false);
        }

        if (!_backend.TryCreateDynamicTexture(fullWidth, fullHeight, fullRgbaPixels, out var handle, out var texRef))
            return false;

        texture = new MuteGpuTexture(texRef, fullWidth, fullHeight, nowUtc);
        _textures[dynKey] = new CachedTexture
        {
            Handle = handle,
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

    public void RemoveDynamicTexture(string key)
    {
        if (string.IsNullOrEmpty(key))
            return;

        string dynKey = DynamicTextureKeyPrefix + key;
        if (_textures.Remove(dynKey, out var cached))
        {
            _backend.OnBeforeRetireBatch(IsBuildingRenderFrame, gpuAlreadyIdle: false);
            _backend.RetireTexture(cached.Handle, IsBuildingRenderFrame, gpuAlreadyIdle: false);
        }
    }

    public void InvalidateTexture(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) ||
            fullPath.StartsWith(DynamicTextureKeyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string normalized = TryNormalizePath(fullPath);
        bool hasDistinctNormalized = !string.Equals(normalized, fullPath, StringComparison.OrdinalIgnoreCase);

        if (IsBuildingRenderFrame)
        {
            if (_textures.TryGetValue(fullPath, out var activeCached))
            {
                activeCached.NextCheckTickMs = 0;
                activeCached.ForceInvalidate = true;
            }
            if (hasDistinctNormalized && _textures.TryGetValue(normalized, out var activeNorm))
            {
                activeNorm.NextCheckTickMs = 0;
                activeNorm.ForceInvalidate = true;
            }
            _pendingStaleFilePrune = true;
            return;
        }

        bool removedExact = _textures.Remove(fullPath, out var exactCached);
        CachedTexture? normCached = null;
        bool removedNorm = hasDistinctNormalized && _textures.Remove(normalized, out normCached);

        if (!removedExact && !removedNorm)
            return;

        _backend.OnBeforeRetireBatch(isBuildingRenderFrame: false, gpuAlreadyIdle: false);
        if (removedExact)
            _backend.RetireTexture(exactCached!.Handle, isBuildingRenderFrame: false, gpuAlreadyIdle: false);
        if (removedNorm)
            _backend.RetireTexture(normCached!.Handle, isBuildingRenderFrame: false, gpuAlreadyIdle: false);
    }

    public void PruneStaleFileTextures()
    {
        foreach (var kv in _textures)
        {
            if (!IsDynamicKey(kv.Key))
                kv.Value.NextCheckTickMs = 0;
        }

        if (IsBuildingRenderFrame)
        {
            _pendingStaleFilePrune = true;
            return;
        }

        ExecutePendingStaleFilePrune(gpuAlreadyIdle: false);
    }

    public void ExecutePendingStaleFilePrune(bool gpuAlreadyIdle = false)
    {
        _pendingStaleFilePrune = false;
        long nowMs = _clockMs();
        List<string>? keysToRemove = null;

        foreach (var kv in _textures)
        {
            if (IsDynamicKey(kv.Key))
                continue;

            if (!kv.Value.ForceInvalidate &&
                TryStatTexture(kv.Key, out var currentWriteUtc) &&
                currentWriteUtc == kv.Value.GpuTexture.LastWriteUtc)
            {
                kv.Value.NextCheckTickMs = IsImmutableArchiveProvider ? long.MaxValue : nowMs + HotReloadCheckIntervalMs;
                continue;
            }

            keysToRemove ??= new List<string>();
            keysToRemove.Add(kv.Key);
        }

        if (keysToRemove == null)
            return;

        _backend.OnBeforeRetireBatch(isBuildingRenderFrame: false, gpuAlreadyIdle);
        foreach (string k in keysToRemove)
        {
            if (_textures.Remove(k, out var cached))
                _backend.RetireTexture(cached.Handle, isBuildingRenderFrame: false, gpuAlreadyIdle);
        }
    }

    /// <summary>
    /// Clears all cached file textures while preserving active <c>"__dyn__:"</c> dynamic textures.
    /// </summary>
    public void ClearTextureCache(bool gpuAlreadyIdle = false)
    {
        List<string>? keysToRemove = null;
        foreach (var kv in _textures)
        {
            if (IsDynamicKey(kv.Key))
                continue;

            keysToRemove ??= new List<string>();
            keysToRemove.Add(kv.Key);
        }

        if (keysToRemove == null)
            return;

        _backend.OnBeforeRetireBatch(IsBuildingRenderFrame, gpuAlreadyIdle);
        foreach (string k in keysToRemove)
        {
            if (_textures.Remove(k, out var cached))
                _backend.RetireTexture(cached.Handle, IsBuildingRenderFrame, gpuAlreadyIdle);
        }
    }

    /// <summary>
    /// Retires every cached texture, including both file textures and <c>"__dyn__:"</c> dynamic textures.
    /// Intended for renderer shutdown/disposal so no GPU resources leak.
    /// </summary>
    public void ClearAllTextures(bool gpuAlreadyIdle = false)
    {
        _pendingStaleFilePrune = false;
        if (_textures.Count == 0)
            return;

        var entries = new List<CachedTexture>(_textures.Values);
        _textures.Clear();

        _backend.OnBeforeRetireBatch(isBuildingRenderFrame: false, gpuAlreadyIdle);
        foreach (var cached in entries)
        {
            _backend.RetireTexture(cached.Handle, isBuildingRenderFrame: false, gpuAlreadyIdle);
        }
    }

    private bool IsImmutableArchiveProvider => _assetProvider is { IsReadOnlyArchive: true };

    private bool TryStatTexture(string fullPath, out DateTime lastWriteUtc)
    {
        if (_assetProvider != null)
        {
            if (_assetProvider.TryNormalizeToRelativePath(fullPath, out string relPath))
                return _assetProvider.TryGetFileInfo(relPath, out _, out lastWriteUtc);

            if (_assetProvider.IsReadOnlyArchive)
            {
                lastWriteUtc = default;
                return false;
            }
        }

        return _fileStatProvider(fullPath, out lastWriteUtc);
    }

    private bool TryDecodeTexture(string fullPath, out MuteDecodedImage decoded)
    {
        if (_assetProvider != null)
        {
            if (_assetProvider.TryNormalizeToRelativePath(fullPath, out string relPath))
            {
                try
                {
                    using var stream = _assetProvider.OpenRead(relPath);
                    return MuteImageDecoder.TryDecodeImage(stream, out decoded);
                }
                catch
                {
                    decoded = null!;
                    return false;
                }
            }

            if (_assetProvider.IsReadOnlyArchive)
            {
                decoded = null!;
                return false;
            }
        }

        return _imageDecoder(fullPath, out decoded);
    }

    private static bool IsDynamicKey(string key) =>
        key.StartsWith(DynamicTextureKeyPrefix, StringComparison.Ordinal);

    private static bool DefaultTryGetFileLastWriteUtc(string fullPath, out DateTime lastWriteUtc)
    {
        if (!File.Exists(fullPath))
        {
            lastWriteUtc = default;
            return false;
        }

        lastWriteUtc = File.GetLastWriteTimeUtc(fullPath);
        return true;
    }

    private string TryNormalizePath(string fullPath)
    {
        if (_assetProvider != null && _assetProvider.TryNormalizeToRelativePath(fullPath, out string rel))
            return _assetProvider.ResolveAssetPath(rel);

        if (fullPath.Contains("://", StringComparison.Ordinal))
            return fullPath;

        try
        {
            return Path.GetFullPath(fullPath);
        }
        catch
        {
            return fullPath;
        }
    }
}
