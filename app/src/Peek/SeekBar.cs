using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Peek;

/// <summary>YouTube-style thin seek bar: thicker on hover, knob while hovering or dragging.</summary>
public sealed class SeekBar : Control
{
    static readonly IBrush Track = new SolidColorBrush(Color.Parse("#3d3d3d"));
    static readonly IBrush Hover = new SolidColorBrush(Color.Parse("#6a6a6a"));
    static readonly IBrush Played = new SolidColorBrush(Color.Parse("#e8453c"));

    double _duration, _position;
    double? _hover;
    bool _dragging;

    /// <summary>Seek to seconds; final = mouse released (exact seek).</summary>
    public event Action<double, bool>? Seek;
    /// <summary>Hover moved: seconds and x in this control, or null when the pointer left.</summary>
    public event Action<double?, double>? HoverChanged;

    public SeekBar()
    {
        Height = 16;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public bool IsDragging => _dragging;

    public void Update(double position, double duration)
    {
        if (_dragging) return;
        if (Math.Abs(position - _position) < 0.01 && Math.Abs(duration - _duration) < 0.01) return;
        _position = position;
        _duration = duration;
        InvalidateVisual();
    }

    const double Inset = 8;

    double At(double x)
    {
        double width = Math.Max(1, Bounds.Width - 2 * Inset);
        return Math.Clamp((x - Inset) / width, 0, 1) * _duration;
    }

    double X(double seconds) => Inset + (Bounds.Width - 2 * Inset) * (_duration > 0 ? Math.Clamp(seconds / _duration, 0, 1) : 0);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_duration <= 0) return;
        double x = e.GetPosition(this).X;
        _hover = At(x);
        if (_dragging)
        {
            _position = _hover.Value;
            Seek?.Invoke(_position, false);
        }
        HoverChanged?.Invoke(_hover, Math.Clamp(x, Inset, Bounds.Width - Inset));
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_dragging) return;
        _hover = null;
        HoverChanged?.Invoke(null, 0);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_duration <= 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        e.Pointer.Capture(this);
        _position = At(e.GetPosition(this).X);
        Seek?.Invoke(_position, false);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        _position = At(e.GetPosition(this).X);
        Seek?.Invoke(_position, true);
        if (!IsPointerOver) { _hover = null; HoverChanged?.Invoke(null, 0); }
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
    }

    public override void Render(DrawingContext context)
    {
        bool active = _hover != null || _dragging;
        double thickness = active ? 5 : 3;
        double y = Bounds.Height / 2 - thickness / 2;
        double left = Inset, right = Bounds.Width - Inset;
        context.FillRectangle(Track, new Rect(left, y, Math.Max(0, right - left), thickness), (float)(thickness / 2));
        double played = X(_position);
        if (active && _hover is { } hover && !_dragging && X(hover) > played)
            context.FillRectangle(Hover, new Rect(played, y, X(hover) - played, thickness));
        context.FillRectangle(Played, new Rect(left, y, Math.Max(0, played - left), thickness), (float)(thickness / 2));
        if (active) context.DrawEllipse(Played, null, new Point(played, Bounds.Height / 2), 6.5, 6.5);
    }
}
