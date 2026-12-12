using Brutal.ImGuiApi;
using Brutal.Numerics;
using MuteEngine.Core.Art;

namespace MuteEngine.Studio.Editor.Panels.ArtStudio;

/// <summary>
/// Krita-style Color Selector panel featuring a circular Hue ring, an inner HSV Saturation/Value triangle,
/// and explicit RGB (0-255) and Brightness (0-100%) sliders on the bottom.
/// </summary>
public sealed class ArtColorSelectorPanel
{
    private const int HueRingSegments = 64;
    private const int TriSubdiv = 12;

    private static readonly float2[] HueRingUnitDirs = CreateHueRingUnitDirs();
    private static readonly uint[] HueRingSegmentColors = CreateHueRingColors();

    private static float2[] CreateHueRingUnitDirs()
    {
        var dirs = new float2[HueRingSegments + 1];
        for (int i = 0; i <= HueRingSegments; i++)
        {
            float a = ((float)i / HueRingSegments) * MathF.Tau;
            dirs[i] = new float2(MathF.Cos(a), MathF.Sin(a));
        }
        return dirs;
    }

    private static uint[] CreateHueRingColors()
    {
        var cols = new uint[HueRingSegments];
        for (int i = 0; i < HueRingSegments; i++)
        {
            float3 c = HsvToRgb((float)i / HueRingSegments, 1.0f, 1.0f);
            cols[i] = MuteStudioTheme.PackCol(
                (byte)(c.X * 255.0f),
                (byte)(c.Y * 255.0f),
                (byte)(c.Z * 255.0f),
                255);
        }
        return cols;
    }

    private float _hue = 0.58f;        // 0..1 (0..360 deg)
    private float _saturation = 0.78f; // 0..1
    private float _value = 0.92f;      // 0..1
    private bool _draggingHueRing;
    private bool _draggingSvTriangle;

    public float3 ActiveColorRgb
    {
        get => HsvToRgb(_hue, _saturation, _value);
        set
        {
            RgbToHsv(
                Math.Clamp(value.X, 0.0f, 1.0f),
                Math.Clamp(value.Y, 0.0f, 1.0f),
                Math.Clamp(value.Z, 0.0f, 1.0f),
                out float h,
                out float s,
                out float v);
            if (s > 0.001f)
                _hue = h;
            _saturation = s;
            _value = v;
        }
    }

    public (byte R, byte G, byte B) ActiveColorBytes
    {
        get
        {
            float3 rgb = ActiveColorRgb;
            return (
                (byte)Math.Clamp((int)MathF.Round(rgb.X * 255.0f), 0, 255),
                (byte)Math.Clamp((int)MathF.Round(rgb.Y * 255.0f), 0, 255),
                (byte)Math.Clamp((int)MathF.Round(rgb.Z * 255.0f), 0, 255));
        }
        set
        {
            ActiveColorRgb = new float3(value.R / 255.0f, value.G / 255.0f, value.B / 255.0f);
        }
    }

    public void SetFromBytes(byte r, byte g, byte b) => ActiveColorBytes = (r, g, b);

    public void Draw(float x, float y, float width, float height)
    {
        ImGui.SetNextWindowPos(new float2(x, y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Always);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings |
                    ImGuiWindowFlags.NoBringToFrontOnFocus;

        if (ImGui.Begin("##ArtStudioColorSelectorPanel", flags))
        {
            var (r8, g8, b8) = ActiveColorBytes;
            ImGui.AlignTextToFramePadding();
            ImGui.Text("COLOR SELECTOR"u8);

            // Right-aligned current color swatch & hex readout
            string hexStr = $"#{r8:X2}{g8:X2}{b8:X2}";
            float hexW = ImGui.CalcTextSize(hexStr).X + 32.0f;
            float rightX = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - hexW;
            ImGui.SameLine();
            if (rightX > ImGui.GetCursorPosX())
                ImGui.SetCursorPosX(rightX);

            var dl = ImGui.GetWindowDrawList();
            float2 swatchMin = ImGui.GetCursorScreenPos() + new float2(0.0f, 2.0f);
            float2 swatchMax = swatchMin + new float2(20.0f, 15.0f);
            uint activeColU32 = MuteStudioTheme.PackCol(r8, g8, b8, 255);
            dl.AddRectFilled(swatchMin, swatchMax, activeColU32, 3.0f);
            dl.AddRect(swatchMin, swatchMax, MuteStudioTheme.PackCol(220, 225, 235, 200), 3.0f);
            ImGui.Dummy(new float2(24.0f, 16.0f));
            ImGui.SameLine(0.0f, 4.0f);
            ImGui.TextDisabled(hexStr);

            ImGui.Separator();

            float2 avail = ImGui.GetContentRegionAvail();
            const float slidersHeight = 96.0f;
            float wheelAreaH = MathF.Max(84.0f, avail.Y - slidersHeight);
            float diameter = MathF.Min(avail.X - 8.0f, wheelAreaH - 6.0f);
            diameter = MathF.Max(72.0f, diameter);

            float2 cursorStart = ImGui.GetCursorScreenPos();
            float2 center = new(
                MathF.Floor(cursorStart.X + avail.X * 0.5f),
                MathF.Floor(cursorStart.Y + wheelAreaH * 0.5f));

            float outerRadius = diameter * 0.5f;
            float ringThickness = Math.Clamp(diameter * 0.12f, 10.0f, 18.0f);
            float innerRadius = outerRadius - ringThickness;
            float triRadius = innerRadius - 3.0f;

            ImGui.InvisibleButton("##KritaColorWheelHitbox"u8, new float2(MathF.Max(16.0f, avail.X), wheelAreaH));
            bool hovered = ImGui.IsItemHovered();
            var io = ImGui.GetIO();
            float2 mp = io.MousePos;

            // Compute equilateral HSV triangle vertices rotated to current Hue angle
            float hueAngle = _hue * MathF.Tau;
            float2 vHue = new(
                center.X + MathF.Cos(hueAngle) * triRadius,
                center.Y + MathF.Sin(hueAngle) * triRadius);
            float2 vWhite = new(
                center.X + MathF.Cos(hueAngle + MathF.Tau / 3.0f) * triRadius,
                center.Y + MathF.Sin(hueAngle + MathF.Tau / 3.0f) * triRadius);
            float2 vBlack = new(
                center.X + MathF.Cos(hueAngle + 2.0f * MathF.Tau / 3.0f) * triRadius,
                center.Y + MathF.Sin(hueAngle + 2.0f * MathF.Tau / 3.0f) * triRadius);

            // Handle mouse interaction on Hue Ring & Inner HSV Triangle
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                _draggingHueRing = false;
                _draggingSvTriangle = false;
            }
            else if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                float dist = float2.Distance(mp, center);
                if (dist >= innerRadius - 2.0f && dist <= outerRadius + 4.0f)
                {
                    _draggingHueRing = true;
                }
                else if (dist < innerRadius)
                {
                    _draggingSvTriangle = true;
                }
            }

            if (_draggingHueRing)
            {
                float angle = MathF.Atan2(mp.Y - center.Y, mp.X - center.X);
                if (angle < 0.0f)
                    angle += MathF.Tau;
                _hue = Math.Clamp(angle / MathF.Tau, 0.0f, 1.0f);
            }
            else if (_draggingSvTriangle)
            {
                SampleTriangleBarycentric(mp, vHue, vWhite, vBlack, out _saturation, out _value);
            }

            // Recompute rotated triangle vertices after any Hue update
            hueAngle = _hue * MathF.Tau;
            vHue = new float2(
                center.X + MathF.Cos(hueAngle) * triRadius,
                center.Y + MathF.Sin(hueAngle) * triRadius);
            vWhite = new float2(
                center.X + MathF.Cos(hueAngle + MathF.Tau / 3.0f) * triRadius,
                center.Y + MathF.Sin(hueAngle + MathF.Tau / 3.0f) * triRadius);
            vBlack = new float2(
                center.X + MathF.Cos(hueAngle + 2.0f * MathF.Tau / 3.0f) * triRadius,
                center.Y + MathF.Sin(hueAngle + 2.0f * MathF.Tau / 3.0f) * triRadius);

            // 1. Render Circular Hue Ring (64 precomputed unit vectors & colors — zero Sin/Cos/HsvToRgb per frame)
            for (int i = 0; i < HueRingSegments; i++)
            {
                float2 d0 = HueRingUnitDirs[i];
                float2 d1 = HueRingUnitDirs[i + 1];

                float2 p0Out = center + d0 * outerRadius;
                float2 p1Out = center + d1 * outerRadius;
                float2 p1In = center + d1 * innerRadius;
                float2 p0In = center + d0 * innerRadius;

                dl.AddQuadFilled(p0Out, p1Out, p1In, p0In, HueRingSegmentColors[i]);
            }
            dl.AddCircle(center, outerRadius, MuteStudioTheme.PackCol(30, 34, 42, 220), HueRingSegments, 1.2f);
            dl.AddCircle(center, innerRadius, MuteStudioTheme.PackCol(30, 34, 42, 220), HueRingSegments, 1.2f);

            // Hue indicator handle on ring
            float midRingR = (outerRadius + innerRadius) * 0.5f;
            float2 hueMarker = new(
                center.X + MathF.Cos(hueAngle) * midRingR,
                center.Y + MathF.Sin(hueAngle) * midRingR);
            dl.AddCircle(hueMarker, ringThickness * 0.45f, MuteStudioTheme.PackCol(0, 0, 0, 230), 16, 2.5f);
            dl.AddCircle(hueMarker, ringThickness * 0.45f, MuteStudioTheme.PackCol(255, 255, 255, 245), 16, 1.3f);

            // 2. Render Inner HSV Triangle (compute each grid vertex once instead of 4-6x redundant evaluations)
            const int stride = TriSubdiv + 1;
            Span<float2> triPts = stackalloc float2[stride * stride];
            Span<uint> triCols = stackalloc uint[stride * stride];

            for (int i = 0; i <= TriSubdiv; i++)
            {
                for (int j = 0; j <= TriSubdiv - i; j++)
                {
                    int vIdx = i * stride + j;
                    triPts[vIdx] = BarycentricPoint(i, j, TriSubdiv, vHue, vWhite, vBlack, out triCols[vIdx]);
                }
            }

            for (int i = 0; i < TriSubdiv; i++)
            {
                for (int j = 0; j < TriSubdiv - i; j++)
                {
                    int idxA = i * stride + j;
                    int idxB = (i + 1) * stride + j;
                    int idxC = i * stride + (j + 1);
                    dl.AddTriangleFilled(triPts[idxA], triPts[idxB], triPts[idxC], triCols[idxA]);

                    if (i + j + 1 < TriSubdiv)
                    {
                        int idxD = (i + 1) * stride + (j + 1);
                        dl.AddTriangleFilled(triPts[idxB], triPts[idxD], triPts[idxC], triCols[idxD]);
                    }
                }
            }
            dl.AddTriangle(vHue, vWhite, vBlack, MuteStudioTheme.PackCol(35, 38, 46, 220), 1.3f);

            // SV indicator cursor inside triangle
            float wHue = _saturation * _value;
            float wWhite = (1.0f - _saturation) * _value;
            float wBlack = 1.0f - _value;
            float2 svMarker = vHue * wHue + vWhite * wWhite + vBlack * wBlack;
            dl.AddCircle(svMarker, 5.0f, MuteStudioTheme.PackCol(0, 0, 0, 235), 16, 2.4f);
            dl.AddCircle(svMarker, 5.0f, MuteStudioTheme.PackCol(255, 255, 255, 245), 16, 1.3f);

            // 3. Bottom Sliders: R, G, B, and Brightness (Value)
            var (curR, curG, curB) = ActiveColorBytes;
            int rInt = curR;
            int gInt = curG;
            int bInt = curB;
            int vPercent = (int)MathF.Round(_value * 100.0f);

            ImGui.PushItemWidth(MathF.Max(60.0f, ImGui.GetContentRegionAvail().X - 38.0f));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(4.0f, 1.5f));

            if (ImGui.SliderInt("R##ArtColorR"u8, ref rInt, 0, 255))
            {
                ActiveColorBytes = ((byte)Math.Clamp(rInt, 0, 255), curG, curB);
            }

            if (ImGui.SliderInt("G##ArtColorG"u8, ref gInt, 0, 255))
            {
                ActiveColorBytes = (curR, (byte)Math.Clamp(gInt, 0, 255), curB);
            }

            if (ImGui.SliderInt("B##ArtColorB"u8, ref bInt, 0, 255))
            {
                ActiveColorBytes = (curR, curG, (byte)Math.Clamp(bInt, 0, 255));
            }

            if (ImGui.SliderInt("Brt##ArtColorBrightness"u8, ref vPercent, 0, 100))
            {
                _value = Math.Clamp(vPercent / 100.0f, 0.0f, 1.0f);
            }

            ImGui.PopStyleVar();
            ImGui.PopItemWidth();
        }
        ImGui.End();
    }

    private float2 BarycentricPoint(
        int i,
        int j,
        int n,
        float2 vHue,
        float2 vWhite,
        float2 vBlack,
        out uint packedColor)
    {
        float wHue = (float)i / n;
        float wWhite = (float)j / n;
        float wBlack = MathF.Max(0.0f, 1.0f - wHue - wWhite);

        float val = Math.Clamp(1.0f - wBlack, 0.0f, 1.0f);
        float sat = val > 0.0001f ? Math.Clamp(wHue / val, 0.0f, 1.0f) : 0.0f;

        float3 rgb = HsvToRgb(_hue, sat, val);
        packedColor = MuteStudioTheme.PackCol(
            (byte)Math.Clamp((int)(rgb.X * 255.0f), 0, 255),
            (byte)Math.Clamp((int)(rgb.Y * 255.0f), 0, 255),
            (byte)Math.Clamp((int)(rgb.Z * 255.0f), 0, 255),
            255);

        return vHue * wHue + vWhite * wWhite + vBlack * wBlack;
    }

    private static void SampleTriangleBarycentric(
        float2 pt,
        float2 vHue,
        float2 vWhite,
        float2 vBlack,
        out float saturation,
        out float value)
    {
        float2 v0 = vWhite - vHue;
        float2 v1 = vBlack - vHue;
        float2 v2 = pt - vHue;

        float d00 = float2.Dot(v0, v0);
        float d01 = float2.Dot(v0, v1);
        float d11 = float2.Dot(v1, v1);
        float d20 = float2.Dot(v2, v0);
        float d21 = float2.Dot(v2, v1);

        float denom = d00 * d11 - d01 * d01;
        if (MathF.Abs(denom) < 1e-5f)
        {
            saturation = 1.0f;
            value = 1.0f;
            return;
        }

        float wWhite = (d11 * d20 - d01 * d21) / denom;
        float wBlack = (d00 * d21 - d01 * d20) / denom;
        float wHue = 1.0f - wWhite - wBlack;

        // Clamp barycentric weights to triangle simplex
        wHue = MathF.Max(0.0f, wHue);
        wWhite = MathF.Max(0.0f, wWhite);
        wBlack = MathF.Max(0.0f, wBlack);
        float sum = wHue + wWhite + wBlack;
        if (sum > 0.0001f)
        {
            wHue /= sum;
            wWhite /= sum;
            wBlack /= sum;
        }

        value = Math.Clamp(1.0f - wBlack, 0.0f, 1.0f);
        saturation = value > 0.0001f ? Math.Clamp(wHue / value, 0.0f, 1.0f) : 0.0f;
    }

    public static float3 HsvToRgb(float h, float s, float v) =>
        MuteArtColor.HsvToRgb(h, s, v);

    public static void RgbToHsv(float r, float g, float b, out float h, out float s, out float v) =>
        MuteArtColor.RgbToHsv(r, g, b, out h, out s, out v);
}
