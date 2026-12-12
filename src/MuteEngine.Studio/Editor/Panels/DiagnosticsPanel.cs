using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Scripting;

namespace MuteEngine.Studio.Editor.Panels;

public static class DiagnosticsPanel
{
    private static readonly List<string> ScratchWrappedLines = new();

    public static bool ShowEntireProject { get; set; }
    public static float2 LastScopeToggleButtonCenter { get; private set; }

    public static void Draw(
        float x,
        float y,
        float width,
        float height,
        OpenScriptTab? activeTab,
        bool wordWrap,
        Action<int, int> onSelectDiagnosticLocation,
        IReadOnlyList<MuteDiagnostic>? projectDiagnostics = null,
        Action<MuteDiagnostic>? onActivateDiagnostic = null)
    {
        ImGui.SetNextWindowPos(new float2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus;
        if (ImGui.Begin("##LeftBottomDiagnosticsPanel", flags))
        {
            IReadOnlyList<MuteDiagnostic> diags = (ShowEntireProject && projectDiagnostics != null)
                ? projectDiagnostics
                : (activeTab?.Parsed.Diagnostics ?? []);
            int errorCount = diags.Count(d => d.Severity == MuteDiagnosticSeverity.Error);
            int warnCount = diags.Count(d => d.Severity == MuteDiagnosticSeverity.Warning);

            float4 errColor = MuteStudioTheme.ErrorTextColor;
            float4 warnColor = MuteStudioTheme.WarningTextColor;

            ImGui.AlignTextToFramePadding();
            ImGui.Text("ERRORS & WARNINGS | "u8);
            ImGui.SameLine(0.0f, 0.0f);
            if (errorCount > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, errColor);
                ImGui.Text($"Errors: {errorCount}");
                ImGui.PopStyleColor();
            }
            else
            {
                ImGui.Text($"Errors: {errorCount}");
            }

            ImGui.SameLine(0.0f, 0.0f);
            ImGui.Text(" | "u8);
            ImGui.SameLine(0.0f, 0.0f);
            if (warnCount > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, warnColor);
                ImGui.Text($"Warnings: {warnCount}");
                ImGui.PopStyleColor();
            }
            else
            {
                ImGui.Text($"Warnings: {warnCount}");
            }

            if (projectDiagnostics != null)
            {
                string scopeText = ShowEntireProject ? "Scope: Project" : "Scope: File";
                float btnW = ImGui.CalcTextSize(scopeText).X + 14.0f;
                float rightX = ImGui.GetWindowWidth() - btnW - 8.0f;
                if (rightX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + 8.0f)
                {
                    ImGui.SameLine(rightX);
                    if (ImGui.SmallButton($"{scopeText}##DiagScopeBtn"))
                    {
                        ShowEntireProject = !ShowEntireProject;
                    }
                    LastScopeToggleButtonCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(ShowEntireProject
                            ? "Showing diagnostics across all non-ignored project scripts & config files — Click to show Active File only"u8
                            : "Showing diagnostics for the Active File — Click to inspect Entire Project"u8);
                    }
                }
            }

            ImGui.Separator();

            var scrollFlags = wordWrap ? ImGuiWindowFlags.None : ImGuiWindowFlags.HorizontalScrollbar;
            if (ImGui.BeginChild("##DiagnosticsScrollList", new float2(0, 0), ImGuiChildFlags.None, scrollFlags))
            {
                if (diags.Count == 0)
                {
                    ImGui.TextDisabled("OK: No syntax errors, banned keywords, or missing assets."u8);
                }
                else
                {
                    var dl = ImGui.GetWindowDrawList();
                    float lineHeight = ImGui.GetTextLineHeightWithSpacing();
                    float availWidth = MathF.Max(60.0f, ImGui.GetContentRegionAvail().X - 8.0f);
                    uint errU32 = MuteStudioTheme.PackCol(245, 92, 92, 255);
                    uint warnU32 = MuteStudioTheme.PackCol(245, 199, 66, 255);

                    for (int i = 0; i < diags.Count; i++)
                    {
                        var d = diags[i];
                        bool isErr = d.Severity == MuteDiagnosticSeverity.Error;
                        string prefix = isErr ? "[ERR]" : "[WARN]";
                        float4 rowColor = isErr ? errColor : warnColor;
                        uint rowColorU32 = isErr ? errU32 : warnU32;

                        bool isScriptDiag = activeTab != null &&
                                            string.Equals(d.FilePath, activeTab.FullPath, StringComparison.OrdinalIgnoreCase);
                        string locationLabel = isScriptDiag
                            ? $"(Ln {d.Line + 1}, Col {d.Column + 1})"
                            : $"({Path.GetFileName(d.FilePath)}:Ln {d.Line + 1}, Col {d.Column + 1})";

                        string fullText = $"{prefix} {d.Code} {locationLabel}: {d.Message}";

                        bool clicked;
                        if (!wordWrap)
                        {
                            ImGui.PushStyleColor(ImGuiCol.Text, rowColor);
                            clicked = ImGui.Selectable($"{fullText}##DiagRow_{i}");
                            ImGui.PopStyleColor();
                        }
                        else
                        {
                            MuteDialogueStyle.WrapTextToWidth(
                                fullText,
                                availWidth,
                                s => ImGui.CalcTextSize(s).X,
                                ScratchWrappedLines);
                            float rowHeight = MathF.Max(lineHeight, ScratchWrappedLines.Count * lineHeight + 2.0f);
                            clicked = ImGui.Selectable($"##DiagRow_{i}", false, ImGuiSelectableFlags.None, new float2(0.0f, rowHeight));
                            float2 rowMin = ImGui.GetItemRectMin();

                            for (int wIdx = 0; wIdx < ScratchWrappedLines.Count; wIdx++)
                            {
                                dl.AddText(
                                    new float2(rowMin.X + 2.0f, rowMin.Y + 1.0f + wIdx * lineHeight),
                                    rowColorU32,
                                    ScratchWrappedLines[wIdx]);
                            }
                        }

                        if (clicked)
                        {
                            if (onActivateDiagnostic != null)
                            {
                                onActivateDiagnostic(d);
                            }
                            else if (isScriptDiag)
                            {
                                onSelectDiagnosticLocation(d.Line, d.Column);
                            }
                        }
                    }
                }
            }
            ImGui.EndChild();
        }
        ImGui.End();
    }
}
