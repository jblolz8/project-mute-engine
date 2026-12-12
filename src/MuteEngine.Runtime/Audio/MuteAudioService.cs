using Brutal.SdlApi;
using Brutal.SdlApi.Mixer;
using MuteEngine.Core.Project;

namespace MuteEngine.Runtime.Audio;

public unsafe sealed class MuteAudioService : IDisposable
{
    public const float DefaultVolume = 0.20f;
    private const uint DefaultPlaybackDevice = 0xFFFFFFFFu;

    private readonly record struct CachedAudioEntry(
        MixAudio Audio,
        DateTime LastWriteUtc,
        long FileLength,
        IMuteAssetProvider? Provider);

    private bool _initialized;
    private MixMixer _mixer;
    private MixTrack _bgmTrack;
    private MixTrack _sfxTrack;
    private MixTrack _auditionTrack;
    private readonly Dictionary<string, CachedAudioEntry> _loadedAudio = new(StringComparer.OrdinalIgnoreCase);

    private IMuteAssetProvider? _assetProvider;
    private IMuteAssetProvider? _currentBgmProvider;
    private IMuteAssetProvider? _auditionProvider;
    private string? _currentBgmKey;
    private string? _currentBgmResolvedPath;
    private DateTime _currentBgmLastWriteUtc;
    private long _currentBgmFileLength;
    private string? _auditioningFilePath;
    private DateTime _auditionLastWriteUtc;
    private long _auditionFileLength;
    private bool _auditionPaused;
    private bool _auditionLoop;
    private double _virtualAuditionPosSeconds;
    private double _virtualAuditionDurationSeconds;
    private bool _isMuted;
    private float _volume = DefaultVolume;

    public MuteAudioWaveformCache Waveforms { get; } = new();
    public IMuteAssetProvider? AssetProvider => _assetProvider;
    public bool IsHardwareInitialized => _initialized;

    public void SetAssetProvider(IMuteAssetProvider? assetProvider)
    {
        if (ReferenceEquals(_assetProvider, assetProvider))
            return;

        ClearCache();
        _assetProvider = assetProvider;
    }

    public float Volume
    {
        get => _volume;
        set
        {
            if (float.IsNaN(value))
                return;
            float clamped = Math.Clamp(value, 0.0f, 1.0f);
            if (MathF.Abs(_volume - clamped) < 0.0001f)
                return;
            _volume = clamped;
            ApplyMixerGain();
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_isMuted == value)
                return;
            _isMuted = value;
            ApplyMixerGain();
        }
    }

    public float EffectiveGain => _isMuted ? 0.0f : _volume;

    private void ApplyMixerGain()
    {
        if (!_initialized)
            return;

        try
        {
            _mixer.SetGain(EffectiveGain);
        }
        catch
        {
            // Ignore device gain error on headless systems
        }
    }

    public string? CurrentBgmKey => _currentBgmKey;
    public bool IsBgmPlaying { get; private set; }
    public int BgmSwitchCount { get; private set; }
    public int SfxPlayCount { get; private set; }
    public string? LastPlayedSfxKey { get; private set; }
    public string? AuditioningFilePath => _auditioningFilePath;
    public bool IsAuditioning => !string.IsNullOrEmpty(_auditioningFilePath);
    public bool IsAuditionPaused => _auditionPaused;
    public bool IsAuditionActivelyPlaying => IsAuditioning && !_auditionPaused;
    public int AuditionPlayCount { get; private set; }
    public int LastEffectiveBgmLoops { get; private set; }
    public int LastEffectiveAuditionLoops { get; private set; }

    public bool AuditionLoop
    {
        get => _auditionLoop;
        set
        {
            if (_auditionLoop == value)
                return;
            _auditionLoop = value;
            if (IsAuditioning)
            {
                LastEffectiveAuditionLoops = _auditionLoop ? -1 : 0;
            }
            if (_initialized && IsAuditioning)
            {
                try
                {
                    _auditionTrack.SetLoops(_auditionLoop ? -1 : 0);
                }
                catch
                {
                    // Ignore loop errors on headless systems
                }
            }
        }
    }

    public MuteAudioService(bool enableHardwareAudio = true)
    {
        if (!enableHardwareAudio)
            return;

        try
        {
            Sdl.Init.Initialize(SdlInitFlags.Audio);
            SdlMixer.Init();
            _mixer = SdlMixer.CreateMixerDevice(DefaultPlaybackDevice, null);
            _bgmTrack = _mixer.CreateTrack();
            _sfxTrack = _mixer.CreateTrack();
            _auditionTrack = _mixer.CreateTrack();
            _mixer.SetGain(EffectiveGain);
            _initialized = true;
        }
        catch
        {
            _initialized = false;
        }
    }

    public bool ToggleAuditionFile(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            StopAudition();
            return false;
        }

        string normalized = NormalizeAudioPath(fullPath, _assetProvider);
        if (!string.IsNullOrEmpty(_auditioningFilePath) &&
            string.Equals(_auditioningFilePath, normalized, StringComparison.OrdinalIgnoreCase) &&
            !_auditionPaused)
        {
            StopAudition();
            return false;
        }

        return PlayAudition(normalized, 0.0);
    }

    public bool PlayAudition(string fullPath, double startSeconds = 0.0)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            StopAudition();
            return false;
        }

        string normalized = NormalizeAudioPath(fullPath, _assetProvider);
        if (!TryGetAudioSignature(normalized, _assetProvider, out var audWriteUtc, out var audLen))
        {
            StopAudition();
            return false;
        }

        StopAudition();
        _auditioningFilePath = normalized;
        _auditionProvider = _assetProvider;
        _auditionLastWriteUtc = audWriteUtc;
        _auditionFileLength = audLen;
        _auditionPaused = false;
        _virtualAuditionDurationSeconds = ResolveDurationSeconds(normalized, _assetProvider);
        double safeStart = double.IsFinite(startSeconds) ? startSeconds : 0.0;
        _virtualAuditionPosSeconds = _virtualAuditionDurationSeconds > 0.0
            ? Math.Clamp(safeStart, 0.0, _virtualAuditionDurationSeconds)
            : Math.Max(0.0, safeStart);
        AuditionPlayCount++;
        LastEffectiveAuditionLoops = _auditionLoop ? -1 : 0;
        _currentBgmKey = null;
        _currentBgmProvider = null;
        _currentBgmResolvedPath = null;
        IsBgmPlaying = false;
        LastEffectiveBgmLoops = 0;

        if (_initialized)
        {
            try
            {
                _bgmTrack.Stop(0);

                var audio = GetOrLoadAudio(normalized, _assetProvider);
                if (!audio.Equals(default))
                {
                    _auditionTrack.SetAudio(audio);
                    _auditionTrack.Play(0);
                    LastEffectiveAuditionLoops = 0;
                    _auditionTrack.SetLoops(_auditionLoop ? -1 : 0);
                    LastEffectiveAuditionLoops = _auditionLoop ? -1 : 0;
                    if (_virtualAuditionPosSeconds > 0.001)
                    {
                        long targetFrames = _auditionTrack.MSToFrames((long)Math.Round(_virtualAuditionPosSeconds * 1000.0));
                        if (targetFrames >= 0)
                            _auditionTrack.SetPlaybackPosition(targetFrames);
                    }
                }
            }
            catch
            {
                // Ignore playback errors on systems without audio output
            }
        }

        return true;
    }

    public void PauseAudition()
    {
        if (!IsAuditioning || _auditionPaused)
            return;

        _virtualAuditionPosSeconds = GetAuditionPositionSeconds(_auditioningFilePath!, _virtualAuditionDurationSeconds);
        _auditionPaused = true;

        if (_initialized)
        {
            try
            {
                _auditionTrack.Pause();
            }
            catch
            {
                // Ignore pause errors
            }
        }
    }

    public void ResumeAudition()
    {
        if (!IsAuditioning || !_auditionPaused)
            return;

        _auditionPaused = false;

        if (_initialized)
        {
            try
            {
                _auditionTrack.Resume();
            }
            catch
            {
                // Ignore resume errors
            }
        }
    }

    public bool TogglePlayPauseAudition(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return false;

        string normalized = NormalizeAudioPath(fullPath, _assetProvider);
        if (IsAuditioning && string.Equals(_auditioningFilePath, normalized, StringComparison.OrdinalIgnoreCase))
        {
            if (_auditionPaused)
            {
                ResumeAudition();
                return true;
            }

            PauseAudition();
            return false;
        }

        return PlayAudition(normalized, 0.0);
    }

    public void SeekAuditionNormalized(string fullPath, float normalized01, double knownDurationSeconds)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return;

        string normalized = NormalizeAudioPath(fullPath, _assetProvider);
        if (!TryGetAudioSignature(normalized, _assetProvider, out var audWriteUtc, out var audLen))
            return;

        double safeKnownDuration = double.IsFinite(knownDurationSeconds) && knownDurationSeconds > 0.0
            ? knownDurationSeconds
            : 0.0;
        double duration = safeKnownDuration > 0.0 ? safeKnownDuration : ResolveDurationSeconds(normalized, _assetProvider);
        float t = float.IsNaN(normalized01) ? 0.0f : Math.Clamp(normalized01, 0.0f, 1.0f);
        double targetSec = duration > 0.0 ? t * duration : 0.0;

        if (IsAuditioning && string.Equals(_auditioningFilePath, normalized, StringComparison.OrdinalIgnoreCase))
        {
            _virtualAuditionDurationSeconds = duration;
            _virtualAuditionPosSeconds = targetSec;

            if (_initialized)
            {
                try
                {
                    long targetFrames = _auditionTrack.MSToFrames((long)Math.Round(targetSec * 1000.0));
                    if (targetFrames >= 0)
                        _auditionTrack.SetPlaybackPosition(targetFrames);
                }
                catch
                {
                    // Ignore seek errors
                }
            }
            return;
        }

        // Cue at scrubbed position in paused state so scrubbing without playing does not blast audio unexpectedly,
        // and pressing Play resumes right from the scrubbed needle position.
        StopAudition();
        _auditioningFilePath = normalized;
        _auditionProvider = _assetProvider;
        _auditionLastWriteUtc = audWriteUtc;
        _auditionFileLength = audLen;
        _auditionPaused = true;
        _virtualAuditionDurationSeconds = duration;
        _virtualAuditionPosSeconds = targetSec;
        _currentBgmKey = null;
        _currentBgmProvider = null;
        _currentBgmResolvedPath = null;
        IsBgmPlaying = false;
        LastEffectiveBgmLoops = 0;

        if (_initialized)
        {
            try
            {
                _bgmTrack.Stop(0);

                var audio = GetOrLoadAudio(normalized, _assetProvider);
                if (!audio.Equals(default))
                {
                    _auditionTrack.SetAudio(audio);
                    _auditionTrack.Play(0);
                    _auditionTrack.SetLoops(_auditionLoop ? -1 : 0);
                    _auditionTrack.Pause();
                    long targetFrames = _auditionTrack.MSToFrames((long)Math.Round(targetSec * 1000.0));
                    if (targetFrames >= 0)
                        _auditionTrack.SetPlaybackPosition(targetFrames);
                }
            }
            catch
            {
                // Ignore cue errors
            }
        }
    }

    public double GetAuditionPositionSeconds(string fullPath, double knownDurationSeconds)
    {
        if (!IsAuditioning || string.IsNullOrWhiteSpace(fullPath))
            return 0.0;

        string normalized = NormalizeAudioPath(fullPath, _assetProvider);
        if (!string.Equals(_auditioningFilePath, normalized, StringComparison.OrdinalIgnoreCase))
            return 0.0;

        double safeKnownDuration = double.IsFinite(knownDurationSeconds) && knownDurationSeconds > 0.0
            ? knownDurationSeconds
            : 0.0;
        double duration = safeKnownDuration > 0.0 ? safeKnownDuration : _virtualAuditionDurationSeconds;

        if (_initialized && !_auditionPaused)
        {
            try
            {
                long frames = _auditionTrack.GetPlaybackPosition();
                if (frames >= 0)
                {
                    long ms = _auditionTrack.FramesToMS(frames);
                    if (ms >= 0)
                        _virtualAuditionPosSeconds = ms / 1000.0;
                }
            }
            catch
            {
                // Fall back to virtual position
            }
        }

        double safePos = double.IsFinite(_virtualAuditionPosSeconds) ? _virtualAuditionPosSeconds : 0.0;
        if (duration > 0.0)
        {
            return _auditionLoop
                ? (((safePos % duration) + duration) % duration)
                : Math.Clamp(safePos, 0.0, duration);
        }

        return Math.Max(0.0, safePos);
    }

    public void Update(double deltaTimeSeconds)
    {
        if (!IsAuditioning)
            return;

        if (_initialized)
        {
            if (!_auditionPaused)
            {
                try
                {
                    if (!_auditionTrack.Playing() && !_auditionTrack.Paused())
                    {
                        StopAudition();
                    }
                }
                catch
                {
                    // Ignore query errors
                }
            }
            return;
        }

        if (!_auditionPaused && double.IsFinite(deltaTimeSeconds) && deltaTimeSeconds > 0.0)
        {
            double nextPos = _virtualAuditionPosSeconds + deltaTimeSeconds;
            if (!double.IsFinite(nextPos))
                return;

            _virtualAuditionPosSeconds = nextPos;
            if (_virtualAuditionDurationSeconds > 0.0 && _virtualAuditionPosSeconds >= _virtualAuditionDurationSeconds)
            {
                if (_auditionLoop)
                    _virtualAuditionPosSeconds %= _virtualAuditionDurationSeconds;
                else
                    StopAudition();
            }
        }
    }

    private double ResolveDurationSeconds(string normalizedFullPath, IMuteAssetProvider? provider)
    {
        bool isNonDiskProvider = provider is not null and not DiskMuteAssetProvider;

        if (isNonDiskProvider)
        {
            if (_initialized)
            {
                double hwDuration = TryResolveHardwareAudioDuration(normalizedFullPath, provider);
                if (hwDuration > 0.0)
                    return hwDuration;
            }
            else if (provider!.TryNormalizeToRelativePath(normalizedFullPath, out string rel))
            {
                try
                {
                    using var stream = provider.OpenRead(rel);
                    if (MuteAudioWaveformCache.TryDecodeRiffWav(stream, DateTime.UnixEpoch, out var wf) &&
                        wf.DurationSeconds > 0.0)
                    {
                        return wf.DurationSeconds;
                    }
                }
                catch
                {
                    // Ignore stream decode failure for non-WAV codecs in headless mode
                }
            }

            return 0.0;
        }

        if (Waveforms.TryGetOrDecode(normalizedFullPath, _initialized, out var diskWf) && diskWf != null && diskWf.DurationSeconds > 0.0)
        {
            return diskWf.DurationSeconds;
        }

        if (_initialized)
        {
            return TryResolveHardwareAudioDuration(normalizedFullPath, provider);
        }

        return 0.0;
    }

    private double TryResolveHardwareAudioDuration(string normalizedFullPath, IMuteAssetProvider? provider)
    {
        try
        {
            var audio = GetOrLoadAudio(normalizedFullPath, provider);
            if (!audio.Equals(default))
            {
                long frames = audio.GetDuration();
                if (frames > 0)
                {
                    long ms = audio.FramesToMS(frames);
                    if (ms > 0)
                        return ms / 1000.0;
                }
            }
        }
        catch
        {
            // Ignore
        }

        return 0.0;
    }

    public void StopAudition()
    {
        if (string.IsNullOrEmpty(_auditioningFilePath))
        {
            _auditionProvider = null;
            _auditionPaused = false;
            _virtualAuditionPosSeconds = 0.0;
            return;
        }

        _auditioningFilePath = null;
        _auditionProvider = null;
        _auditionPaused = false;
        _virtualAuditionPosSeconds = 0.0;
        _virtualAuditionDurationSeconds = 0.0;
        if (_initialized)
        {
            try
            {
                _auditionTrack.Stop(0);
            }
            catch
            {
                // Ignore stop errors
            }
        }
    }

    public void SyncStageAudio(MuteProject project, string? desiredBgmKey, string? triggerSfxKey)
    {
        var effectiveProvider = GetEffectiveProvider(project);

        if (!string.IsNullOrEmpty(_auditioningFilePath) &&
            (!string.IsNullOrEmpty(desiredBgmKey) || !string.IsNullOrEmpty(triggerSfxKey)))
        {
            StopAudition();
        }

        bool bgmChanged = !string.Equals(_currentBgmKey, desiredBgmKey, StringComparison.OrdinalIgnoreCase) ||
                          (!string.IsNullOrEmpty(desiredBgmKey) && !ReferenceEquals(_currentBgmProvider, effectiveProvider));
        if (bgmChanged)
        {
            _currentBgmKey = desiredBgmKey;
            _currentBgmProvider = null;
            _currentBgmResolvedPath = null;
            IsBgmPlaying = false;
            BgmSwitchCount++;

            if (_initialized)
            {
                try
                {
                    _bgmTrack.Stop(0);
                }
                catch
                {
                    // Ignore audio stop errors on systems without audio output
                }
            }

            if (!string.IsNullOrEmpty(desiredBgmKey) &&
                project.ResolvedAssetPaths.TryGetValue($"bgm.{desiredBgmKey}", out var bgmPath))
            {
                string normBgmPath = NormalizeAudioPath(bgmPath, effectiveProvider);
                if (TryGetAudioSignature(normBgmPath, effectiveProvider, out var bgmWriteUtc, out var bgmLen))
                {
                    _currentBgmProvider = effectiveProvider;
                    _currentBgmResolvedPath = normBgmPath;
                    _currentBgmLastWriteUtc = bgmWriteUtc;
                    _currentBgmFileLength = bgmLen;

                    if (_initialized)
                    {
                        try
                        {
                            var audio = GetOrLoadAudio(normBgmPath, effectiveProvider);
                            if (!audio.Equals(default))
                            {
                                _bgmTrack.SetAudio(audio);
                                _bgmTrack.Play(0);
                                LastEffectiveBgmLoops = 0;
                                _bgmTrack.SetLoops(-1);
                                LastEffectiveBgmLoops = -1;
                                IsBgmPlaying = true;
                            }
                        }
                        catch
                        {
                            IsBgmPlaying = false;
                        }
                    }
                    else
                    {
                        LastEffectiveBgmLoops = -1;
                        IsBgmPlaying = true;
                    }
                }
            }
        }

        if (!string.IsNullOrEmpty(triggerSfxKey) &&
            EffectiveGain > 0.0001f &&
            project.ResolvedAssetPaths.TryGetValue($"sfx.{triggerSfxKey}", out var sfxPath))
        {
            string normSfxPath = NormalizeAudioPath(sfxPath, effectiveProvider);
            if (TryGetAudioSignature(normSfxPath, effectiveProvider, out _, out _))
            {
                SfxPlayCount++;
                LastPlayedSfxKey = triggerSfxKey;

                if (_initialized)
                {
                    try
                    {
                        var audio = GetOrLoadAudio(normSfxPath, effectiveProvider);
                        if (!audio.Equals(default))
                        {
                            _sfxTrack.SetAudio(audio);
                            _sfxTrack.Play(0);
                        }
                    }
                    catch
                    {
                        // Ignore SFX errors
                    }
                }
            }
        }
    }

    public void PruneStaleCache(MuteProject project)
    {
        var effectiveProvider = GetEffectiveProvider(project);
        Waveforms.PruneStale();

        // 1. Check active Stage BGM: keep looping uninterrupted unless its resolved file was deleted, remapped, modified, or switched archive provider
        if (!string.IsNullOrEmpty(_currentBgmKey))
        {
            bool bgmStillValid = false;
            if (ReferenceEquals(_currentBgmProvider, effectiveProvider) &&
                project.ResolvedAssetPaths.TryGetValue($"bgm.{_currentBgmKey}", out var mappedBgmPath) &&
                !string.IsNullOrEmpty(_currentBgmResolvedPath))
            {
                string normMapped = NormalizeAudioPath(mappedBgmPath, effectiveProvider);
                if (string.Equals(normMapped, _currentBgmResolvedPath, StringComparison.OrdinalIgnoreCase) &&
                    TryGetAudioSignature(normMapped, effectiveProvider, out var lw, out var fl) &&
                    lw == _currentBgmLastWriteUtc &&
                    fl == _currentBgmFileLength)
                {
                    bgmStillValid = true;
                }
            }

            if (!bgmStillValid)
            {
                if (_initialized)
                {
                    try
                    {
                        _bgmTrack.Stop(0);
                    }
                    catch
                    {
                        // Ignore
                    }
                }
                _currentBgmKey = null;
                _currentBgmProvider = null;
                _currentBgmResolvedPath = null;
                IsBgmPlaying = false;
                LastEffectiveBgmLoops = 0;
            }
        }

        // 2. Check active File Inspector / Directory Audition: keep looping uninterrupted unless its file was deleted, modified, or switched provider
        if (!string.IsNullOrEmpty(_auditioningFilePath))
        {
            if (!ReferenceEquals(_auditionProvider, effectiveProvider) ||
                !TryGetAudioSignature(_auditioningFilePath, effectiveProvider, out var audLw, out var audFl) ||
                audLw != _auditionLastWriteUtc ||
                audFl != _auditionFileLength)
            {
                StopAudition();
            }
        }

        // 3. Evict only stale or missing decoded MixAudio handles
        if (!_initialized || _loadedAudio.Count == 0)
            return;

        List<string>? stalePaths = null;
        foreach (var kv in _loadedAudio)
        {
            if ((!string.IsNullOrEmpty(_currentBgmResolvedPath) &&
                 ReferenceEquals(kv.Value.Provider, _currentBgmProvider) &&
                 string.Equals(kv.Key, _currentBgmResolvedPath, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(_auditioningFilePath) &&
                 ReferenceEquals(kv.Value.Provider, _auditionProvider) &&
                 string.Equals(kv.Key, _auditioningFilePath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!ReferenceEquals(kv.Value.Provider, effectiveProvider) ||
                !TryGetAudioSignature(kv.Key, effectiveProvider, out var lw, out var fl) ||
                lw != kv.Value.LastWriteUtc ||
                fl != kv.Value.FileLength)
            {
                stalePaths ??= new List<string>();
                stalePaths.Add(kv.Key);
            }
        }

        if (stalePaths != null)
        {
            try
            {
                _sfxTrack.Stop(0);
            }
            catch
            {
                // Ignore
            }

            foreach (string stalePath in stalePaths)
            {
                if (_loadedAudio.Remove(stalePath, out var evicted))
                {
                    try
                    {
                        evicted.Audio.Dispose();
                    }
                    catch
                    {
                        // Ignore
                    }
                }
            }
        }
    }

    public void ClearCache()
    {
        _auditioningFilePath = null;
        _auditionProvider = null;
        _auditionPaused = false;
        _virtualAuditionPosSeconds = 0.0;
        _virtualAuditionDurationSeconds = 0.0;
        Waveforms.Clear();
        if (!_initialized)
        {
            _currentBgmKey = null;
            _currentBgmProvider = null;
            _currentBgmResolvedPath = null;
            IsBgmPlaying = false;
            return;
        }

        try
        {
            _bgmTrack.Stop(0);
            _sfxTrack.Stop(0);
            _auditionTrack.Stop(0);
        }
        catch
        {
            // Ignore
        }

        foreach (var kv in _loadedAudio)
        {
            try
            {
                kv.Value.Audio.Dispose();
            }
            catch
            {
                // Ignore
            }
        }
        _loadedAudio.Clear();
        _currentBgmKey = null;
        _currentBgmProvider = null;
        _currentBgmResolvedPath = null;
        IsBgmPlaying = false;
    }

    private IMuteAssetProvider? GetEffectiveProvider(MuteProject? project = null) =>
        _assetProvider ?? (project?.AssetProvider is { } provider and not DiskMuteAssetProvider ? provider : null);

    private static string NormalizeAudioPath(string path, IMuteAssetProvider? provider)
    {
        if (provider != null && provider.TryNormalizeToRelativePath(path, out string rel))
            return provider.ResolveAssetPath(rel);

        if (path.Contains("://", StringComparison.Ordinal))
            return path;

        return Path.GetFullPath(path);
    }

    private static bool TryGetAudioSignature(
        string normalizedPath,
        IMuteAssetProvider? provider,
        out DateTime lastWriteUtc,
        out long fileLength)
    {
        if (provider != null)
        {
            if (provider.TryNormalizeToRelativePath(normalizedPath, out string rel))
                return provider.TryGetFileInfo(rel, out fileLength, out lastWriteUtc);

            if (provider.IsReadOnlyArchive)
            {
                lastWriteUtc = DateTime.MinValue;
                fileLength = -1;
                return false;
            }
        }

        return TryGetFileSignature(normalizedPath, out lastWriteUtc, out fileLength);
    }

    private static bool TryGetFileSignature(string fullPath, out DateTime lastWriteUtc, out long fileLength)
    {
        lastWriteUtc = DateTime.MinValue;
        fileLength = -1;
        try
        {
            var fi = new FileInfo(fullPath);
            if (!fi.Exists)
                return false;
            lastWriteUtc = fi.LastWriteTimeUtc;
            fileLength = fi.Length;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private MixAudio GetOrLoadAudio(string path, IMuteAssetProvider? provider)
    {
        string norm = NormalizeAudioPath(path, provider);
        bool exists = TryGetAudioSignature(norm, provider, out var lw, out var fl);

        if (_loadedAudio.TryGetValue(norm, out var existing))
        {
            if (exists &&
                ReferenceEquals(existing.Provider, provider) &&
                existing.LastWriteUtc == lw &&
                existing.FileLength == fl)
            {
                return existing.Audio;
            }

            try
            {
                existing.Audio.Dispose();
            }
            catch
            {
                // Ignore
            }
            _loadedAudio.Remove(norm);
        }

        MixAudio loaded;
        if (provider is not null and not DiskMuteAssetProvider)
        {
            if (!provider.TryNormalizeToRelativePath(norm, out string rel))
                return default;

            byte[] audioBytes = provider.ReadAllBytes(rel);
            loaded = LoadAudioFromMemory(audioBytes);
        }
        else
        {
            loaded = _mixer.LoadAudio(norm, predecode: true);
        }

        if (!loaded.Equals(default))
            _loadedAudio[norm] = new CachedAudioEntry(loaded, lw, fl, provider);
        return loaded;
    }

    private MixAudio LoadAudioFromMemory(byte[] audioBytes)
    {
        if (audioBytes.Length == 0)
            return default;

        fixed (byte* ptr = audioBytes)
        {
            nint io = Sdl.PInvoke.IOFromConstMem(ptr, (nuint)audioBytes.Length);
            if (io == IntPtr.Zero)
                return default;

            // predecode: true decodes the full PCM up-front before returning and closeio: true closes the SDL_IOStream,
            // so unpinning audioBytes when the fixed block exits is completely memory-safe.
            return _mixer.LoadAudioIO(io, predecode: true, closeio: true);
        }
    }

    public void Dispose()
    {
        ClearCache();
        if (_initialized)
        {
            try
            {
                _auditionTrack.Dispose();
                _bgmTrack.Dispose();
                _sfxTrack.Dispose();
                _mixer.Dispose();
                SdlMixer.Quit();
                Sdl.Init.Quit();
            }
            catch
            {
                // Ignore shutdown errors
            }
            _initialized = false;
        }
    }
}
