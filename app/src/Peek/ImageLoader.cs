using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Peek;

public sealed record ImageFrame(Bitmap Bitmap, int DurationMs);

public sealed record LoadedImage(Bitmap Bitmap, int Orientation, int SourceWidth, int SourceHeight, string Note)
{
    /// <summary>All frames of an animated GIF/WebP (first frame == Bitmap), or null.</summary>
    public IReadOnlyList<ImageFrame>? Frames { get; init; }

    public void Dispose()
    {
        if (Frames != null) foreach (var frame in Frames) frame.Bitmap.Dispose();
        else Bitmap.Dispose();
    }
}

/// <summary>
/// Decodes one image off the UI thread. The file is read once into memory (one
/// sequential read is fastest on network shares), then decoded by Skia, PsdSharp
/// for PSD, or Windows Imaging Component for HEIC/TIFF/RAW and similar.
/// </summary>
public static class ImageLoader
{
    static readonly HashSet<string> SkiaTypes = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".apng", ".jpg", ".jpeg", ".jfif", ".jpe", ".bmp", ".gif", ".webp", ".ico" };

    // Animated pictures keep every frame in memory; above this budget only the first frames are kept.
    const long AnimationPixelBudget = 40_000_000;

    // Big pictures are decoded at most this wide; Peek is a viewer, not an editor.
    const int MaxPixels = 64_000_000;

    // At most two decodes at once, so fast key repeats cannot pile up big buffers.
    static readonly SemaphoreSlim Decoders = new(2, 2);

    public static LoadedImage Load(string path, CancellationToken cancel)
    {
        Decoders.Wait(cancel);
        try
        {
            cancel.ThrowIfCancellationRequested();
            return LoadCore(path, cancel);
        }
        finally { Decoders.Release(); }
    }

    static LoadedImage LoadCore(string path, CancellationToken cancel)
    {
        var extension = Path.GetExtension(path);
        if (extension.Equals(".psd", StringComparison.OrdinalIgnoreCase) || extension.Equals(".psb", StringComparison.OrdinalIgnoreCase))
            return LoadPsd(path, cancel);
        if (extension.Equals(".svg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".svgz", StringComparison.OrdinalIgnoreCase))
            return LoadSvg(path, cancel);
        if (SkiaTypes.Contains(extension))
        {
            var bytes = File.ReadAllBytes(path);
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (extension.ToLowerInvariant() is ".gif" or ".webp" && LoadAnimation(bytes, extension, cancel) is { } animated)
                    return animated;
                using var stream = new MemoryStream(bytes, false);
                // Read the size from the header first, so huge pictures are decoded smaller.
                var size = HeaderSize(bytes);
                Bitmap bitmap;
                if (size.Width > 0 && (long)size.Width * size.Height > MaxPixels)
                    bitmap = Bitmap.DecodeToWidth(stream, (int)Math.Sqrt(MaxPixels * (double)size.Width / size.Height));
                else
                    bitmap = new Bitmap(stream);
                if (size.Width <= 0) size = bitmap.PixelSize;
                int orientation = IsJpeg(extension) ? ExifOrientation(bytes) : 1;
                return new LoadedImage(bitmap, orientation, size.Width, size.Height, extension.TrimStart('.').ToUpperInvariant());
            }
            catch (Exception) when (!cancel.IsCancellationRequested)
            {
                // Mislabelled files (a PNG named .jpg, a HEIC named .jpg) fall through to WIC.
            }
        }
        return Wic.Load(path, cancel);
    }

    /// <summary>Decodes every frame of an animated GIF/WebP, or returns null for still pictures.</summary>
    static LoadedImage? LoadAnimation(byte[] bytes, string extension, CancellationToken cancel)
    {
        using var codec = SkiaSharp.SKCodec.Create(new SkiaSharp.SKMemoryStream(bytes));
        if (codec == null || codec.FrameCount < 2) return null;
        var info = new SkiaSharp.SKImageInfo(codec.Info.Width, codec.Info.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        long perFrame = (long)info.Width * info.Height;
        if (perFrame <= 0 || perFrame > MaxPixels) return null;
        int count = (int)Math.Max(1, Math.Min(codec.FrameCount, AnimationPixelBudget / perFrame));
        var frameInfo = codec.FrameInfo;
        var composed = new SkiaSharp.SKBitmap[count];
        var frames = new List<ImageFrame>(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var bitmap = new SkiaSharp.SKBitmap(info);
                int required = frameInfo[i].RequiredFrame;
                if (required >= 0 && required < i) composed[required].CopyTo(bitmap);
                else bitmap.Erase(SkiaSharp.SKColors.Transparent);
                var status = codec.GetPixels(info, bitmap.GetPixels(), new SkiaSharp.SKCodecOptions(i, required));
                if (status != SkiaSharp.SKCodecResult.Success && status != SkiaSharp.SKCodecResult.IncompleteInput)
                {
                    bitmap.Dispose();
                    break;   // keep the frames decoded so far
                }
                composed[i] = bitmap;
                int duration = frameInfo[i].Duration;
                frames.Add(new ImageFrame(FromSkia(bitmap), duration <= 10 ? 100 : duration));
            }
        }
        finally
        {
            foreach (var bitmap in composed) bitmap?.Dispose();
        }
        if (frames.Count == 0) return null;
        if (frames.Count == 1) return new LoadedImage(frames[0].Bitmap, 1, info.Width, info.Height, extension.TrimStart('.').ToUpperInvariant());
        return new LoadedImage(frames[0].Bitmap, 1, info.Width, info.Height,
            $"{extension.TrimStart('.').ToUpperInvariant()} động · {frames.Count} khung") { Frames = frames };
    }

    static Bitmap FromSkia(SkiaSharp.SKBitmap bitmap) =>
        new(PixelFormat.Bgra8888, AlphaFormat.Premul, bitmap.GetPixels(), new PixelSize(bitmap.Width, bitmap.Height),
            new Vector(96, 96), bitmap.RowBytes);

    /// <summary>SVG rendered once at a size that stays sharp when zoomed a little.</summary>
    static LoadedImage LoadSvg(string path, CancellationToken cancel)
    {
        using var svg = new Svg.Skia.SKSvg();
        using (var stream = new MemoryStream(File.ReadAllBytes(path), false))
        {
            if (path.EndsWith(".svgz", StringComparison.OrdinalIgnoreCase))
            {
                using var unzip = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Decompress);
                svg.Load(unzip);
            }
            else svg.Load(stream);
        }
        cancel.ThrowIfCancellationRequested();
        var picture = svg.Picture ?? throw new InvalidDataException("File SVG trống hoặc không hợp lệ.");
        var bounds = picture.CullRect;
        if (bounds.Width <= 0 || bounds.Height <= 0) throw new InvalidDataException("File SVG không có kích thước.");
        float scale = 2048f / Math.Max(bounds.Width, bounds.Height);
        int width = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale)), height = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));
        using var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(width, height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        {
            canvas.Clear(SkiaSharp.SKColors.Transparent);
            canvas.Scale(scale);
            canvas.Translate(-bounds.Left, -bounds.Top);
            canvas.DrawPicture(picture);
        }
        return new LoadedImage(FromSkia(bitmap), 1, (int)Math.Round(bounds.Width), (int)Math.Round(bounds.Height), "SVG");
    }

    static PixelSize HeaderSize(byte[] bytes)
    {
        try
        {
            using var codec = SkiaSharp.SKCodec.Create(new SkiaSharp.SKMemoryStream(bytes));
            return codec == null ? default : new PixelSize(codec.Info.Width, codec.Info.Height);
        }
        catch { return default; }
    }

    static bool IsJpeg(string extension) => extension.ToLowerInvariant() is ".jpg" or ".jpeg" or ".jfif" or ".jpe";

    static LoadedImage LoadPsd(string path, CancellationToken cancel)
    {
        var bytes = File.ReadAllBytes(path);
        cancel.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(bytes, false);
        var psd = PsdSharp.PsdFile.Open(stream, new PsdSharp.Parsing.PsdLoadOptions
        {
            ImageDataLoading = PsdSharp.Parsing.ImageDataLoading.LoadOnDemand,
            LeaveInputOpen = true,
        });
        int width = (int)psd.Header.WidthInPixels, height = (int)psd.Header.HeightInPixels;
        if ((long)width * height > MaxPixels) throw new InvalidDataException($"PSD quá lớn để xem trước ({width} × {height}).");
        var composite = psd.ImageData ?? throw new InvalidDataException("File PSD không có ảnh gộp lớp (lưu lại với 'Maximize compatibility').");
        var pixels = PsdSharp.Images.DataConversion.PixelDataConverter.GetInterleavedBuffer(
            composite, PsdSharp.Images.ColorType.Bgra8888);
        cancel.ThrowIfCancellationRequested();
        var bitmap = FromBgra(pixels, width, height, AlphaFormat.Unpremul);
        return new LoadedImage(bitmap, 1, width, height, $"PSD · bản gộp lớp");
    }

    public static Bitmap FromBgra(byte[] pixels, int width, int height, AlphaFormat alpha)
    {
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormat.Bgra8888, alpha, handle.AddrOfPinnedObject(),
                new PixelSize(width, height), new Vector(96, 96), width * 4);
        }
        finally { handle.Free(); }
    }

    /// <summary>EXIF orientation (1-8) from a JPEG APP1 segment; 1 when absent.</summary>
    static int ExifOrientation(byte[] data)
    {
        try
        {
            int i = 2;
            while (i + 4 < data.Length && data[i] == 0xFF)
            {
                int marker = data[i + 1];
                int length = (data[i + 2] << 8) | data[i + 3];
                if (marker == 0xE1 && i + 10 < data.Length && data[i + 4] == 'E' && data[i + 5] == 'x' && data[i + 6] == 'i' && data[i + 7] == 'f')
                {
                    int tiff = i + 10;
                    bool little = data[tiff] == 'I';
                    int U16(int at) => little ? data[at] | (data[at + 1] << 8) : (data[at] << 8) | data[at + 1];
                    int U32(int at) => little
                        ? data[at] | (data[at + 1] << 8) | (data[at + 2] << 16) | (data[at + 3] << 24)
                        : (data[at] << 24) | (data[at + 1] << 16) | (data[at + 2] << 8) | data[at + 3];
                    int ifd = tiff + U32(tiff + 4);
                    int count = U16(ifd);
                    for (int e = 0; e < count; e++)
                    {
                        int entry = ifd + 2 + e * 12;
                        if (U16(entry) == 0x0112)
                        {
                            int value = U16(entry + 8);
                            return value is >= 1 and <= 8 ? value : 1;
                        }
                    }
                    return 1;
                }
                if (marker == 0xDA) break;
                i += 2 + length;
            }
        }
        catch (IndexOutOfRangeException) { }
        return 1;
    }
}

/// <summary>Windows Imaging Component decoding (HEIC, AVIF, TIFF, JXR, DDS, camera RAW…).</summary>
static class Wic
{
    static readonly Guid ClsidFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    static readonly Guid FormatBgra = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");

    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICImagingFactory
    {
        [PreserveSig] int CreateDecoderFromFilename([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr vendor, uint access, int options, out IWICBitmapDecoder decoder);
        void CreateDecoderFromStream();
        void CreateDecoderFromFileHandle();
        void CreateComponentInfo();
        void CreateDecoder();
        void CreateEncoder();
        void CreatePalette();
        [PreserveSig] int CreateFormatConverter(out IWICFormatConverter converter);
    }

    [ComImport, Guid("9edde9e7-8dee-47ea-99df-e6faf2ed44bf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapDecoder
    {
        void QueryCapability();
        void Initialize();
        void GetContainerFormat();
        void GetDecoderInfo();
        void CopyPalette();
        void GetMetadataQueryReader();
        void GetPreview();
        void GetColorContexts();
        void GetThumbnail();
        void GetFrameCount();
        [PreserveSig] int GetFrame(uint index, out IWICBitmapSource frame);
    }

    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapSource
    {
        [PreserveSig] int GetSize(out uint width, out uint height);
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        [PreserveSig] int CopyPixels(IntPtr rect, uint stride, uint size, IntPtr buffer);
    }

    [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICFormatConverter
    {
        [PreserveSig] int GetSize(out uint width, out uint height);
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        [PreserveSig] int CopyPixels(IntPtr rect, uint stride, uint size, IntPtr buffer);
        [PreserveSig] int Initialize(IWICBitmapSource source, ref Guid format, int dither, IntPtr palette, double alpha, int paletteType);
    }

    public static LoadedImage Load(string path, CancellationToken cancel)
    {
        var factory = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidFactory)!)!;
        IWICBitmapDecoder? decoder = null;
        IWICBitmapSource? frame = null;
        IWICFormatConverter? converter = null;
        try
        {
            const uint GenericRead = 0x80000000;
            Check(factory.CreateDecoderFromFilename(path, IntPtr.Zero, GenericRead, 0, out decoder));
            Check(decoder.GetFrame(0, out frame));
            Check(factory.CreateFormatConverter(out converter));
            var format = FormatBgra;
            Check(converter.Initialize(frame, ref format, 0, IntPtr.Zero, 0, 0));
            Check(converter.GetSize(out var width, out var height));
            cancel.ThrowIfCancellationRequested();
            if ((long)width * height > 64_000_000) throw new InvalidDataException($"Ảnh quá lớn để xem ({width} × {height}).");
            var pixels = new byte[width * height * 4];
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try { Check(converter.CopyPixels(IntPtr.Zero, width * 4, (uint)pixels.Length, handle.AddrOfPinnedObject())); }
            finally { handle.Free(); }
            var bitmap = ImageLoader.FromBgra(pixels, (int)width, (int)height, Avalonia.Platform.AlphaFormat.Unpremul);
            return new LoadedImage(bitmap, 1, (int)width, (int)height, Path.GetExtension(path).TrimStart('.').ToUpperInvariant());
        }
        catch (COMException error)
        {
            throw new InvalidDataException("Windows không đọc được định dạng này (" + error.Message + ")");
        }
        finally
        {
            if (converter != null) Marshal.ReleaseComObject(converter);
            if (frame != null) Marshal.ReleaseComObject(frame);
            if (decoder != null) Marshal.ReleaseComObject(decoder);
            Marshal.ReleaseComObject(factory);
        }
    }

    static void Check(int hresult)
    {
        if (hresult < 0) Marshal.ThrowExceptionForHR(hresult);
    }
}
