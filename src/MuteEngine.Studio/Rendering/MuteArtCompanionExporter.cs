using MuteEngine.Core.Art;
using MuteEngine.Core.Project;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace MuteEngine.Studio.Rendering;

/// <summary>
/// Exports a flattened companion game image (<c>.png</c> or <c>.webp</c>)
/// immediately alongside a saved <c>.mart</c> document according to <see cref="MuteProjectSettings.ArtExportFormat"/>.
/// </summary>
public static class MuteArtCompanionExporter
{
    private static readonly string[] CompanionExtensions = [".png", ".webp"];

    public static string ExportCompanionImage(
        MuteArtDocument document,
        string martFullPath,
        MuteArtExportFormat format)
    {
        byte[] compositeRgba = MuteArtCompositor.Composite(document);
        return ExportCompanionImageFromRgba(
            compositeRgba,
            document.Width,
            document.Height,
            martFullPath,
            format);
    }

    public static string ExportCompanionImageFromRgba(
        ReadOnlySpan<byte> rgbaPixels,
        int width,
        int height,
        string martFullPath,
        MuteArtExportFormat format)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(martFullPath)) ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(dir);
        string baseName = Path.GetFileNameWithoutExtension(martFullPath);
        string targetExt = format.ToExtension();
        string targetPath = Path.Combine(dir, baseName + targetExt);

        // Clean up any stale companion files from other auto-export formats so duplicate asset keys aren't created
        foreach (string otherExt in CompanionExtensions)
        {
            if (!string.Equals(otherExt, targetExt, StringComparison.OrdinalIgnoreCase))
            {
                string stalePath = Path.Combine(dir, baseName + otherExt);
                if (File.Exists(stalePath))
                {
                    try
                    {
                        File.Delete(stalePath);
                    }
                    catch
                    {
                        // Ignore deletion failures on locked files
                    }
                }
            }
        }

        EncodeWithImageSharp(rgbaPixels, width, height, targetPath, format);
        return targetPath;
    }

    private static void EncodeWithImageSharp(
        ReadOnlySpan<byte> rgbaPixels,
        int width,
        int height,
        string outputPath,
        MuteArtExportFormat format)
    {
        using var img = Image.LoadPixelData<Rgba32>(rgbaPixels, width, height);
        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        if (format == MuteArtExportFormat.Webp)
        {
            var webpEncoder = new WebpEncoder
            {
                FileFormat = WebpFileFormatType.Lossless,
                TransparentColorMode = WebpTransparentColorMode.Preserve
            };
            img.Save(fs, webpEncoder);
        }
        else
        {
            var pngEncoder = new PngEncoder
            {
                ColorType = PngColorType.RgbWithAlpha,
                CompressionLevel = PngCompressionLevel.BestSpeed
            };
            img.Save(fs, pngEncoder);
        }
    }
}
