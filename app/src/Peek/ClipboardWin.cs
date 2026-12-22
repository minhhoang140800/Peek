using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace Peek;

/// <summary>Windows clipboard: a picture as PNG + DIB (pastes into Photoshop, Paint,
/// Telegram, Office…) and files as CF_HDROP (pastes in Explorer). UI thread only.</summary>
static class ClipboardWin
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormatW(string name);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr memory);

    const uint GMEM_MOVEABLE = 0x0002, CF_DIB = 8, CF_HDROP = 15;

    static IntPtr ToGlobal(byte[] data)
    {
        var memory = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)data.Length);
        if (memory == IntPtr.Zero) throw new OutOfMemoryException();
        var p = GlobalLock(memory);
        Marshal.Copy(data, 0, p, data.Length);
        GlobalUnlock(memory);
        return memory;
    }

    static void Put(IntPtr owner, params (uint format, byte[] data)[] items)
    {
        // The clipboard can be held briefly by another app; retry a few times.
        bool open = false;
        for (int i = 0; i < 10 && !(open = OpenClipboard(owner)); i++) Thread.Sleep(30);
        if (!open) throw new IOException("Clipboard đang bị app khác giữ.");
        try
        {
            EmptyClipboard();
            foreach (var (format, data) in items)
            {
                var memory = ToGlobal(data);
                // On success the clipboard owns the memory.
                if (SetClipboardData(format, memory) == IntPtr.Zero) GlobalFree(memory);
            }
        }
        finally { CloseClipboard(); }
    }

    /// <summary>Copies a picture (unpremultiplied BGRA) as PNG and 32-bit DIB.</summary>
    public static void CopyImage(IntPtr owner, SKBitmap bitmap)
    {
        byte[] png;
        using (var image = SKImage.FromBitmap(bitmap))
        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
            png = data.ToArray();
        int w = bitmap.Width, h = bitmap.Height, stride = w * 4;
        var dib = new byte[40 + stride * h];
        using (var ms = new MemoryStream(dib))
        using (var bw = new BinaryWriter(ms))
        {
            // BITMAPINFOHEADER, 32 bpp, bottom-up, BI_RGB.
            bw.Write(40); bw.Write(w); bw.Write(h); bw.Write((short)1); bw.Write((short)32);
            bw.Write(0); bw.Write(stride * h); bw.Write(2835); bw.Write(2835); bw.Write(0); bw.Write(0);
        }
        var pixels = bitmap.GetPixelSpan();
        int rowBytes = bitmap.RowBytes;
        for (int y = 0; y < h; y++)
            pixels.Slice((h - 1 - y) * rowBytes, stride).CopyTo(dib.AsSpan(40 + y * stride, stride));
        Put(owner, (RegisterClipboardFormatW("PNG"), png), (CF_DIB, dib));
    }

    /// <summary>Copies files so that Paste in Explorer copies them.</summary>
    public static void CopyFiles(IntPtr owner, IEnumerable<string> paths)
    {
        var list = string.Join("\0", paths) + "\0\0";
        var names = Encoding.Unicode.GetBytes(list);
        var drop = new byte[20 + names.Length];
        BitConverter.GetBytes(20).CopyTo(drop, 0);   // DROPFILES.pFiles
        BitConverter.GetBytes(1).CopyTo(drop, 16);   // fWide
        names.CopyTo(drop, 20);
        var effect = BitConverter.GetBytes(5);       // DROPEFFECT_COPY | DROPEFFECT_LINK
        Put(owner, (CF_HDROP, drop), (RegisterClipboardFormatW("Preferred DropEffect"), effect));
    }
}
