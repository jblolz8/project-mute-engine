using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MuteEngine.Core.Persistence;
using MuteEngine.Core.Scripting;
using MuteEngine.Runtime.Audio;

namespace MuteEngine.Player;

/// <summary>
/// Persisted per-game player preferences (<c>player-prefs.json</c>) with atomic writes,
/// safe clamping, and <c>.bak</c> corrupt JSON recovery.
/// </summary>
public sealed class MutePlayerPreferences
{
    public const int CurrentSchemaVersion = 1;
    public const string FileName = "player-prefs.json";

    public const float DefaultMasterVolume = 0.80f;
    public const double DefaultTextSpeedCharsPerSecond = 45.0;
    public const double DefaultAutoReadDelaySeconds = 1.5;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private sealed class PreferencesDto
    {
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public float MasterVolume { get; set; } = DefaultMasterVolume;
        public bool IsMuted { get; set; }
        public double TextSpeedCharsPerSecond { get; set; } = DefaultTextSpeedCharsPerSecond;
        public double AutoReadDelaySeconds { get; set; } = DefaultAutoReadDelaySeconds;
        public bool SkipUnseenText { get; set; }
        public bool Fullscreen { get; set; }
    }

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public float MasterVolume { get; set; } = DefaultMasterVolume;
    public bool IsMuted { get; set; }
    public double TextSpeedCharsPerSecond { get; set; } = DefaultTextSpeedCharsPerSecond;
    public double AutoReadDelaySeconds { get; set; } = DefaultAutoReadDelaySeconds;
    public bool SkipUnseenText { get; set; }
    public bool Fullscreen { get; set; }

    [JsonIgnore]
    public string FilePath { get; }

    [JsonIgnore]
    public string BackupFilePath => FilePath + ".bak";

    [JsonIgnore]
    public string? LastLoadError { get; private set; }

    [JsonIgnore]
    public bool LoadedFromExistingFile { get; private set; }

    public MutePlayerPreferences(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Preferences file path cannot be empty.", nameof(filePath));

        FilePath = Path.GetFullPath(filePath);
    }

    public static MutePlayerPreferences Load(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
            throw new ArgumentException("Data directory cannot be empty.", nameof(dataDirectory));

        string dir = Path.GetFullPath(dataDirectory);
        var prefs = new MutePlayerPreferences(Path.Combine(dir, FileName));
        prefs.Reload();
        return prefs;
    }

    public void Reload()
    {
        LastLoadError = null;
        LoadedFromExistingFile = false;
        ApplyDefaults();

        if (!File.Exists(FilePath))
            return;

        try
        {
            string raw = File.ReadAllText(FilePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw))
                return;

            var dto = JsonSerializer.Deserialize<PreferencesDto>(raw, JsonOptions);
            if (dto == null || dto.SchemaVersion <= 0 || dto.SchemaVersion > CurrentSchemaVersion)
            {
                throw new InvalidDataException($"Unsupported player preferences schema version '{dto?.SchemaVersion}'.");
            }

            SchemaVersion = dto.SchemaVersion;
            MasterVolume = dto.MasterVolume;
            IsMuted = dto.IsMuted;
            TextSpeedCharsPerSecond = dto.TextSpeedCharsPerSecond;
            AutoReadDelaySeconds = dto.AutoReadDelaySeconds;
            SkipUnseenText = dto.SkipUnseenText;
            Fullscreen = dto.Fullscreen;
            LoadedFromExistingFile = true;
            Sanitize();
        }
        catch (Exception ex)
        {
            LastLoadError = ex.Message;
            LoadedFromExistingFile = false;
            ApplyDefaults();
            MutePersistenceFiles.TryBackupCorruptFile(FilePath);
        }
    }

    public void Save()
    {
        Sanitize();
        var dto = new PreferencesDto
        {
            SchemaVersion = CurrentSchemaVersion,
            MasterVolume = MasterVolume,
            IsMuted = IsMuted,
            TextSpeedCharsPerSecond = TextSpeedCharsPerSecond,
            AutoReadDelaySeconds = AutoReadDelaySeconds,
            SkipUnseenText = SkipUnseenText,
            Fullscreen = Fullscreen
        };

        string json = JsonSerializer.Serialize(dto, JsonOptions) + "\n";
        MutePersistenceFiles.WriteTextAtomic(FilePath, json);
        LoadedFromExistingFile = true;
    }

    public void ApplyToLivePlayer(MuteLivePlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        Sanitize();
        player.CharsPerSecond = TextSpeedCharsPerSecond;
        player.AutoReadDelaySeconds = AutoReadDelaySeconds;
        player.SkipUnseenText = SkipUnseenText;
    }

    public void ApplyToAudio(MuteAudioService audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        Sanitize();
        audio.Volume = MasterVolume;
        audio.IsMuted = IsMuted;
    }

    public void Sanitize()
    {
        SchemaVersion = CurrentSchemaVersion;
        MasterVolume = float.IsFinite(MasterVolume) ? Math.Clamp(MasterVolume, 0.0f, 1.0f) : DefaultMasterVolume;
        TextSpeedCharsPerSecond = double.IsFinite(TextSpeedCharsPerSecond)
            ? Math.Clamp(TextSpeedCharsPerSecond, 10.0, 200.0)
            : DefaultTextSpeedCharsPerSecond;
        AutoReadDelaySeconds = double.IsFinite(AutoReadDelaySeconds)
            ? Math.Clamp(AutoReadDelaySeconds, 0.2, 10.0)
            : DefaultAutoReadDelaySeconds;
    }

    private void ApplyDefaults()
    {
        SchemaVersion = CurrentSchemaVersion;
        MasterVolume = DefaultMasterVolume;
        IsMuted = false;
        TextSpeedCharsPerSecond = DefaultTextSpeedCharsPerSecond;
        AutoReadDelaySeconds = DefaultAutoReadDelaySeconds;
        SkipUnseenText = false;
        Fullscreen = false;
    }
}
