using Nopds.Formats.Covers;
using SkiaSharp;

namespace Nopds.Tests.Formats;

public class CustomCoversTests
{
    /// <summary>Phones store photos sideways with a note on how to turn them; re-encoding drops the note, so the pixels must be turned.</summary>
    [Theory]
    [InlineData(1, "RGBW")]
    [InlineData(2, "GRWB")]
    [InlineData(3, "WBGR")]
    [InlineData(4, "BWRG")]
    [InlineData(5, "RBGW")]
    [InlineData(6, "BRWG")]
    [InlineData(7, "WGBR")]
    [InlineData(8, "GWRB")]
    public void Photos_are_turned_upright(int orientation, string corners)
    {
        using var result = SKBitmap.Decode(CustomCovers.ToJpeg(Photo(orientation)));
        Assert.Equal(orientation > 4 ? (80, 160) : (160, 80), (result.Width, result.Height));
        var (x, y) = (result.Width / 4, result.Height / 4);
        Assert.Equal(corners, string.Concat(Name(x, y), Name(3 * x, y), Name(x, 3 * y), Name(3 * x, 3 * y)));

        char Name(int px, int py)
        {
            var c = result.GetPixel(px, py);
            return (c.Red > 127, c.Green > 127, c.Blue > 127) switch
            {
                (true, false, false) => 'R', (false, true, false) => 'G', (false, false, true) => 'B', (true, true, true) => 'W', _ => '?',
            };
        }
    }

    [Fact]
    public void Transparent_images_get_a_white_background()
    {
        using var bitmap = new SKBitmap(20, 30);
        bitmap.Erase(SKColors.Transparent);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var result = SKBitmap.Decode(CustomCovers.ToJpeg(png.ToArray()));
        Assert.True(result.GetPixel(10, 15).Red > 250);
    }

    /// <summary>A 160×80 JPEG: red and green above, blue and white below, with an EXIF orientation.</summary>
    private static byte[] Photo(int orientation)
    {
        using var bitmap = new SKBitmap(160, 80);
        using (var canvas = new SKCanvas(bitmap))
        {
            SKColor[] colors = [SKColors.Red, new SKColor(0, 255, 0), SKColors.Blue, SKColors.White];
            for (var i = 0; i < 4; i++)
            {
                using var paint = new SKPaint { Color = colors[i] };
                canvas.DrawRect(i % 2 * 80, i / 2 * 40, 80, 40, paint);
            }
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        var jpeg = data.ToArray();
        byte[] exif =
        [
            0xFF, 0xE1, 0, 34, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0,
        ];
        return [.. jpeg[..2], .. exif, .. jpeg[2..]];
    }
}
