using System.Text.Json;
using System.Text.Json.Serialization;
using MuteEngine.Core.Art;

namespace MuteEngine.Studio.Settings;

public enum MutePreviewResolution
{
    ProjectBase = 0,
    P360 = 360,
    P480 = 480,
    P720 = 720,
    P1080 = 1080
}

public enum MutePreviewScaleMode
{
    Fit = 0,
    OneToOne = 1
}

public enum MuteTabletInputApi
{
    WindowsInk = 0,
    WinTab = 1
}

public static class MuteTabletInputApiExtensions
{
    public static string ToSettingsToken(this MuteTabletInputApi api) => api switch
    {
        MuteTabletInputApi.WinTab => "wintab",
        _ => "windowsInk"
    };

    public static string ToDisplayName(this MuteTabletInputApi api) => api switch
    {
        MuteTabletInputApi.WinTab => "WinTab",
        _ => "Windows 8+ Pointer Input (Windows Ink)"
    };

    public static bool TryParseTabletInputApi(string? text, out MuteTabletInputApi api)
    {
        api = MuteTabletInputApi.WindowsInk;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        switch (text.Trim().ToLowerInvariant())
        {
            case "wintab" or "wintab32":
                api = MuteTabletInputApi.WinTab;
                return true;
            case "windowsink" or "windows_ink" or "pointer" or "wm_pointer":
                api = MuteTabletInputApi.WindowsInk;
                return true;
            default:
                return false;
        }
    }
}

public static class MutePreviewResolutionExtensions
{
    public static readonly IReadOnlyList<MutePreviewResolution> AllPresets =
    [
        MutePreviewResolution.ProjectBase,
        MutePreviewResolution.P360,
        MutePreviewResolution.P480,
        MutePreviewResolution.P720,
        MutePreviewResolution.P1080
    ];

    public static int GetTargetHeight(this MutePreviewResolution preset, int projectBaseHeight = 720) => preset switch
    {
        MutePreviewResolution.ProjectBase => Math.Clamp(projectBaseHeight, 144, 4320),
        _ => (int)preset
    };

    public static string ToShortLabel(this MutePreviewResolution preset) => preset switch
    {
        MutePreviewResolution.ProjectBase => "Base",
        MutePreviewResolution.P360 => "360p",
        MutePreviewResolution.P480 => "480p",
        MutePreviewResolution.P720 => "720p",
        MutePreviewResolution.P1080 => "1080p",
        _ => "720p"
    };

    public static bool TryParsePreset(string? text, out MutePreviewResolution preset)
    {
        preset = MutePreviewResolution.P720;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        switch (text.Trim().ToLowerInvariant())
        {
            case "base" or "project" or "project_base":
                preset = MutePreviewResolution.ProjectBase;
                return true;
            case "360p" or "360":
                preset = MutePreviewResolution.P360;
                return true;
            case "480p" or "480":
                preset = MutePreviewResolution.P480;
                return true;
            case "720p" or "720":
                preset = MutePreviewResolution.P720;
                return true;
            case "1080p" or "1080":
                preset = MutePreviewResolution.P1080;
                return true;
            default:
                return false;
        }
    }
}

public static class MutePreviewScaleModeExtensions
{
    public static string ToButtonLabel(this MutePreviewScaleMode mode) => mode switch
    {
        MutePreviewScaleMode.OneToOne => "1:1",
        _ => "Fit"
    };

    public static string ToSettingsToken(this MutePreviewScaleMode mode) => mode switch
    {
        MutePreviewScaleMode.OneToOne => "1:1",
        _ => "fit"
    };

    public static bool TryParseScaleMode(string? text, out MutePreviewScaleMode mode)
    {
        mode = MutePreviewScaleMode.Fit;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        switch (text.Trim().ToLowerInvariant())
        {
            case "fit" or "fit_to_panel" or "fittopanel":
                mode = MutePreviewScaleMode.Fit;
                return true;
            case "1:1" or "1x" or "onetoone" or "one_to_one" or "pixel":
                mode = MutePreviewScaleMode.OneToOne;
                return true;
            default:
                return false;
        }
    }
}

public sealed class MuteScriptTabSessionDto
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("line")]
    public int CursorLine { get; set; }

    [JsonPropertyName("col")]
    public int CursorCol { get; set; }

    public MuteScriptTabSessionDto Clone() => new()
    {
        Path = Path ?? string.Empty,
        CursorLine = Math.Max(0, CursorLine),
        CursorCol = Math.Max(0, CursorCol)
    };
}

public sealed class MuteArtTabSessionDto
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("activeLayerId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ActiveLayerId { get; set; }

    [JsonPropertyName("zoom")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? CameraZoom { get; set; }

    [JsonPropertyName("panX")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? CameraPanX { get; set; }

    [JsonPropertyName("panY")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? CameraPanY { get; set; }

    public MuteArtTabSessionDto Clone() => new()
    {
        Path = Path ?? string.Empty,
        ActiveLayerId = ActiveLayerId,
        CameraZoom = CameraZoom.HasValue && float.IsFinite(CameraZoom.Value) ? Math.Clamp(CameraZoom.Value, 0.1f, 32.0f) : null,
        CameraPanX = CameraPanX.HasValue && float.IsFinite(CameraPanX.Value) ? CameraPanX.Value : null,
        CameraPanY = CameraPanY.HasValue && float.IsFinite(CameraPanY.Value) ? CameraPanY.Value : null
    };
}

public sealed class MuteProjectSessionDto
{
    [JsonPropertyName("workspaceTab")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ActiveWorkspaceTab { get; set; }

    [JsonPropertyName("selectedDirectory")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SelectedDirectoryRelative { get; set; }

    [JsonPropertyName("scriptTabs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MuteScriptTabSessionDto>? ScriptTabs { get; set; }

    [JsonPropertyName("activeScriptTab")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ActiveScriptTabIndex { get; set; }

    [JsonPropertyName("artTabs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MuteArtTabSessionDto>? ArtTabs { get; set; }

    [JsonPropertyName("activeArtTab")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ActiveArtTabIndex { get; set; }

    public MuteProjectSessionDto Clone() => new()
    {
        ActiveWorkspaceTab = ActiveWorkspaceTab,
        SelectedDirectoryRelative = SelectedDirectoryRelative,
        ScriptTabs = ScriptTabs?.Where(t => !string.IsNullOrWhiteSpace(t?.Path)).Select(t => t.Clone()).ToList(),
        ActiveScriptTabIndex = ActiveScriptTabIndex,
        ArtTabs = ArtTabs?.Where(t => !string.IsNullOrWhiteSpace(t?.Path)).Select(t => t.Clone()).ToList(),
        ActiveArtTabIndex = ActiveArtTabIndex
    };
}

file sealed class PreviewResolutionJsonConverter : JsonConverter<MutePreviewResolution>
{
    public override MutePreviewResolution Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String &&
            MutePreviewResolutionExtensions.TryParsePreset(reader.GetString(), out var parsed))
            return parsed;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num) &&
            Enum.IsDefined(typeof(MutePreviewResolution), num))
            return (MutePreviewResolution)num;
        return MutePreviewResolution.P720;
    }

    public override void Write(Utf8JsonWriter writer, MutePreviewResolution value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToShortLabel());
}

file sealed class PreviewScaleModeJsonConverter : JsonConverter<MutePreviewScaleMode>
{
    public override MutePreviewScaleMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String &&
            MutePreviewScaleModeExtensions.TryParseScaleMode(reader.GetString(), out var parsed))
            return parsed;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num) &&
            Enum.IsDefined(typeof(MutePreviewScaleMode), num))
            return (MutePreviewScaleMode)num;
        return MutePreviewScaleMode.Fit;
    }

    public override void Write(Utf8JsonWriter writer, MutePreviewScaleMode value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToSettingsToken());
}

file sealed class TabletInputApiJsonConverter : JsonConverter<MuteTabletInputApi>
{
    public override MuteTabletInputApi Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String &&
            MuteTabletInputApiExtensions.TryParseTabletInputApi(reader.GetString(), out var parsed))
            return parsed;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num) &&
            Enum.IsDefined(typeof(MuteTabletInputApi), num))
            return (MuteTabletInputApi)num;
        return MuteTabletInputApi.WindowsInk;
    }

    public override void Write(Utf8JsonWriter writer, MuteTabletInputApi value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToSettingsToken());
}

file sealed class LenientEnumJsonConverter<TEnum>(TEnum fallback) : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String &&
            Enum.TryParse<TEnum>(reader.GetString(), ignoreCase: true, out var parsed) &&
            Enum.IsDefined(parsed))
            return parsed;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
        {
            var cast = (TEnum)Enum.ToObject(typeof(TEnum), num);
            if (Enum.IsDefined(cast))
                return cast;
        }
        return fallback;
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

public sealed class MuteStudioSettings
{
    public static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var opts = new JsonSerializerOptions
        {
            WriteIndented = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            PropertyNameCaseInsensitive = true
        };
        opts.Converters.Add(new PreviewResolutionJsonConverter());
        opts.Converters.Add(new PreviewScaleModeJsonConverter());
        opts.Converters.Add(new TabletInputApiJsonConverter());
        opts.Converters.Add(new LenientEnumJsonConverter<MuteBrushKind>(MuteBrushKind.HardRound));
        opts.Converters.Add(new LenientEnumJsonConverter<MuteBrushAccumulationMode>(MuteBrushAccumulationMode.BuildUp));
        opts.Converters.Add(new LenientEnumJsonConverter<MuteBrushTipMaskKind>(MuteBrushTipMaskKind.None));
        opts.Converters.Add(new LenientEnumJsonConverter<MuteBrushTipRotationMode>(MuteBrushTipRotationMode.Fixed));
        opts.Converters.Add(new LenientEnumJsonConverter<MuteBrushGrainKind>(MuteBrushGrainKind.None));
        return opts;
    }

    public const float BuiltInDefaultAudioVolume = 0.20f;
    public const float BuiltInDefaultLeftPanelRatio = 0.48f;
    public const float BuiltInDefaultLeftTopRatio = 0.48f;
    public const float BuiltInDefaultLeftInspectorRatio = 0.44f;
    public const float BuiltInDefaultRightTopRatio = 0.72f;
    public const int MaxStoredProjectSessions = 24;

    public static float ClampLeftPanelRatio(float value) => Math.Clamp(value, 0.22f, 0.78f);
    public static float ClampLeftTopRatio(float value) => Math.Clamp(value, 0.20f, 0.80f);
    public static float ClampLeftInspectorRatio(float value) => Math.Clamp(value, 0.20f, 0.75f);
    public static float ClampRightTopRatio(float value) => Math.Clamp(value, 0.25f, 0.85f);

    [JsonIgnore]
    public string UserSettingsPath { get; }

    [JsonIgnore]
    public string UserSettingsBackupPath => UserSettingsPath + ".bak";

    [JsonIgnore]
    public string? LastLoadError { get; private set; }

    [JsonPropertyName("editor.wordWrap")]
    public bool EditorWordWrap { get; set; } = true;

    [JsonPropertyName("editor.quickSuggestions")]
    public bool EditorQuickSuggestions { get; set; } = true;

    [JsonPropertyName("editor.acceptSuggestionOnEnter")]
    public bool EditorAcceptSuggestionOnEnter { get; set; } = true;

    [JsonPropertyName("editor.autoClosingPairs")]
    public bool EditorAutoClosingPairs { get; set; } = true;

    [JsonPropertyName("editor.formatOnSave")]
    public bool EditorFormatOnSave { get; set; } = false;

    [JsonPropertyName("diagnostics.wordWrap")]
    public bool DiagnosticsWordWrap { get; set; } = true;

    [JsonPropertyName("audio.volume")]
    public float AudioVolume { get; set; } = BuiltInDefaultAudioVolume;

    [JsonPropertyName("audio.muted")]
    public bool AudioMuted { get; set; } = false;

    [JsonPropertyName("preview.resolution")]
    public MutePreviewResolution PreviewResolution { get; set; } = MutePreviewResolution.P720;

    [JsonPropertyName("preview.scaleMode")]
    public MutePreviewScaleMode PreviewScaleMode { get; set; } = MutePreviewScaleMode.Fit;

    [JsonPropertyName("preview.crispUi")]
    public bool PreviewCrispUi { get; set; } = true;

    [JsonPropertyName("workspace.leftPanelRatio")]
    public float WorkspaceLeftPanelRatio { get; set; } = BuiltInDefaultLeftPanelRatio;

    [JsonPropertyName("workspace.leftTopRatio")]
    public float WorkspaceLeftTopRatio { get; set; } = BuiltInDefaultLeftTopRatio;

    [JsonPropertyName("workspace.leftInspectorRatio")]
    public float WorkspaceLeftInspectorRatio { get; set; } = BuiltInDefaultLeftInspectorRatio;

    [JsonPropertyName("workspace.rightTopRatio")]
    public float WorkspaceRightTopRatio { get; set; } = BuiltInDefaultRightTopRatio;

    [JsonPropertyName("workspace.inspectorExpanded")]
    public bool WorkspaceInspectorExpanded { get; set; } = true;

    [JsonPropertyName("workspace.guidePinned")]
    public bool WorkspaceGuidePinned { get; set; } = false;

    [JsonPropertyName("art.tabletInputApi")]
    public MuteTabletInputApi ArtTabletInputApi { get; set; } = MuteTabletInputApi.WindowsInk;

    [JsonPropertyName("workspace.lastProjectPath")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastProjectPath { get; set; }

    [JsonPropertyName("workspace.recentProjects")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? PersistedRecentProjects
    {
        get => RecentProjects.Count > 0 ? RecentProjects : null;
        set
        {
            RecentProjects.Clear();
            if (value == null)
                return;
            foreach (string rawPath in value)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                    continue;
                string norm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawPath.Trim()));
                if (!RecentProjects.Any(existing => string.Equals(existing, norm, StringComparison.OrdinalIgnoreCase)))
                    RecentProjects.Add(norm);
                if (RecentProjects.Count >= 8)
                    break;
            }
        }
    }

    [JsonPropertyName("art.brushPresets")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MuteBrushPreset>? PersistedBrushPresets
    {
        get => HasCustomBrushPresets ? _customBrushPresets : null;
        set
        {
            if (value is not { Count: > 0 })
            {
                _customBrushPresets = null;
                return;
            }

            var loaded = new List<MuteBrushPreset>(value.Count);
            foreach (var p in value)
            {
                if (p == null)
                    continue;
                p.Sanitize("Brush", syncSizeToDefault: true);
                loaded.Add(p);
            }

            _customBrushPresets = loaded.Count > 0 && !MuteBrushPreset.PresetListsEqual(loaded, MuteBrushPreset.DefaultPresets)
                ? loaded
                : null;
        }
    }

    [JsonPropertyName("workspace.projectSessions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, MuteProjectSessionDto>? PersistedProjectSessions
    {
        get
        {
            if (_projectSessions.Count == 0)
                return null;

            var ordered = new Dictionary<string, MuteProjectSessionDto>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in _projectSessionOrder)
            {
                if (_projectSessions.TryGetValue(key, out var sess))
                    ordered[key] = sess.Clone();
            }
            foreach (var kv in _projectSessions)
            {
                if (!ordered.ContainsKey(kv.Key))
                    ordered[kv.Key] = kv.Value.Clone();
            }
            return ordered;
        }
        set
        {
            _projectSessions.Clear();
            _projectSessionOrder.Clear();
            if (value == null)
                return;

            foreach (var kv in value)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null)
                    continue;
                try
                {
                    string normKey = NormalizeProjectKey(kv.Key);
                    _projectSessions[normKey] = kv.Value.Clone();
                    if (!_projectSessionOrder.Any(k => string.Equals(k, normKey, StringComparison.OrdinalIgnoreCase)))
                        _projectSessionOrder.Add(normKey);
                    if (_projectSessionOrder.Count >= MaxStoredProjectSessions)
                        break;
                }
                catch
                {
                    // Skip invalid path keys
                }
            }
        }
    }

    private readonly Dictionary<string, MuteProjectSessionDto> _projectSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _projectSessionOrder = new();
    private List<MuteBrushPreset>? _customBrushPresets;

    [JsonIgnore]
    public List<string> RecentProjects { get; } = new();

    [JsonIgnore]
    public IReadOnlyDictionary<string, MuteProjectSessionDto> ProjectSessions => _projectSessions;

    [JsonIgnore]
    public bool HasCustomBrushPresets =>
        _customBrushPresets is { Count: > 0 } &&
        !MuteBrushPreset.PresetListsEqual(_customBrushPresets, MuteBrushPreset.DefaultPresets);

    [JsonConstructor]
    internal MuteStudioSettings()
    {
        UserSettingsPath = string.Empty;
    }

    public MuteStudioSettings(string userSettingsPath)
    {
        UserSettingsPath = Path.GetFullPath(userSettingsPath);
    }

    public static MuteStudioSettings Load(string? customDirectory = null)
    {
        string userDir = !string.IsNullOrWhiteSpace(customDirectory)
            ? Path.GetFullPath(customDirectory)
            : GetProductionUserDataDirectory();

        try
        {
            Directory.CreateDirectory(userDir);
        }
        catch
        {
            // Ignore directory creation errors if read-only
        }

        string userPath = Path.Combine(userDir, "user-settings.json");
        var settings = new MuteStudioSettings(userPath);
        settings.Reload();
        return settings;
    }

    public static string GetProductionUserDataDirectory()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
            appData = Path.GetTempPath();
        return Path.Combine(appData, "Mute Note Studios", "Mute Engine");
    }

    public List<MuteBrushPreset> GetBrushPresets()
    {
        if (_customBrushPresets is { Count: > 0 })
        {
            var list = new List<MuteBrushPreset>(_customBrushPresets.Count);
            foreach (var p in _customBrushPresets)
            {
                var copy = p.CloneExact();
                copy.Size = copy.DefaultSize;
                list.Add(copy);
            }
            return list;
        }

        return MuteBrushPreset.CreateDefaultPresets();
    }

    public void SetBrushPresets(IReadOnlyList<MuteBrushPreset>? presets, bool saveImmediately = true)
    {
        if (presets == null || presets.Count == 0 ||
            MuteBrushPreset.PresetListsEqual(presets, MuteBrushPreset.DefaultPresets))
        {
            _customBrushPresets = null;
        }
        else
        {
            var list = new List<MuteBrushPreset>(presets.Count);
            foreach (var p in presets)
            {
                if (p == null)
                    continue;
                var copy = p.CloneExact();
                copy.Sanitize("Brush", syncSizeToDefault: true);
                list.Add(copy);
            }
            _customBrushPresets = list.Count > 0 ? list : null;
        }

        if (saveImmediately)
        {
            SaveUserSettings();
        }
    }

    public void OverwriteBrushPresetAt(
        List<MuteBrushPreset> presets,
        int targetIndex,
        MuteBrushPreset draft,
        Action<string>? onStatusMessage = null)
    {
        ArgumentNullException.ThrowIfNull(presets);
        ArgumentNullException.ThrowIfNull(draft);
        if (presets.Count == 0)
            return;

        int idx = Math.Clamp(targetIndex, 0, presets.Count - 1);
        string fallbackName = presets[idx].Name;
        presets[idx].CopyFrom(draft);
        presets[idx].Sanitize(fallbackName, syncSizeToDefault: true);

        SetBrushPresets(presets);
        onStatusMessage?.Invoke($"Overwrote brush preset '{presets[idx].Name}' ({presets[idx].DefaultSize:0.#}px).");
    }

    public int SaveNewBrushPreset(
        List<MuteBrushPreset> presets,
        MuteBrushPreset draft,
        Action<string>? onStatusMessage = null)
    {
        ArgumentNullException.ThrowIfNull(presets);
        ArgumentNullException.ThrowIfNull(draft);
        var created = draft.CloneExact();
        created.IsCustom = true;
        created.Sanitize("Custom Brush", syncSizeToDefault: true);

        presets.Add(created);
        SetBrushPresets(presets);
        onStatusMessage?.Invoke($"Saved new brush preset '{created.Name}' ({created.DefaultSize:0.#}px).");
        return presets.Count - 1;
    }

    public bool TryDeleteBrushPresetAt(
        List<MuteBrushPreset> presets,
        ref int activePresetIndex,
        Action<string>? onStatusMessage = null)
    {
        ArgumentNullException.ThrowIfNull(presets);
        if (presets.Count <= 1)
        {
            onStatusMessage?.Invoke("At least one brush preset must remain.");
            return false;
        }

        int idx = Math.Clamp(activePresetIndex, 0, presets.Count - 1);
        string removedName = presets[idx].Name;
        presets.RemoveAt(idx);
        activePresetIndex = Math.Clamp(activePresetIndex, 0, presets.Count - 1);
        SetBrushPresets(presets);
        onStatusMessage?.Invoke($"Deleted brush preset '{removedName}'.");
        return true;
    }

    public void ResetBrushPresetsToDefaults(bool saveImmediately = true)
    {
        _customBrushPresets = null;
        if (saveImmediately)
        {
            SaveUserSettings();
        }
    }

    public static string NormalizeProjectKey(string projectRootDirectory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRootDirectory.Trim()));

    public bool TryGetProjectSession(string projectRootDirectory, out MuteProjectSessionDto session)
    {
        session = null!;
        if (string.IsNullOrWhiteSpace(projectRootDirectory))
            return false;

        try
        {
            string norm = NormalizeProjectKey(projectRootDirectory);
            if (_projectSessions.TryGetValue(norm, out var found) && found != null)
            {
                session = found.Clone();
                return true;
            }
        }
        catch
        {
            // Ignore invalid path
        }
        return false;
    }

    public void SetProjectSession(string projectRootDirectory, MuteProjectSessionDto session, bool saveImmediately = true)
    {
        if (string.IsNullOrWhiteSpace(projectRootDirectory) || session == null)
            return;

        string norm = NormalizeProjectKey(projectRootDirectory);
        _projectSessions[norm] = session.Clone();
        _projectSessionOrder.RemoveAll(k => string.Equals(k, norm, StringComparison.OrdinalIgnoreCase));
        _projectSessionOrder.Insert(0, norm);

        while (_projectSessionOrder.Count > MaxStoredProjectSessions)
        {
            int removeIdx = _projectSessionOrder.Count - 1;
            for (int i = _projectSessionOrder.Count - 1; i >= 0; i--)
            {
                string candidate = _projectSessionOrder[i];
                bool isPinned = (!string.IsNullOrWhiteSpace(LastProjectPath) &&
                                 string.Equals(candidate, LastProjectPath, StringComparison.OrdinalIgnoreCase)) ||
                                RecentProjects.Any(r => string.Equals(r, candidate, StringComparison.OrdinalIgnoreCase));
                if (!isPinned)
                {
                    removeIdx = i;
                    break;
                }
            }

            string evicted = _projectSessionOrder[removeIdx];
            _projectSessionOrder.RemoveAt(removeIdx);
            _projectSessions.Remove(evicted);
        }

        if (saveImmediately)
        {
            SaveUserSettings();
        }
    }

    public void RecordOpenedProject(string projectRootDirectory)
    {
        if (string.IsNullOrWhiteSpace(projectRootDirectory))
            return;

        string normalized = NormalizeProjectKey(projectRootDirectory);
        LastProjectPath = normalized;

        RecentProjects.RemoveAll(p => string.Equals(
            NormalizeProjectKey(p),
            normalized,
            StringComparison.OrdinalIgnoreCase));
        RecentProjects.Insert(0, normalized);
        while (RecentProjects.Count > 8)
            RecentProjects.RemoveAt(RecentProjects.Count - 1);

        SaveUserSettings();
    }

    public void Reload()
    {
        LastLoadError = null;
        ApplyScalarDefaults();
        LastProjectPath = null;
        RecentProjects.Clear();
        _projectSessions.Clear();
        _projectSessionOrder.Clear();
        _customBrushPresets = null;

        if (!File.Exists(UserSettingsPath))
        {
            SaveUserSettings();
            return;
        }

        try
        {
            string userJson = File.ReadAllText(UserSettingsPath);
            if (string.IsNullOrWhiteSpace(userJson))
                return;

            var loaded = JsonSerializer.Deserialize<MuteStudioSettings>(userJson, JsonOptions);
            if (loaded == null)
                return;

            CopyFromLoaded(loaded);
            SanitizeValues();
        }
        catch (Exception ex)
        {
            // Preserve malformed user-settings.json as .bak before falling back to built-in defaults
            LastLoadError = ex.Message;
            try
            {
                if (File.Exists(UserSettingsPath))
                {
                    File.Copy(UserSettingsPath, UserSettingsBackupPath, overwrite: true);
                }
            }
            catch
            {
                // Ignore backup write errors
            }
        }
    }

    public void SaveUserSettings()
    {
        try
        {
            SanitizeValues();
            string? dir = Path.GetDirectoryName(UserSettingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(UserSettingsPath, json + "\n");
        }
        catch
        {
            // Ignore write errors
        }
    }

    public void ResetToDefaults()
    {
        ApplyScalarDefaults();
        _customBrushPresets = null;
        SaveUserSettings();
    }

    private void ApplyScalarDefaults()
    {
        var defaults = new MuteStudioSettings();
        EditorWordWrap = defaults.EditorWordWrap;
        EditorQuickSuggestions = defaults.EditorQuickSuggestions;
        EditorAcceptSuggestionOnEnter = defaults.EditorAcceptSuggestionOnEnter;
        EditorAutoClosingPairs = defaults.EditorAutoClosingPairs;
        EditorFormatOnSave = defaults.EditorFormatOnSave;
        DiagnosticsWordWrap = defaults.DiagnosticsWordWrap;
        AudioVolume = defaults.AudioVolume;
        AudioMuted = defaults.AudioMuted;
        PreviewResolution = defaults.PreviewResolution;
        PreviewScaleMode = defaults.PreviewScaleMode;
        PreviewCrispUi = defaults.PreviewCrispUi;
        WorkspaceLeftPanelRatio = defaults.WorkspaceLeftPanelRatio;
        WorkspaceLeftTopRatio = defaults.WorkspaceLeftTopRatio;
        WorkspaceLeftInspectorRatio = defaults.WorkspaceLeftInspectorRatio;
        WorkspaceRightTopRatio = defaults.WorkspaceRightTopRatio;
        WorkspaceInspectorExpanded = defaults.WorkspaceInspectorExpanded;
        WorkspaceGuidePinned = defaults.WorkspaceGuidePinned;
        ArtTabletInputApi = defaults.ArtTabletInputApi;
    }

    private void CopyFromLoaded(MuteStudioSettings loaded)
    {
        EditorWordWrap = loaded.EditorWordWrap;
        EditorQuickSuggestions = loaded.EditorQuickSuggestions;
        EditorAcceptSuggestionOnEnter = loaded.EditorAcceptSuggestionOnEnter;
        EditorAutoClosingPairs = loaded.EditorAutoClosingPairs;
        EditorFormatOnSave = loaded.EditorFormatOnSave;
        DiagnosticsWordWrap = loaded.DiagnosticsWordWrap;
        AudioVolume = loaded.AudioVolume;
        AudioMuted = loaded.AudioMuted;
        PreviewResolution = loaded.PreviewResolution;
        PreviewScaleMode = loaded.PreviewScaleMode;
        PreviewCrispUi = loaded.PreviewCrispUi;
        WorkspaceLeftPanelRatio = loaded.WorkspaceLeftPanelRatio;
        WorkspaceLeftTopRatio = loaded.WorkspaceLeftTopRatio;
        WorkspaceLeftInspectorRatio = loaded.WorkspaceLeftInspectorRatio;
        WorkspaceRightTopRatio = loaded.WorkspaceRightTopRatio;
        WorkspaceInspectorExpanded = loaded.WorkspaceInspectorExpanded;
        WorkspaceGuidePinned = loaded.WorkspaceGuidePinned;
        ArtTabletInputApi = loaded.ArtTabletInputApi;
        LastProjectPath = !string.IsNullOrWhiteSpace(loaded.LastProjectPath)
            ? NormalizeProjectKey(loaded.LastProjectPath)
            : null;
        PersistedRecentProjects = loaded.RecentProjects;
        PersistedBrushPresets = loaded._customBrushPresets;
        PersistedProjectSessions = loaded.PersistedProjectSessions;
    }

    private void SanitizeValues()
    {
        AudioVolume = float.IsFinite(AudioVolume)
            ? MathF.Round(Math.Clamp(AudioVolume, 0.0f, 1.0f) * 100.0f) / 100.0f
            : BuiltInDefaultAudioVolume;
        WorkspaceLeftPanelRatio = float.IsFinite(WorkspaceLeftPanelRatio)
            ? MathF.Round(ClampLeftPanelRatio(WorkspaceLeftPanelRatio), 4)
            : BuiltInDefaultLeftPanelRatio;
        WorkspaceLeftTopRatio = float.IsFinite(WorkspaceLeftTopRatio)
            ? MathF.Round(ClampLeftTopRatio(WorkspaceLeftTopRatio), 4)
            : BuiltInDefaultLeftTopRatio;
        WorkspaceLeftInspectorRatio = float.IsFinite(WorkspaceLeftInspectorRatio)
            ? MathF.Round(ClampLeftInspectorRatio(WorkspaceLeftInspectorRatio), 4)
            : BuiltInDefaultLeftInspectorRatio;
        WorkspaceRightTopRatio = float.IsFinite(WorkspaceRightTopRatio)
            ? MathF.Round(ClampRightTopRatio(WorkspaceRightTopRatio), 4)
            : BuiltInDefaultRightTopRatio;
    }
}
