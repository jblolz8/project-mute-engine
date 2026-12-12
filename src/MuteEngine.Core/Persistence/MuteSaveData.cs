using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Core.Persistence;

public enum MuteDecisionPromptKind : byte
{
    Choice = 0,
    TextInput = 1
}

public readonly record struct MuteDecisionEntry(
    string StorylineName,
    MuteDecisionPromptKind PromptKind,
    string TargetVariable,
    string ValueOrKey);

public enum MuteSnapshotPromptKind : byte
{
    None = 0,
    Choice = 1,
    TextInput = 2
}

public sealed record MuteSpriteSnapshot(
    string CharId,
    string Expression,
    string PositionSlot,
    bool Visible);

public sealed record MuteStageSnapshot(
    string? ActiveSpeakerId,
    string ActiveSpeakerDisplayName,
    string DialogueText,
    string FullBoxDialogueText,
    int VisibleDialogueCharCount,
    string? ActiveBackground,
    string ActiveTransition,
    string? ActiveBgm,
    IReadOnlyList<MuteSpriteSnapshot> Sprites,
    IReadOnlyDictionary<string, MuteValue> Variables)
{
    public static MuteStageSnapshot FromStageState(
        MuteStageState stage,
        string fullBoxDialogueText,
        int visibleDialogueCharCount,
        string? dialogueTextOverride = null,
        string? speakerDisplayNameOverride = null)
    {
        ArgumentNullException.ThrowIfNull(stage);

        var sprites = new MuteSpriteSnapshot[stage.Sprites.Count];
        int idx = 0;
        foreach (var kv in stage.Sprites)
        {
            var s = kv.Value;
            sprites[idx++] = new MuteSpriteSnapshot(
                s.CharId,
                s.Expression,
                s.PositionSlot,
                s.Visible);
        }
        Array.Sort(sprites, static (a, b) => StringComparer.Ordinal.Compare(a.CharId, b.CharId));

        var varsCopy = new Dictionary<string, MuteValue>(stage.Variables.Count, StringComparer.Ordinal);
        foreach (var kv in stage.Variables)
        {
            varsCopy[kv.Key] = kv.Value;
        }

        return new MuteStageSnapshot(
            ActiveSpeakerId: stage.ActiveSpeakerId,
            ActiveSpeakerDisplayName: speakerDisplayNameOverride ?? stage.ActiveSpeakerDisplayName ?? string.Empty,
            DialogueText: dialogueTextOverride ?? stage.DialogueText ?? string.Empty,
            FullBoxDialogueText: fullBoxDialogueText ?? string.Empty,
            VisibleDialogueCharCount: Math.Max(0, visibleDialogueCharCount),
            ActiveBackground: stage.ActiveBackground,
            ActiveTransition: string.IsNullOrEmpty(stage.ActiveTransition) ? "instant" : stage.ActiveTransition,
            ActiveBgm: stage.ActiveBgm,
            Sprites: Array.AsReadOnly(sprites),
            Variables: new ReadOnlyDictionary<string, MuteValue>(varsCopy));
    }

    public MuteStageState ToStageState(int beatIndex, int line)
    {
        var state = new MuteStageState
        {
            ActiveSpeakerId = ActiveSpeakerId,
            ActiveSpeakerDisplayName = ActiveSpeakerDisplayName ?? string.Empty,
            DialogueText = DialogueText ?? string.Empty,
            ActiveBackground = ActiveBackground,
            ActiveTransition = string.IsNullOrEmpty(ActiveTransition) ? "instant" : ActiveTransition,
            BeatTransition = null,
            BeatPauseSeconds = 0.0,
            BeatWaitForClick = false,
            ActiveBgm = ActiveBgm,
            LastSfx = null,
            LastEvaluatedBeatIndex = beatIndex,
            LastEvaluatedLine = Math.Max(0, line)
        };

        if (Sprites != null)
        {
            for (int i = 0; i < Sprites.Count; i++)
            {
                var s = Sprites[i];
                if (s == null || string.IsNullOrEmpty(s.CharId))
                    continue;
                state.Sprites[s.CharId] = new MuteSpriteState
                {
                    CharId = s.CharId,
                    Expression = string.IsNullOrEmpty(s.Expression) ? "neutral" : s.Expression,
                    PositionSlot = string.IsNullOrEmpty(s.PositionSlot) ? "center" : s.PositionSlot,
                    Visible = s.Visible
                };
            }
        }

        if (Variables != null)
        {
            foreach (var kv in Variables)
            {
                if (!string.IsNullOrEmpty(kv.Key))
                {
                    state.Variables[kv.Key] = kv.Value;
                }
            }
        }

        return state;
    }
}

public sealed record MutePlayerSnapshot(
    string ScriptRelativePath,
    string StorylineName,
    int BeatOrdinalInStoryline,
    int StorylinePlayableBeatCount,
    int ProgramCounter,
    int BeatIndex,
    int Line,
    int SegmentIndex,
    string ScriptContentHash,
    string StorylineStructureHash,
    MuteStageSnapshot Stage,
    bool HasDialogueOnBeat,
    bool BeatStartsFreshBox,
    bool BeatRequiresClickAtEnd,
    string BaseDialoguePrefix,
    bool WaitingForInlineStopClick,
    bool WaitingForBeatClick,
    MuteSnapshotPromptKind PromptKind,
    string? PendingPromptVariable,
    string PendingInputPlaceholder,
    IReadOnlyList<MuteLiveChoiceOption> ActiveChoices,
    bool CurrentBeatLoggedToHistory,
    int HistoryCount,
    int DecisionJournalCount);

public sealed class MuteSaveSlotData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string SlotId { get; set; } = string.Empty;
    public DateTime SavedAtUtc { get; set; }
    public string? SpeakerName { get; set; }
    public string Caption { get; set; } = string.Empty;
    public string? EntryScriptRelativePath { get; set; }
    public string? EntryStoryline { get; set; }
    public MutePlayerSnapshot? Snapshot { get; set; }
    public List<MuteHistoryEntry> History { get; set; } = new();
    public List<MuteDecisionEntry> DecisionJournal { get; set; } = new();
}

public readonly record struct MuteSaveSlotSummary(
    string SlotId,
    DateTime SavedAtUtc,
    string? SpeakerName,
    string Caption,
    string StorylineName,
    int BeatOrdinalInStoryline);

public enum MuteSaveLoadMode
{
    Failed = 0,
    SnapshotFastPath = 1,
    DecisionJournalReplay = 2,
    GracefulFallback = 3
}

public readonly record struct MuteSaveLoadResult(
    bool Succeeded,
    MuteSaveLoadMode Mode,
    string? Warning = null,
    string? Error = null);

internal sealed class MuteValueJsonConverter : JsonConverter<MuteValue>
{
    public override MuteValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return MuteValue.FromString(reader.GetString());
        if (reader.TokenType == JsonTokenType.True)
            return MuteValue.FromBool(true);
        if (reader.TokenType == JsonTokenType.False)
            return MuteValue.FromBool(false);
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out double rawNum))
            return MuteValue.FromNumber(rawNum);

        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException($"Expected MuteValue object, got {reader.TokenType}.");

        string? kindText = null;
        string? strVal = null;
        double numVal = 0.0;
        bool boolVal = false;
        bool hasValueProp = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                break;

            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException("Expected property name in MuteValue object.");

            string prop = reader.GetString() ?? string.Empty;
            if (!reader.Read())
                throw new JsonException("Unexpected end of JSON in MuteValue object.");

            if (string.Equals(prop, "kind", StringComparison.OrdinalIgnoreCase))
            {
                kindText = reader.TokenType == JsonTokenType.String
                    ? reader.GetString()
                    : reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int kindInt)
                        ? ((MuteValueKind)kindInt).ToString()
                        : null;
            }
            else if (string.Equals(prop, "value", StringComparison.OrdinalIgnoreCase))
            {
                hasValueProp = true;
                switch (reader.TokenType)
                {
                    case JsonTokenType.String:
                        strVal = reader.GetString();
                        break;
                    case JsonTokenType.Number:
                        if (reader.TryGetDouble(out double d))
                            numVal = d;
                        break;
                    case JsonTokenType.True:
                        boolVal = true;
                        break;
                    case JsonTokenType.False:
                        boolVal = false;
                        break;
                    case JsonTokenType.Null:
                        strVal = string.Empty;
                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
            else
            {
                reader.Skip();
            }
        }

        if (string.Equals(kindText, "number", StringComparison.OrdinalIgnoreCase))
        {
            if (!hasValueProp && strVal != null &&
                double.TryParse(strVal, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            {
                numVal = parsed;
            }
            return MuteValue.FromNumber(numVal);
        }

        if (string.Equals(kindText, "bool", StringComparison.OrdinalIgnoreCase))
            return MuteValue.FromBool(boolVal);

        if (string.Equals(kindText, "string", StringComparison.OrdinalIgnoreCase))
            return MuteValue.FromString(strVal ?? string.Empty);

        throw new JsonException($"Invalid or missing MuteValue kind '{kindText}'.");
    }

    public override void Write(Utf8JsonWriter writer, MuteValue value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        switch (value.Kind)
        {
            case MuteValueKind.Number:
                writer.WriteString("kind", "number");
                double safeNum = double.IsFinite(value.NumberValue) ? value.NumberValue : 0.0;
                writer.WriteNumber("value", safeNum);
                break;

            case MuteValueKind.Bool:
                writer.WriteString("kind", "bool");
                writer.WriteBoolean("value", value.BoolValue);
                break;

            default:
                writer.WriteString("kind", "string");
                writer.WriteString("value", value.StringValue ?? string.Empty);
                break;
        }
        writer.WriteEndObject();
    }
}

public static class MutePersistenceFiles
{
    public static void WriteTextAtomic(string targetPath, string content)
    {
        string? dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Ignore temp cleanup failure
            }
            throw;
        }
    }

    public static void TryBackupCorruptFile(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Copy(filePath, filePath + ".bak", overwrite: true);
            }
        }
        catch
        {
            // Ignore backup write errors
        }
    }
}

internal static class MutePersistenceJson
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static JsonSerializerOptions CreateOptions()
    {
        var opts = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };
        opts.Converters.Add(new MuteValueJsonConverter());
        opts.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return opts;
    }

    public static bool IsReservedWindowsDeviceName(string name) =>
        ReservedWindowsNames.Contains(name);

    public static void WriteTextAtomic(string targetPath, string content) =>
        MutePersistenceFiles.WriteTextAtomic(targetPath, content);

    public static void TryBackupCorruptFile(string filePath) =>
        MutePersistenceFiles.TryBackupCorruptFile(filePath);
}
