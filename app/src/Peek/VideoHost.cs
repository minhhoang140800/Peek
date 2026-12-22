using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Peek;

/// <summary>
/// Child HWND that mpv draws into (mpv option "wid"). mpv adds its own window
/// inside it; Peek disables that inner window so every mouse message lands here,
/// on the UI thread: click = play/pause, double-click = fullscreen,
/// Ctrl+wheel = zoom, middle-drag = pan.
/// </summary>
public sealed class VideoHost : NativeControlHost
{
    const string ClassName = "PeekVideoHost";
    const uint CS_DBLCLKS = 0x0008;
    const uint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONDBLCLK = 0x0203, WM_MBUTTONDOWN = 0x0207,
        WM_MBUTTONUP = 0x0208, WM_MOUSEWHEEL = 0x020A, WM_ERASEBKGND = 0x0014, WM_CAPTURECHANGED = 0x0215;
    const int MK_CONTROL = 0x0008;

    delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEX cls);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] static extern IntPtr SetCapture(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern bool EnableWindow(IntPtr hwnd, bool enable);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int which);
    delegate bool EnumProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr param);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandleW(IntPtr name);

    static readonly WndProc Procedure = Dispatch;   // kept alive for the process lifetime
    static readonly Dictionary<IntPtr, VideoHost> Hosts = new();
    static bool _registered;

    public IntPtr Handle { get; private set; }

    public event Action<IntPtr>? Created;
    public event Action? Clicked;
    public event Action? DoubleClicked;
    /// <summary>Ctrl+wheel: positive = zoom in.</summary>
    public event Action<int>? ZoomWheel;
    /// <summary>Middle-button drag, in physical pixels since the last move.</summary>
    public event Action<int, int>? Pan;
    /// <summary>Right-click, in client pixels of this window.</summary>
    public event Action<int, int>? RightClicked;

    int _lastX, _lastY;
    bool _panning;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (!_registered)
        {
            var cls = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                style = CS_DBLCLKS,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Procedure),
                hInstance = GetModuleHandleW(IntPtr.Zero),
                hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)32512),
                hbrBackground = GetStockObject(4), // BLACK_BRUSH
                lpszClassName = ClassName,
            };
            RegisterClassExW(ref cls);
            _registered = true;
        }
        Handle = Win32.CreateWindowExW(0, ClassName, "", Win32.WS_CHILD | Win32.WS_VISIBLE | Win32.WS_CLIPSIBLINGS
            | Win32.WS_CLIPCHILDREN, 0, 0, 1, 1, parent.Handle, IntPtr.Zero, GetModuleHandleW(IntPtr.Zero), IntPtr.Zero);
        if (Handle == IntPtr.Zero) return base.CreateNativeControlCore(parent);
        Hosts[Handle] = this;
        Created?.Invoke(Handle);
        return new PlatformHandle(Handle, "HWND");
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        // The window lives as long as the app; mpv keeps drawing into it.
    }

    /// <summary>Disables mpv's inner window(s) so the mouse comes to this host. Cheap; call
    /// after mpv has created its video window. Returns true once one was found.</summary>
    public bool CaptureMouseFromPlayer()
    {
        if (Handle == IntPtr.Zero) return false;
        bool found = false;
        EnumChildWindows(Handle, (child, _) =>
        {
            found = true;
            if (IsWindowEnabled(child)) EnableWindow(child, false);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    static IntPtr Dispatch(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (!Hosts.TryGetValue(hwnd, out var host)) return DefWindowProcW(hwnd, message, wParam, lParam);
        int x = (short)((long)lParam & 0xFFFF), y = (short)(((long)lParam >> 16) & 0xFFFF);
        switch (message)
        {
            case WM_ERASEBKGND:
                return (IntPtr)1;
            case WM_LBUTTONDOWN:
                host.Clicked?.Invoke();
                return IntPtr.Zero;
            case WM_LBUTTONDBLCLK:
                host.DoubleClicked?.Invoke();
                return IntPtr.Zero;
            case WM_MOUSEWHEEL:
                if (((long)wParam & MK_CONTROL) != 0)
                {
                    host.ZoomWheel?.Invoke((short)(((long)wParam >> 16) & 0xFFFF) > 0 ? 1 : -1);
                    return IntPtr.Zero;
                }
                break;
            case WM_MBUTTONDOWN:
                host._panning = true;
                host._lastX = x;
                host._lastY = y;
                SetCapture(hwnd);
                return IntPtr.Zero;
            case WM_MOUSEMOVE:
                if (host._panning)
                {
                    host.Pan?.Invoke(x - host._lastX, y - host._lastY);
                    host._lastX = x;
                    host._lastY = y;
                }
                return IntPtr.Zero;
            case 0x0205: // WM_RBUTTONUP
                host.RightClicked?.Invoke(x, y);
                return IntPtr.Zero;
            case WM_MBUTTONUP:
                host._panning = false;
                ReleaseCapture();
                return IntPtr.Zero;
            case WM_CAPTURECHANGED:
                host._panning = false;
                break;
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }
}
