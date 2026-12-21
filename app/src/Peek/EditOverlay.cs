using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Peek;

public enum EditMode { None, Crop, Brush }

/// <summary>Interaction layer above the image for cropping (frame with handles) and
/// for painting the area to erase. Works in image pixels; the ImageView maps them.</summary>
public sealed class EditOverlay : Control
{
    static readonly IBrush Shade = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));
    static readonly IPen Frame = new Pen(Brushes.White, 1);
    static readonly IPen Guide = new Pen(new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), 1);
    static readonly IBrush Label = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0));

    readonly ImageView _view;
    EditMode _mode;
    int _width, _height;          // image pixels

    // crop state (image pixels)
    Rect _crop;
    double _ratio;                // width / height, 0 = free
    string _handle = "";
    Point _dragStart;
    Rect _cropAtStart;

    // brush state
    WriteableBitmap? _maskBitmap;
    public byte[]? Mask { get; private set; }
    public double BrushScreenRadius = 22;
    public bool HasMask { get; private set; }
    Point? _lastPaint;
    Point? _hover;

    Point? _panFrom;

    public event Action? Changed;
    public event Action<int, Point>? WheelZoom;

    public EditOverlay(ImageView view)
    {
        _view = view;
        IsVisible = false;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public EditMode Mode => _mode;
    public Rect CropRect => _crop;

    public void Start(EditMode mode, int width, int height)
    {
        _mode = mode;
        _width = width;
        _height = height;
        _ratio = 0;
        _crop = new Rect(0, 0, width, height);
        ClearMask();
        IsVisible = mode != EditMode.None;
        Cursor = new Cursor(mode == EditMode.Brush ? StandardCursorType.None : StandardCursorType.Cross);
        InvalidateVisual();
    }

    public void Stop()
    {
        _mode = EditMode.None;
        IsVisible = false;
        _maskBitmap?.Dispose();
        _maskBitmap = null;
        Mask = null;
        HasMask = false;
    }

    public void ClearMask()
    {
        _maskBitmap?.Dispose();
        _maskBitmap = null;
        Mask = null;
        HasMask = false;
        if (_mode == EditMode.Brush && _width > 0)
        {
            Mask = new byte[_width * _height];
            _maskBitmap = new WriteableBitmap(new PixelSize(_width, _height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }
        InvalidateVisual();
        Changed?.Invoke();
    }

    /// <summary>Crop frame aspect ratio (width/height), 0 = free. Fits the largest centred frame.</summary>
    public void SetRatio(double ratio)
    {
        _ratio = ratio;
        if (ratio > 0)
        {
            double w = _width, h = w / ratio;
            if (h > _height) { h = _height; w = h * ratio; }
            _crop = new Rect((_width - w) / 2, (_height - h) / 2, w, h);
        }
        else _crop = new Rect(0, 0, _width, _height);
        InvalidateVisual();
        Changed?.Invoke();
    }

    Rect Display => _view.DisplayRect;
    double PixelToView => Display.Width / Math.Max(1, _width);

    Point ToImage(Point p) => new((p.X - Display.X) / PixelToView, (p.Y - Display.Y) / PixelToView);
    Rect ToView(Rect r) => new(Display.X + r.X * PixelToView, Display.Y + r.Y * PixelToView, r.Width * PixelToView, r.Height * PixelToView);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            WheelZoom?.Invoke(e.Delta.Y > 0 ? 1 : -1, e.GetPosition(this));
            e.Handled = true;
        }
        else if (_mode == EditMode.Brush)
        {
            BrushScreenRadius = Math.Clamp(BrushScreenRadius * (e.Delta.Y > 0 ? 1.15 : 1 / 1.15), 4, 300);
            InvalidateVisual();
            Changed?.Invoke();
            e.Handled = true;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var props = e.GetCurrentPoint(this).Properties;
        var at = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
        if (props.IsMiddleButtonPressed) { _panFrom = at; return; }
        if (!props.IsLeftButtonPressed) return;
        if (_mode == EditMode.Brush)
        {
            _lastPaint = null;
            Paint(at);
            return;
        }
        _dragStart = ToImage(at);
        _cropAtStart = _crop;
        _handle = HitHandle(at);
        if (_handle == "")
        {
            _handle = "new";
            _crop = new Rect(_dragStart, new Size(0, 0));
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (_panFrom is { } from)
        {
            _view.PanBy(at - from);
            _panFrom = at;
            InvalidateVisual();
            return;
        }
        if (_mode == EditMode.Brush)
        {
            _hover = at;
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) Paint(at);
            InvalidateVisual();
            return;
        }
        if (_handle == "" || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            var hit = HitHandle(at);
            Cursor = new Cursor(hit switch
            {
                "move" => StandardCursorType.SizeAll,
                "l" or "r" => StandardCursorType.SizeWestEast,
                "t" or "b" => StandardCursorType.SizeNorthSouth,
                "tl" or "br" => StandardCursorType.TopLeftCorner,
                "tr" or "bl" => StandardCursorType.TopRightCorner,
                _ => StandardCursorType.Cross,
            });
            return;
        }
        DragCrop(ToImage(at));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        _panFrom = null;
        _lastPaint = null;
        if (_mode == EditMode.Crop && (_crop.Width < 4 || _crop.Height < 4)) _crop = _cropAtStart;
        _handle = "";
        InvalidateVisual();
        Changed?.Invoke();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        InvalidateVisual();
    }

    string HitHandle(Point at)
    {
        var r = ToView(_crop);
        const double grab = 10;
        bool nearL = Math.Abs(at.X - r.Left) < grab, nearR = Math.Abs(at.X - r.Right) < grab;
        bool nearT = Math.Abs(at.Y - r.Top) < grab, nearB = Math.Abs(at.Y - r.Bottom) < grab;
        bool inY = at.Y > r.Top - grab && at.Y < r.Bottom + grab, inX = at.X > r.Left - grab && at.X < r.Right + grab;
        if (nearT && nearL) return "tl";
        if (nearT && nearR) return "tr";
        if (nearB && nearL) return "bl";
        if (nearB && nearR) return "br";
        if (nearL && inY) return "l";
        if (nearR && inY) return "r";
        if (nearT && inX) return "t";
        if (nearB && inX) return "b";
        return r.Contains(at) ? "move" : "";
    }

    void DragCrop(Point p)
    {
        p = new Point(Math.Clamp(p.X, 0, _width), Math.Clamp(p.Y, 0, _height));
        var s = _cropAtStart;
        double l = s.Left, t = s.Top, r = s.Right, b = s.Bottom;
        switch (_handle)
        {
            case "move":
                var d = p - _dragStart;
                double x = Math.Clamp(s.X + d.X, 0, _width - s.Width), y = Math.Clamp(s.Y + d.Y, 0, _height - s.Height);
                _crop = new Rect(x, y, s.Width, s.Height);
                InvalidateVisual();
                return;
            case "new": l = _dragStart.X; t = _dragStart.Y; r = p.X; b = p.Y; break;
            default:
                if (_handle.Contains('l')) l = p.X;
                if (_handle.Contains('r')) r = p.X;
                if (_handle.Contains('t')) t = p.Y;
                if (_handle.Contains('b')) b = p.Y;
                break;
        }
        var rect = new Rect(new Point(Math.Min(l, r), Math.Min(t, b)), new Point(Math.Max(l, r), Math.Max(t, b)));
        if (_ratio > 0)
        {
            // Keep the ratio; the dragged side decides, anchored at the opposite corner.
            double w = rect.Width, h = rect.Height;
            if (_handle is "t" or "b") w = h * _ratio; else h = w / _ratio;
            if (h > _height) { h = _height; w = h * _ratio; }
            if (w > _width) { w = _width; h = w / _ratio; }
            double ax = (_handle.Contains('l') || (_handle == "new" && p.X < _dragStart.X)) ? rect.Right - w : rect.Left;
            double ay = (_handle.Contains('t') || (_handle == "new" && p.Y < _dragStart.Y)) ? rect.Bottom - h : rect.Top;
            rect = new Rect(Math.Clamp(ax, 0, _width - w), Math.Clamp(ay, 0, _height - h), w, h);
        }
        _crop = rect.Intersect(new Rect(0, 0, _width, _height));
        InvalidateVisual();
    }

    void Paint(Point at)
    {
        if (Mask == null || _maskBitmap == null) return;
        var from = _lastPaint ?? at;
        _lastPaint = at;
        double radius = BrushScreenRadius / PixelToView;
        double step = Math.Max(1, radius / 3);
        var a = ToImage(from);
        var b = ToImage(at);
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double distance = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
        int minX = int.MaxValue, minY = int.MaxValue, maxX = 0, maxY = 0;
        for (double t = 0; t <= distance; t += step)
        {
            var c = new Point(a.X + dx * t / distance, a.Y + dy * t / distance);
            int x0 = Math.Max(0, (int)(c.X - radius)), x1 = Math.Min(_width - 1, (int)(c.X + radius));
            int y0 = Math.Max(0, (int)(c.Y - radius)), y1 = Math.Min(_height - 1, (int)(c.Y + radius));
            double r2 = radius * radius;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    if ((x - c.X) * (x - c.X) + (y - c.Y) * (y - c.Y) <= r2) Mask[y * _width + x] = 255;
            minX = Math.Min(minX, x0); minY = Math.Min(minY, y0); maxX = Math.Max(maxX, x1); maxY = Math.Max(maxY, y1);
        }
        if (minX > maxX) return;
        HasMask = true;
        // Refresh the red preview only where the brush went.
        using (var fb = _maskBitmap.Lock())
        {
            unsafe
            {
                var basePtr = (byte*)fb.Address;
                for (int y = minY; y <= maxY; y++)
                {
                    var row = (uint*)(basePtr + y * fb.RowBytes);
                    for (int x = minX; x <= maxX; x++)
                        row[x] = Mask[y * _width + x] != 0 ? 0x80742016u : 0u; // premultiplied red, ~50%
                }
            }
        }
        InvalidateVisual();
        Changed?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        if (_mode == EditMode.None) return;
        var display = Display;
        if (_mode == EditMode.Brush)
        {
            if (_maskBitmap != null) context.DrawImage(_maskBitmap, new Rect(0, 0, _width, _height), display);
            if (_hover is { } h)
            {
                context.DrawEllipse(null, new Pen(Brushes.Black, 2.5), h, BrushScreenRadius, BrushScreenRadius);
                context.DrawEllipse(null, new Pen(Brushes.White, 1.2), h, BrushScreenRadius, BrushScreenRadius);
            }
            return;
        }
        var r = ToView(_crop);
        var all = new Rect(Bounds.Size);
        // Shade outside the frame (four bands).
        context.FillRectangle(Shade, new Rect(all.Left, all.Top, all.Width, Math.Max(0, r.Top - all.Top)));
        context.FillRectangle(Shade, new Rect(all.Left, r.Bottom, all.Width, Math.Max(0, all.Bottom - r.Bottom)));
        context.FillRectangle(Shade, new Rect(all.Left, r.Top, Math.Max(0, r.Left - all.Left), r.Height));
        context.FillRectangle(Shade, new Rect(r.Right, r.Top, Math.Max(0, all.Right - r.Right), r.Height));
        for (int i = 1; i < 3; i++)
        {
            context.DrawLine(Guide, new Point(r.Left + r.Width * i / 3, r.Top), new Point(r.Left + r.Width * i / 3, r.Bottom));
            context.DrawLine(Guide, new Point(r.Left, r.Top + r.Height * i / 3), new Point(r.Right, r.Top + r.Height * i / 3));
        }
        context.DrawRectangle(Frame, r);
        var corner = new Pen(Brushes.White, 3);
        const double c = 14;
        foreach (var (p, dx, dy) in new[] { (r.TopLeft, 1, 1), (r.TopRight, -1, 1), (r.BottomLeft, 1, -1), (r.BottomRight, -1, -1) })
        {
            context.DrawLine(corner, p, p + new Vector(c * dx, 0));
            context.DrawLine(corner, p, p + new Vector(0, c * dy));
        }
        var text = new FormattedText($"{(int)Math.Round(_crop.Width)} × {(int)Math.Round(_crop.Height)}",
            System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.White);
        var box = new Rect(r.Left, r.Bottom + 6, text.Width + 14, text.Height + 6);
        context.FillRectangle(Label, box, 6);
        context.DrawText(text, box.TopLeft + new Vector(7, 3));
    }
}
