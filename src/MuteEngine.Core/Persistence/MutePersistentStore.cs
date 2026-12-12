using System.Text;
using System.Text.Json;
using MuteEngine.Core.Project;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Core.Persistence;

/// <summary>
/// Cross-playthrough per-game persistent state (<c>persistent.json</c>) storing seen-beat keys
/// (for Skip-Seen-Only) and typed persistent cross-save values (string, number, bool).
/// </summary>
public sealed class MutePersistentStore
{
    public const int CurrentSchemaVersion = 1;
    public const string FileName = "persistent.json";
    private const int MaxGameIdLength = 64;

    private sealed class PersistentFileDto
    {
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public List<string>? SeenBeats { get; set; }
        public Dictionary<string, MuteValue>? Values { get; set; }
    }

    private readonly HashSet<string> _seenBeats = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MuteValue> _values = new(StringComparer.Ordinal);

    public string FilePath { get; }
    public string BackupFilePath => FilePath + ".bak";
    public int SchemaVersion { get; private set; } = CurrentSchemaVersion;
    public string? LastLoadError { get; private set; }

    public IReadOnlySet<string> SeenBeats => _seenBeats;
    public IReadOnlyDictionary<string, MuteValue> Values => _values;

    private MutePersistentStore(string filePath)
    {
        FilePath = filePath;
    }

    public static string SanitizeGameId(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return "default_game";

        var sb = new StringBuilder(Math.Min(gameId.Length, MaxGameIdLength));
        bool lastWasUnderscore = false;
        for (int i = 0; i < gameId.Length && sb.Length < MaxGameIdLength; i++)
        {
            char c = gameId[i];
            if ((c >= 'a' && c <= 'z') ||
                (c >= 'A' && c <= 'Z') ||
                (c >= '0' && c <= '9') ||
                c == '-' || c == '_')
            {
                if (c == '_')
                {
                    if (lastWasUnderscore || sb.Length == 0)
                        continue;
                    lastWasUnderscore = true;
                }
                else
                {
                    lastWasUnderscore = false;
                }
                sb.Append(c);
            }
            else if (!lastWasUnderscore && sb.Length > 0)
            {
                sb.Append('_');
                lastWasUnderscore = true;
            }
        }

        string cleaned = sb.ToString().Trim('_', '-');
        if (string.IsNullOrEmpty(cleaned))
            return "default_game";

        if (MutePersistenceJson.IsReservedWindowsDeviceName(cleaned))
            return "game_" + cleaned;

        return cleaned;
    }

    public static string GetDefaultGameDataDirectory(string? gameId)
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
            appData = AppContext.BaseDirectory;

        return Path.Combine(appData, "Mute Note Studios", "Mute Player", SanitizeGameId(gameId));
    }

    public static string BuildBeatKey(string? scriptRelativePath, string? storylineName, int beatOrdinalInStoryline)
    {
        string normScript = NormalizeScriptPathForKey(scriptRelativePath);
        string normStoryline = EscapeKeySegment(storylineName ?? string.Empty);
        return $"{EscapeKeySegment(normScript)}|{normStoryline}|{Math.Max(0, beatOrdinalInStoryline)}";
    }

    public static MutePersistentStore ForGame(string? gameId, string? directoryOverride = null) =>
        Load(directoryOverride: directoryOverride, gameId: gameId);

    public static MutePersistentStore LoadFromDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("Persistent store directory cannot be empty.", nameof(directory));

        return Load(directoryOverride: directory, gameId: null);
    }

    public static MutePersistentStore Load(string? directoryOverride = null, string? gameId = null)
    {
        string directory = !string.IsNullOrWhiteSpace(directoryOverride)
            ? Path.GetFullPath(directoryOverride)
            : GetDefaultGameDataDirectory(gameId);

        var store = new MutePersistentStore(Path.Combine(directory, FileName));
        store.Reload();
        return store;
    }

    public void Reload()
    {
        LastLoadError = null;
        SchemaVersion = CurrentSchemaVersion;
        _seenBeats.Clear();
        _values.Clear();

        if (!File.Exists(FilePath))
            return;

        try
        {
            string raw = File.ReadAllText(FilePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw))
                return;

            var dto = JsonSerializer.Deserialize<PersistentFileDto>(raw, MutePersistenceJson.Options);
            if (dto == null || dto.SchemaVersion <= 0 || dto.SchemaVersion > CurrentSchemaVersion)
            {
                throw new InvalidDataException($"Unsupported persistent store schema version '{dto?.SchemaVersion}'.");
            }

            SchemaVersion = dto.SchemaVersion;

            if (dto.SeenBeats != null)
            {
                for (int i = 0; i < dto.SeenBeats.Count; i++)
                {
                    string key = dto.SeenBeats[i];
                    if (!string.IsNullOrWhiteSpace(key))
                        _seenBeats.Add(key);
                }
            }

            if (dto.Values != null)
            {
                foreach (var kv in dto.Values)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                    {
                        _values[kv.Key] = SanitizeValue(kv.Value);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LastLoadError = ex.Message;
            _seenBeats.Clear();
            _values.Clear();
            SchemaVersion = CurrentSchemaVersion;
            MutePersistenceJson.TryBackupCorruptFile(FilePath);
        }
    }

    public bool MarkBeatSeen(string? scriptRelativePath, string? storylineName, int beatOrdinalInStoryline)
    {
        if (beatOrdinalInStoryline < 0)
            return false;

        return _seenBeats.Add(BuildBeatKey(scriptRelativePath, storylineName, beatOrdinalInStoryline));
    }

    public bool IsBeatSeen(string? scriptRelativePath, string? storylineName, int beatOrdinalInStoryline)
    {
        if (beatOrdinalInStoryline < 0)
            return false;

        return _seenBeats.Contains(BuildBeatKey(scriptRelativePath, storylineName, beatOrdinalInStoryline));
    }

    public void ClearSeenBeats() => _seenBeats.Clear();

    public void SetValue(string key, MuteValue value)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Persistent value key cannot be empty.", nameof(key));

        _values[key] = SanitizeValue(value);
    }

    public bool TryGetValue(string key, out MuteValue value)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            value = default;
            return false;
        }

        return _values.TryGetValue(key, out value);
    }

    public bool RemoveValue(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;

        return _values.Remove(key);
    }

    public void Save()
    {
        var sortedSeen = _seenBeats.ToList();
        sortedSeen.Sort(StringComparer.Ordinal);

        var orderedValues = new Dictionary<string, MuteValue>(_values.Count, StringComparer.Ordinal);
        foreach (string key in _values.Keys.OrderBy(static k => k, StringComparer.Ordinal))
        {
            orderedValues[key] = _values[key];
        }

        var dto = new PersistentFileDto
        {
            SchemaVersion = CurrentSchemaVersion,
            SeenBeats = sortedSeen,
            Values = orderedValues
        };

        string json = JsonSerializer.Serialize(dto, MutePersistenceJson.Options);
        MutePersistenceJson.WriteTextAtomic(FilePath, json + "\n");
    }

    private static MuteValue SanitizeValue(MuteValue value) => value.Kind switch
    {
        MuteValueKind.Number => MuteValue.FromNumber(value.NumberValue),
        MuteValueKind.Bool => MuteValue.FromBool(value.BoolValue),
        _ => MuteValue.FromString(value.StringValue)
    };

    private static string NormalizeScriptPathForKey(string? path) =>
        MuteProjectFileOperations.NormalizeCanonicalRelativePath(path);

    private static string EscapeKeySegment(string segment)
    {
        if (string.IsNullOrEmpty(segment))
            return string.Empty;

        return segment
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal);
    }
}
