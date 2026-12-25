using SkiaSharp;

namespace Nopds.Formats.Covers;

public enum CoverRejection
{
    /// <summary>Not a readable JPEG, PNG or WebP image.</summary>
    Type,

    /// <summary>Too many bytes or pixels.</summary>
    TooLarge,
}

public sealed class CoverRejectedException(CoverRejection reason) : Exception($"Cover rejected: {reason}")
{
    public CoverRejection Reason { get; } = reason;
}

/// <summary>
/// Covers people uploaded, in the data directory: unlike the cache they can't be made again. Images are decoded and written
/// anew as JPEG, so nothing of the uploaded file itself is ever served. Names are random, so a file never changes.
/// </summary>
public sealed class CustomCovers
{
    public const int MaxBytes = 10 * 1024 * 1024;

    private const long MaxPixels = 40_000_000;
    private const int MaxWidth = 1600;
    private const int MaxHeight = 2400;

    /// <summary>A decoded image takes four bytes per pixel, so only one at a time.</summary>
    private static readonly SemaphoreSlim Decoding = new(1, 1);

    private readonly string _dir;

    public CustomCovers(string dataDir)
    {
        _dir = Path.Combine(dataDir, "custom-covers");
        Directory.CreateDirectory(_dir);
    }

    /// <summary>Checks and stores an image; returns its name for <see cref="PathOf"/>.</summary>
    public async Task<string> SaveAsync(byte[] image, CancellationToken ct = default)
    {
        await Decoding.WaitAsync(ct);
        byte[] jpeg;
        try
        {
            jpeg = ToJpeg(image);
        }
        finally
        {
            Decoding.Release();
        }

        var name = Guid.NewGuid().ToString("N") + ".jpg";
        var tmp = Path.Combine(_dir, name + ".tmp");
        await File.WriteAllBytesAsync(tmp, jpeg, ct);
        File.Move(tmp, Path.Combine(_dir, name));
        return name;
    }

    /// <summary>Path of a stored cover, or null when the file is gone.</summary>
    public string? PathOf(string name)
    {
        var path = Path.Combine(_dir, Path.GetFileName(name));
        return File.Exists(path) ? path : null;
    }

    public void Delete(string name)
    {
        try
        {
            File.Delete(Path.Combine(_dir, Path.GetFileName(name)));
        }
        catch (IOException)
        {
            // Left for DeleteUnused.
        }
    }

    /// <summary>Removes files no edit refers to. Files of the last hour may belong to an edit that is being saved.</summary>
    public void DeleteUnused(IReadOnlySet<string> used)
    {
        foreach (var file in new DirectoryInfo(_dir).EnumerateFiles().Where(f => !used.Contains(f.Name) && f.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1)))
        {
            Delete(file.Name);
        }
    }

    /// <summary>Upright, on white, at most 1600×2400.</summary>
    internal static byte[] ToJpeg(byte[] image)
    {
        if (image.Length > MaxBytes)
        {
            throw new CoverRejectedException(CoverRejection.TooLarge);
        }

        using var data = SKData.CreateCopy(image);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
        {
            throw new CoverRejectedException(CoverRejection.Type);
        }

        // The size comes from the header, before any pixel is decoded.
        if ((long)codec.Info.Width * codec.Info.Height > MaxPixels)
        {
            throw new CoverRejectedException(CoverRejection.TooLarge);
        }

        var origin = codec.EncodedOrigin;
        var sideways = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (fullWidth, fullHeight) = sideways ? (codec.Info.Height, codec.Info.Width) : (codec.Info.Width, codec.Info.Height);
        var fit = Math.Min(1f, Math.Min((float)MaxWidth / fullWidth, (float)MaxHeight / fullHeight));

        // JPEG can be decoded at a fraction of its size, which saves most of the memory for camera pictures.
        var size = codec.GetScaledDimensions(fit);
        using var bitmap = new SKBitmap();
        if (!bitmap.TryAllocPixels(new SKImageInfo(size.Width, size.Height, SKImageInfo.PlatformColorType, SKAlphaType.Premul, SKColorSpace.CreateSrgb()))
            || codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
        {
            throw new CoverRejectedException(CoverRejection.Type);
        }

        float w = size.Width, h = size.Height;
        var upright = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        var targetWidth = Math.Max(1, (int)Math.Round(fullWidth * fit));
        var targetHeight = Math.Max(1, (int)Math.Round(fullHeight * fit));
        using var surface = SKSurface.Create(new SKImageInfo(targetWidth, targetHeight, SKImageInfo.PlatformColorType, SKAlphaType.Premul, SKColorSpace.CreateSrgb()))
                            ?? throw new CoverRejectedException(CoverRejection.TooLarge);
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.Scale(targetWidth / (sideways ? h : w), targetHeight / (sideways ? w : h));
        surface.Canvas.Concat(upright);
        using var decoded = SKImage.FromBitmap(bitmap);
        surface.Canvas.DrawImage(decoded, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var result = surface.Snapshot();
        using var jpeg = result.Encode(SKEncodedImageFormat.Jpeg, 88);
        return jpeg.ToArray();
    }
}
