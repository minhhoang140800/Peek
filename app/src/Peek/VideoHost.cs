using Avalonia.Controls;
using Avalonia.Platform;

namespace Peek;

/// <summary>A plain child HWND that mpv draws into (mpv option "wid").</summary>
public sealed class VideoHost : NativeControlHost
{
    public IntPtr Handle { get; private set; }

    public event Action<IntPtr>? Created;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        Handle = Win32.CreateWindowExW(0, "Static", "", Win32.WS_CHILD | Win32.WS_VISIBLE | Win32.WS_CLIPSIBLINGS
            | Win32.WS_CLIPCHILDREN | Win32.SS_NOTIFY, 0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Created?.Invoke(Handle);
        return new PlatformHandle(Handle, "HWND");
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        // The window lives as long as the app; mpv keeps drawing into it.
    }
}
