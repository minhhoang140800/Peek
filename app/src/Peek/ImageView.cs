using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Peek;

/// <summary>Draws one bitmap: fit to the view by default, Ctrl+wheel zooms at the
/// cursor, drag pans when zoomed, double-click toggles fit / 100%.</summary>
public sealed class ImageView : Control
{
    LoadedImage? _image;
    double _zoom;          // 0 = fit
    Vector _pan;           // offset of the image centre from the view centre (DIPs)
    Point? _dragFrom;
    Vector _panAtDrag;

    public event Action? ZoomChanged;

    public ImageView()
    {
        ClipToBounds = true;
        Focusable = false;
    }

    public void Show(LoadedImage? image)
    {
        _image = image;
        _zoom = 0;
        _pan = default;
        InvalidateVisual();
        ZoomChanged?.Invoke();
    }

    /// <summary>Current scale in percent of source pixels.</summary>
    public double ZoomPercent => _image == null ? 100 : Scale() * 100 * DeviceScale();

    public bool IsFit => _zoom == 0;

    Size Oriented()
    {
        if (_image == null) return default;
        var size = _image.Bitmap.Size;
        // Bitmap.Size is in DIPs at 96 dpi == pixels.
        return _image.Orientation >= 5 ? new Size(size.Height, size.Width) : size;
    }

    double DeviceScale() => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    double FitScale()
    {
        var size = Oriented();
        if (size.Width <= 0 || size.Height <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0) return 1;
        double fit = Math.Min(Bounds.Width / size.Width, Bounds.Height / size.Height);
        // Never enlarge small images past 1:1 physical pixels when fitting.
        return Math.Min(fit, 1 / DeviceScale());
    }

    double Scale() => _zoom == 0 ? FitScale() : _zoom;

    public void ZoomBy(double factor, Point? around = null)
    {
        if (_image == null) return;
        double old = Scale();
        double next = Math.Clamp(old * factor, 0.02, 32);
        var anchor = around ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var centre = new Point(Bounds.Width / 2, Bounds.Height / 2) + _pan;
        // Keep the source point under the cursor still.
        var offset = anchor - centre;
        _pan += offset - offset * (next / old);
        _zoom = next;
        if (Math.Abs(next - FitScale()) < 0.0005) { _zoom = 0; _pan = default; }
        InvalidateVisual();
        ZoomChanged?.Invoke();
    }

    public void ResetFit()
    {
        _zoom = 0;
        _pan = default;
        InvalidateVisual();
        ZoomChanged?.Invoke();
    }

    public void ToggleActual(Point at)
    {
        if (_image == null) return;
        if (_zoom == 0) ZoomBy(1 / DeviceScale() / FitScale(), at);
        else ResetFit();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        ZoomBy(e.Delta.Y > 0 ? 1.15 : 1 / 1.15, e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.ClickCount == 2)
        {
            ToggleActual(e.GetPosition(this));
            e.Handled = true;
            return;
        }
        if (_zoom != 0 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _dragFrom = e.GetPosition(this);
            _panAtDrag = _pan;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFrom is { } from)
        {
            _pan = _panAtDrag + (e.GetPosition(this) - from);
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragFrom = null;
        e.Pointer.Capture(null);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_zoom == 0) ZoomChanged?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        if (_image == null) return;
        var bitmap = _image.Bitmap;
        double scale = Scale();
        var oriented = Oriented();
        var size = new Size(oriented.Width * scale, oriented.Height * scale);
        var centre = new Point(Bounds.Width / 2, Bounds.Height / 2) + (_zoom == 0 ? default : _pan);
        var dest = new Rect(centre.X - size.Width / 2, centre.Y - size.Height / 2, size.Width, size.Height);
        var mode = scale * DeviceScale() >= 2 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality;
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = mode }))
        {
            if (_image.Orientation == 1)
            {
                context.DrawImage(bitmap, new Rect(bitmap.Size), dest);
                return;
            }
            // Rotate/flip around the destination centre for EXIF orientations 2-8.
            var raw = bitmap.Size;
            var drawn = new Size(raw.Width * scale, raw.Height * scale);
            var matrix = Matrix.CreateTranslation(-dest.Center.X, -dest.Center.Y) * Orientation(_image.Orientation)
                         * Matrix.CreateTranslation(dest.Center.X, dest.Center.Y);
            using (context.PushTransform(matrix))
            {
                var rawDest = new Rect(dest.Center.X - drawn.Width / 2, dest.Center.Y - drawn.Height / 2, drawn.Width, drawn.Height);
                context.DrawImage(bitmap, new Rect(raw), rawDest);
            }
        }
    }

    static Matrix Orientation(int value) => value switch
    {
        2 => Matrix.CreateScale(-1, 1),
        3 => Matrix.CreateRotation(Math.PI),
        4 => Matrix.CreateScale(1, -1),
        5 => Matrix.CreateScale(-1, 1) * Matrix.CreateRotation(Math.PI / 2),
        6 => Matrix.CreateRotation(Math.PI / 2),
        7 => Matrix.CreateScale(-1, 1) * Matrix.CreateRotation(-Math.PI / 2),
        8 => Matrix.CreateRotation(-Math.PI / 2),
        _ => Matrix.Identity,
    };
}
