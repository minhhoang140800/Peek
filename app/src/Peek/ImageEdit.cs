using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Peek;

/// <summary>Pixel work for the image tools: take the shown picture, crop/resize it,
/// and save results as a new file beside the original (the original is never touched).</summary>
public static class ImageEdit
{
    /// <summary>Shown picture as an upright, unpremultiplied BGRA bitmap (EXIF orientation applied).</summary>
    public static SKBitmap Bake(LoadedImage image)
    {
        var source = image.Bitmap;
        var size = source.PixelSize;
        var format = source.Format ?? PixelFormat.Bgra8888;
        var color = format == PixelFormat.Rgba8888 ? SKColorType.Rgba8888 : SKColorType.Bgra8888;
        var alpha = source.AlphaFormat == AlphaFormat.Unpremul ? SKAlphaType.Unpremul
            : source.AlphaFormat == AlphaFormat.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
        using var raw = new SKBitmap(new SKImageInfo(size.Width, size.Height, color, alpha));
        source.CopyPixels(new PixelRect(size), raw.GetPixels(), raw.ByteCount, raw.RowBytes);
        var target = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var upright = new SKBitmap(target);
        using (var img = SKImage.FromBitmap(raw)) img.ReadPixels(target, upright.GetPixels(), upright.RowBytes, 0, 0);
        if (image.Orientation == 1) return upright;
        using (upright) return Orient(upright, image.Orientation);
    }

    static SKBitmap Orient(SKBitmap bitmap, int orientation)
    {
        bool swap = orientation >= 5;
        int w = swap ? bitmap.Height : bitmap.Width, h = swap ? bitmap.Width : bitmap.Height;
        var result = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(w / 2f, h / 2f);
        switch (orientation)
        {
            case 2: canvas.Scale(-1, 1); break;
            case 3: canvas.RotateDegrees(180); break;
            case 4: canvas.Scale(1, -1); break;
            case 5: canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
            case 6: canvas.RotateDegrees(90); break;
            case 7: canvas.RotateDegrees(-90); canvas.Scale(-1, 1); break;
            case 8: canvas.RotateDegrees(-90); break;
        }
        canvas.DrawBitmap(bitmap, -bitmap.Width / 2f, -bitmap.Height / 2f);
        return result;
    }

    public static SKBitmap Crop(SKBitmap bitmap, SKRectI rect)
    {
        rect.Intersect(new SKRectI(0, 0, bitmap.Width, bitmap.Height));
        using var subset = new SKBitmap();
        if (rect.Width < 1 || rect.Height < 1 || !bitmap.ExtractSubset(subset, rect))
            throw new InvalidOperationException("Vùng cắt không hợp lệ.");
        return subset.Copy() ?? throw new InvalidOperationException("Không cắt được ảnh.");
    }

    public static SKBitmap Resize(SKBitmap bitmap, int width, int height) =>
        bitmap.Resize(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul), SKFilterQuality.High)
        ?? throw new InvalidOperationException("Không đổi được kích thước.");

    /// <summary>Avalonia bitmap for showing an edit result.</summary>
    public static Bitmap ToAvalonia(SKBitmap bitmap)
    {
        using var premul = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var img = SKImage.FromBitmap(bitmap)) img.ReadPixels(premul.Info, premul.GetPixels(), premul.RowBytes, 0, 0);
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, premul.GetPixels(),
            new PixelSize(bitmap.Width, bitmap.Height), new Vector(96, 96), premul.RowBytes);
    }

    static bool HasTransparency(SKBitmap bitmap)
    {
        var span = bitmap.GetPixelSpan();
        for (int i = 3; i < span.Length; i += 4)
            if (span[i] != 255) return true;
        return false;
    }

    /// <summary>Saves beside the original as "name (suffix).ext": JPG stays JPG when there is
    /// no transparency, everything else becomes PNG. Returns the new path.</summary>
    public static string SaveBeside(string original, SKBitmap bitmap, string suffix)
    {
        var dir = Path.GetDirectoryName(original)!;
        var stem = Path.GetFileNameWithoutExtension(original);
        var ext = Path.GetExtension(original).ToLowerInvariant();
        bool jpeg = ext is ".jpg" or ".jpeg" or ".jfif" or ".jpe" && !HasTransparency(bitmap);
        var outExt = jpeg ? ".jpg" : ".png";
        var target = Path.Combine(dir, $"{stem} ({suffix}){outExt}");
        for (int i = 2; File.Exists(target); i++) target = Path.Combine(dir, $"{stem} ({suffix} {i}){outExt}");
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, jpeg ? 95 : 100);
        // Write next to the target first, so a failed save never leaves a half file under the real name.
        var partial = target + ".part";
        try
        {
            using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write))
                data.SaveTo(file);
            File.Move(partial, target);
        }
        catch
        {
            try { File.Delete(partial); } catch { }
            throw;
        }
        return target;
    }
}
