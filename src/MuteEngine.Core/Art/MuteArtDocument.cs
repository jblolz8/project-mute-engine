using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MuteEngine.Core.Art;

public readonly record struct MuteArtIntRect(int X, int Y, int Width, int Height)
{
    public static MuteArtIntRect Empty => default;

    public bool IsEmpty => Width <= 0 || Height <= 0;
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public static MuteArtIntRect FromMinMax(int minX, int minY, int maxXInclusive, int maxYInclusive)
    {
        if (maxXInclusive < minX || maxYInclusive < minY)
            return Empty;
        return new MuteArtIntRect(minX, minY, maxXInclusive - minX + 1, maxYInclusive - minY + 1);
    }

    public MuteArtIntRect Clamp(int canvasWidth, int canvasHeight)
    {
        if (IsEmpty || canvasWidth <= 0 || canvasHeight <= 0)
            return Empty;

        int x0 = Math.Max(0, X);
        int y0 = Math.Max(0, Y);
        int x1 = Math.Min(canvasWidth, X + Width);
        int y1 = Math.Min(canvasHeight, Y + Height);
        if (x1 <= x0 || y1 <= y0)
            return Empty;

        return new MuteArtIntRect(x0, y0, x1 - x0, y1 - y0);
    }

    public MuteArtIntRect Union(MuteArtIntRect other)
    {
        if (IsEmpty)
            return other;
        if (other.IsEmpty)
            return this;

        int x0 = Math.Min(X, other.X);
        int y0 = Math.Min(Y, other.Y);
        int x1 = Math.Max(Right, other.Right);
        int y1 = Math.Max(Bottom, other.Bottom);
        return new MuteArtIntRect(x0, y0, x1 - x0, y1 - y0);
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<MuteArtBlendMode>))]
public enum MuteArtBlendMode
{
    Normal,
    Multiply,
    Screen,
    Overlay,
    Add
}

public sealed class MuteArtLayer
{
    public int Id { get; set; }
    public string Name { get; set; } = "Layer 1";
    public bool IsGroup { get; set; }
    public int ParentGroupId { get; set; } = -1;
    public bool IsVisible { get; set; } = true;
    public bool IsLocked { get; set; }
    public bool InheritAlpha { get; set; }
    public float Opacity { get; set; } = 1.0f;
    public MuteArtBlendMode BlendMode { get; set; } = MuteArtBlendMode.Normal;

    [JsonIgnore]
    public byte[] PixelsRgba { get; set; } = [];

    public MuteArtLayer Clone(bool clonePixels = true)
    {
        return new MuteArtLayer
        {
            Id = Id,
            Name = Name,
            IsGroup = IsGroup,
            ParentGroupId = ParentGroupId,
            IsVisible = IsVisible,
            IsLocked = IsLocked,
            InheritAlpha = InheritAlpha,
            Opacity = Opacity,
            BlendMode = BlendMode,
            PixelsRgba = clonePixels && PixelsRgba.Length > 0 ? (byte[])PixelsRgba.Clone() : PixelsRgba
        };
    }
}

public sealed class MuteArtManifest
{
    public int Version { get; set; } = 1;
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int NextLayerId { get; set; } = 2;
    public int ActiveLayerId { get; set; } = 1;
    public List<MuteArtLayer> Layers { get; set; } = new();
}

/// <summary>
/// Represents a layered Mute Art (<c>.mart</c>) document.
/// Stored on disk using the <c>MART100\0</c> binary chunk container format
/// (UTF-8 JSON manifest + ZLib-compressed RGBA8888 layer pixel buffers).
/// </summary>
public sealed class MuteArtDocument
{
    private static readonly byte[] MagicBytes = "MART100\0"u8.ToArray();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public int Width { get; private set; }
    public int Height { get; private set; }
    public int NextLayerId { get; private set; } = 1;
    public int ActiveLayerId { get; set; } = -1;

    /// <summary>
    /// Ordered from bottom-most layer (index 0) to top-most layer (index Count - 1).
    /// UI panels display this stack top-to-bottom (Count - 1 down to 0).
    /// </summary>
    public List<MuteArtLayer> Layers { get; } = new();

    public MuteArtDocument(int width, int height, bool createDefaultLayer = true, byte4? initialFillColor = null)
    {
        Width = Math.Clamp(width, 1, 8192);
        Height = Math.Clamp(height, 1, 8192);

        if (createDefaultLayer)
        {
            var layer = AddNewLayer("Layer 1");
            if (initialFillColor.HasValue)
            {
                var c = initialFillColor.Value;
                FillBuffer(layer.PixelsRgba, c.R, c.G, c.B, c.A);
            }
            ActiveLayerId = layer.Id;
        }
    }

    public readonly record struct byte4(byte R, byte G, byte B, byte A);

    public static void FillBuffer(byte[] rgba, byte r, byte g, byte b, byte a)
    {
        uint packed = (uint)(r | (g << 8) | (b << 16) | (a << 24));
        MemoryMarshal.Cast<byte, uint>(rgba.AsSpan(0, rgba.Length & ~3)).Fill(packed);
    }

    public MuteArtLayer? GetLayerById(int id)
    {
        for (int i = 0; i < Layers.Count; i++)
        {
            if (Layers[i].Id == id)
                return Layers[i];
        }
        return null;
    }

    public MuteArtLayer? GetActiveLayer() => GetLayerById(ActiveLayerId) ?? Layers.LastOrDefault(l => !l.IsGroup) ?? Layers.LastOrDefault();

    public MuteArtLayer AddNewLayer(string? name = null, int parentGroupId = -1)
    {
        int id = NextLayerId++;
        var layer = new MuteArtLayer
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? $"Layer {id}" : name,
            IsGroup = false,
            ParentGroupId = parentGroupId,
            IsVisible = true,
            IsLocked = false,
            InheritAlpha = false,
            Opacity = 1.0f,
            BlendMode = MuteArtBlendMode.Normal,
            PixelsRgba = new byte[Width * Height * 4]
        };

        int activeIdx = Layers.FindIndex(l => l.Id == ActiveLayerId);
        if (activeIdx >= 0 && activeIdx < Layers.Count)
        {
            if (parentGroupId == -1)
            {
                layer.ParentGroupId = Layers[activeIdx].IsGroup
                    ? Layers[activeIdx].Id
                    : Layers[activeIdx].ParentGroupId;
            }
            Layers.Insert(activeIdx + 1, layer);
        }
        else
        {
            Layers.Add(layer);
        }

        ActiveLayerId = layer.Id;
        return layer;
    }

    public MuteArtLayer AddNewGroup(string? name = null, int parentGroupId = -1)
    {
        int id = NextLayerId++;
        var group = new MuteArtLayer
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? $"Group {id}" : name,
            IsGroup = true,
            ParentGroupId = parentGroupId,
            IsVisible = true,
            IsLocked = false,
            InheritAlpha = false,
            Opacity = 1.0f,
            BlendMode = MuteArtBlendMode.Normal,
            PixelsRgba = []
        };

        int activeIdx = Layers.FindIndex(l => l.Id == ActiveLayerId);
        if (activeIdx >= 0 && activeIdx < Layers.Count)
        {
            if (parentGroupId == -1)
            {
                group.ParentGroupId = Layers[activeIdx].IsGroup
                    ? Layers[activeIdx].Id
                    : Layers[activeIdx].ParentGroupId;
            }
            Layers.Insert(activeIdx + 1, group);
        }
        else
        {
            Layers.Add(group);
        }

        ActiveLayerId = group.Id;
        return group;
    }

    public bool DeleteLayer(int layerId)
    {
        int idx = Layers.FindIndex(l => l.Id == layerId);
        if (idx < 0)
            return false;

        // Prevent deleting the very last paint layer
        int paintLayerCount = Layers.Count(l => !l.IsGroup);
        if (!Layers[idx].IsGroup && paintLayerCount <= 1)
            return false;

        var removed = Layers[idx];
        Layers.RemoveAt(idx);

        if (removed.IsGroup)
        {
            for (int i = 0; i < Layers.Count; i++)
            {
                if (Layers[i].ParentGroupId == removed.Id)
                    Layers[i].ParentGroupId = removed.ParentGroupId;
            }
        }

        if (ActiveLayerId == layerId)
        {
            int nextIdx = Math.Clamp(idx - 1, 0, Layers.Count - 1);
            ActiveLayerId = Layers[nextIdx].Id;
        }

        return true;
    }

    public bool MoveLayerOrder(int layerId, int targetIndex, int newParentGroupId = -2)
    {
        int currentIndex = Layers.FindIndex(l => l.Id == layerId);
        if (currentIndex < 0)
            return false;

        targetIndex = Math.Clamp(targetIndex, 0, Layers.Count - 1);
        var layer = Layers[currentIndex];
        if (newParentGroupId != -2 && newParentGroupId != layer.Id)
        {
            layer.ParentGroupId = newParentGroupId;
        }

        if (currentIndex == targetIndex)
            return newParentGroupId != -2;

        Layers.RemoveAt(currentIndex);
        Layers.Insert(targetIndex, layer);
        return true;
    }

    public bool MergeLayerDown(int layerId)
    {
        int topIdx = Layers.FindIndex(l => l.Id == layerId);
        if (topIdx <= 0)
            return false;

        var topLayer = Layers[topIdx];
        var bottomLayer = Layers[topIdx - 1];
        if (topLayer.IsGroup || bottomLayer.IsGroup || topLayer.IsLocked || bottomLayer.IsLocked)
            return false;

        MuteArtCompositor.BlendLayerIntoBuffer(
            bottomLayer.PixelsRgba,
            topLayer.PixelsRgba,
            Width,
            Height,
            topLayer.Opacity,
            topLayer.BlendMode,
            clipToDestinationAlpha: topLayer.InheritAlpha);

        Layers.RemoveAt(topIdx);
        ActiveLayerId = bottomLayer.Id;
        return true;
    }

    public MuteArtDocument CloneDeep()
    {
        var copy = new MuteArtDocument(Width, Height, createDefaultLayer: false)
        {
            NextLayerId = NextLayerId,
            ActiveLayerId = ActiveLayerId
        };
        foreach (var layer in Layers)
        {
            copy.Layers.Add(layer.Clone(clonePixels: true));
        }
        return copy;
    }

    public void RestoreDimensions(int width, int height)
    {
        Width = Math.Clamp(width, 1, 8192);
        Height = Math.Clamp(height, 1, 8192);
    }

    public bool CropCanvas(MuteArtIntRect cropRect)
    {
        var clamped = cropRect.Clamp(Width, Height);
        if (clamped.IsEmpty)
            return false;
        if (clamped.X == 0 && clamped.Y == 0 && clamped.Width == Width && clamped.Height == Height)
            return false;

        int oldW = Width;
        int oldH = Height;
        int newW = clamped.Width;
        int newH = clamped.Height;
        int expectedOldBytes = oldW * oldH * 4;
        int rowBytes = newW * 4;

        for (int i = 0; i < Layers.Count; i++)
        {
            var layer = Layers[i];
            if (layer.IsGroup)
                continue;

            byte[] cropped = new byte[newW * newH * 4];
            if (layer.PixelsRgba.Length >= expectedOldBytes)
            {
                ReadOnlySpan<byte> src = layer.PixelsRgba;
                Span<byte> dst = cropped;
                for (int r = 0; r < newH; r++)
                {
                    int srcOffset = ((clamped.Y + r) * oldW + clamped.X) * 4;
                    src.Slice(srcOffset, rowBytes).CopyTo(dst.Slice(r * rowBytes, rowBytes));
                }
            }
            layer.PixelsRgba = cropped;
        }

        Width = newW;
        Height = newH;
        return true;
    }

    public void RestoreFromSnapshot(MuteArtDocument snapshot)
    {
        Width = snapshot.Width;
        Height = snapshot.Height;
        NextLayerId = snapshot.NextLayerId;
        ActiveLayerId = snapshot.ActiveLayerId;
        Layers.Clear();
        foreach (var layer in snapshot.Layers)
        {
            Layers.Add(layer.Clone(clonePixels: true));
        }
    }

    public void Save(string filePath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
        Save(fs);
    }

    public void Save(Stream output)
    {
        using var bw = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        bw.Write(MagicBytes);

        var manifest = new MuteArtManifest
        {
            Version = 1,
            Width = Width,
            Height = Height,
            NextLayerId = NextLayerId,
            ActiveLayerId = ActiveLayerId,
            Layers = Layers.Select(l => l.Clone(clonePixels: false)).ToList()
        };

        byte[] manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, JsonOptions));
        bw.Write(manifestBytes.Length);
        bw.Write(manifestBytes);

        var paintLayers = Layers.Where(l => !l.IsGroup).ToList();
        bw.Write(paintLayers.Count);

        foreach (var layer in paintLayers)
        {
            int expectedBytes = Width * Height * 4;
            byte[] raw = layer.PixelsRgba.Length == expectedBytes
                ? layer.PixelsRgba
                : new byte[expectedBytes];

            byte[] compressed;
            using (var ms = new MemoryStream())
            {
                using (var zlib = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                {
                    zlib.Write(raw, 0, raw.Length);
                }
                compressed = ms.ToArray();
            }

            bw.Write(layer.Id);
            bw.Write(raw.Length);
            bw.Write(compressed.Length);
            bw.Write(compressed);
        }
    }

    public static MuteArtDocument Load(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Load(fs);
    }

    public static MuteArtDocument Load(Stream input)
    {
        using var br = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
        byte[] magic = br.ReadBytes(MagicBytes.Length);
        if (!magic.AsSpan().SequenceEqual(MagicBytes))
            throw new InvalidDataException("Invalid .mart file header (expected MART100\\0).");

        int manifestLen = br.ReadInt32();
        if (manifestLen <= 0 || manifestLen > 16 * 1024 * 1024)
            throw new InvalidDataException("Invalid .mart manifest length.");

        byte[] manifestBytes = br.ReadBytes(manifestLen);
        var manifest = JsonSerializer.Deserialize<MuteArtManifest>(manifestBytes, JsonOptions)
                       ?? throw new InvalidDataException("Failed to deserialize .mart manifest.");

        var doc = new MuteArtDocument(manifest.Width, manifest.Height, createDefaultLayer: false)
        {
            NextLayerId = Math.Max(1, manifest.NextLayerId),
            ActiveLayerId = manifest.ActiveLayerId
        };

        int expectedPixelBytes = doc.Width * doc.Height * 4;
        foreach (var layerMeta in manifest.Layers)
        {
            var layer = layerMeta.Clone(clonePixels: false);
            layer.PixelsRgba = layer.IsGroup ? [] : new byte[expectedPixelBytes];
            doc.Layers.Add(layer);
            if (layer.Id >= doc.NextLayerId)
                doc.NextLayerId = layer.Id + 1;
        }

        int payloadCount = br.ReadInt32();
        for (int i = 0; i < payloadCount; i++)
        {
            int layerId = br.ReadInt32();
            int rawLen = br.ReadInt32();
            int compLen = br.ReadInt32();
            byte[] compressed = br.ReadBytes(compLen);

            var targetLayer = doc.GetLayerById(layerId);
            if (targetLayer != null && !targetLayer.IsGroup)
            {
                using var ms = new MemoryStream(compressed);
                using var zlib = new ZLibStream(ms, CompressionMode.Decompress);
                byte[] decompressed = new byte[Math.Max(expectedPixelBytes, rawLen)];
                int totalRead = 0;
                while (totalRead < decompressed.Length)
                {
                    int r = zlib.Read(decompressed, totalRead, decompressed.Length - totalRead);
                    if (r <= 0)
                        break;
                    totalRead += r;
                }

                if (decompressed.Length == expectedPixelBytes)
                {
                    targetLayer.PixelsRgba = decompressed;
                }
                else
                {
                    Array.Copy(decompressed, targetLayer.PixelsRgba, Math.Min(decompressed.Length, expectedPixelBytes));
                }
            }
        }

        if (doc.Layers.Count == 0)
        {
            doc.AddNewLayer("Layer 1");
        }

        return doc;
    }
}
