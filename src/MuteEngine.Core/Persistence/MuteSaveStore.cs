using System.Text;
using System.Text.Json;

namespace MuteEngine.Core.Persistence;

/// <summary>
/// Versioned JSON save-slot store supporting numbered slots, <c>"quick"</c>, and <c>"auto"</c>,
/// with strict slot-ID path-traversal validation, atomic file writes, and <c>.bak</c> corrupt JSON recovery.
/// </summary>
public sealed class MuteSaveStore
{
    public const string QuickSlotId = "quick";
    public const string AutoSlotId = "auto";
    private const int MaxSlotIdLength = 64;

    public string SavesDirectory { get; }

    public MuteSaveStore(string savesDirectory)
    {
        if (string.IsNullOrWhiteSpace(savesDirectory))
            throw new ArgumentException("Saves directory cannot be empty.", nameof(savesDirectory));

        SavesDirectory = Path.GetFullPath(savesDirectory);
    }

    public static string GetDefaultSavesDirectory(string? gameId) =>
        Path.Combine(MutePersistentStore.GetDefaultGameDataDirectory(gameId), "saves");

    public static MuteSaveStore ForGame(string? gameId, string? savesDirectoryOverride = null) =>
        new(!string.IsNullOrWhiteSpace(savesDirectoryOverride)
            ? savesDirectoryOverride
            : GetDefaultSavesDirectory(gameId));

    public static bool IsValidSlotId(string? slotId)
    {
        if (string.IsNullOrWhiteSpace(slotId) || slotId.Length > MaxSlotIdLength)
            return false;

        for (int i = 0; i < slotId.Length; i++)
        {
            char c = slotId[i];
            bool ok = (c >= 'a' && c <= 'z') ||
                      (c >= 'A' && c <= 'Z') ||
                      (c >= '0' && c <= '9') ||
                      c == '_' || c == '-';
            if (!ok)
                return false;
        }

        if (MutePersistenceJson.IsReservedWindowsDeviceName(slotId))
            return false;

        return true;
    }

    public string GetSlotFilePath(string slotId)
    {
        ValidateSlotIdOrThrow(slotId);
        return Path.Combine(SavesDirectory, slotId + ".json");
    }

    public string GetSlotBackupPath(string slotId) =>
        GetSlotFilePath(slotId) + ".bak";

    public bool SlotExists(string slotId) =>
        IsValidSlotId(slotId) && File.Exists(Path.Combine(SavesDirectory, slotId + ".json"));

    public void SaveSlot(string slotId, MuteSaveSlotData data)
    {
        ValidateSlotIdOrThrow(slotId);
        ArgumentNullException.ThrowIfNull(data);
        if (data.Snapshot == null)
            throw new ArgumentException("Save slot data must contain a valid Beat Snapshot.", nameof(data));

        data.SchemaVersion = MuteSaveSlotData.CurrentSchemaVersion;
        data.SlotId = slotId;
        if (data.SavedAtUtc == default)
            data.SavedAtUtc = DateTime.UtcNow;

        string targetPath = Path.Combine(SavesDirectory, slotId + ".json");
        string json = JsonSerializer.Serialize(data, MutePersistenceJson.Options);
        MutePersistenceJson.WriteTextAtomic(targetPath, json + "\n");
    }

    public bool TryLoadSlot(string slotId, out MuteSaveSlotData? data, out string? error)
    {
        data = null;
        error = null;

        if (!IsValidSlotId(slotId))
        {
            error = $"Invalid save slot ID '{slotId}'.";
            return false;
        }

        string filePath = Path.Combine(SavesDirectory, slotId + ".json");
        if (!File.Exists(filePath))
        {
            error = $"Save slot '{slotId}' does not exist.";
            return false;
        }

        try
        {
            string raw = File.ReadAllText(filePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw))
                throw new InvalidDataException("Save file is empty.");

            var loaded = JsonSerializer.Deserialize<MuteSaveSlotData>(raw, MutePersistenceJson.Options);
            if (loaded == null)
                throw new InvalidDataException("Save file deserialized to null.");

            if (loaded.SchemaVersion <= 0 || loaded.SchemaVersion > MuteSaveSlotData.CurrentSchemaVersion)
                throw new InvalidDataException($"Unsupported save schema version '{loaded.SchemaVersion}'.");

            if (loaded.Snapshot == null || loaded.Snapshot.Stage == null)
                throw new InvalidDataException("Save file is missing a valid Beat Snapshot.");

            loaded.SlotId = slotId;
            loaded.History ??= new();
            loaded.DecisionJournal ??= new();
            data = loaded;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            MutePersistenceJson.TryBackupCorruptFile(filePath);
            return false;
        }
    }

    public bool DeleteSlot(string slotId)
    {
        if (!IsValidSlotId(slotId))
            return false;

        string filePath = Path.Combine(SavesDirectory, slotId + ".json");
        if (!File.Exists(filePath))
            return false;

        File.Delete(filePath);
        return true;
    }

    public IReadOnlyList<MuteSaveSlotSummary> ListSlots()
    {
        var list = new List<MuteSaveSlotSummary>();
        if (!Directory.Exists(SavesDirectory))
            return list;

        string[] files;
        try
        {
            files = Directory.GetFiles(SavesDirectory, "*.json", SearchOption.TopDirectoryOnly);
        }
        catch
        {
            return list;
        }

        for (int i = 0; i < files.Length; i++)
        {
            string slotId = Path.GetFileNameWithoutExtension(files[i]);
            if (!IsValidSlotId(slotId))
                continue;

            try
            {
                string raw = File.ReadAllText(files[i], Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<MuteSaveSlotData>(raw, MutePersistenceJson.Options);
                if (loaded == null ||
                    loaded.SchemaVersion <= 0 ||
                    loaded.SchemaVersion > MuteSaveSlotData.CurrentSchemaVersion ||
                    loaded.Snapshot == null)
                {
                    continue;
                }

                list.Add(new MuteSaveSlotSummary(
                    SlotId: slotId,
                    SavedAtUtc: loaded.SavedAtUtc,
                    SpeakerName: loaded.SpeakerName,
                    Caption: loaded.Caption ?? string.Empty,
                    StorylineName: loaded.Snapshot.StorylineName ?? string.Empty,
                    BeatOrdinalInStoryline: loaded.Snapshot.BeatOrdinalInStoryline));
            }
            catch
            {
                // Skip unreadable/corrupt save files during listing without crashing
            }
        }

        list.Sort(static (a, b) =>
        {
            int timeCmp = b.SavedAtUtc.CompareTo(a.SavedAtUtc);
            return timeCmp != 0 ? timeCmp : StringComparer.OrdinalIgnoreCase.Compare(a.SlotId, b.SlotId);
        });

        return list;
    }

    private static void ValidateSlotIdOrThrow(string slotId)
    {
        if (!IsValidSlotId(slotId))
        {
            throw new ArgumentException(
                $"Invalid save slot ID '{slotId}'. Only ASCII letters, digits, '_' and '-' are permitted.",
                nameof(slotId));
        }
    }
}
