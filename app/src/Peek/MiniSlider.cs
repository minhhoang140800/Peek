using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Peek;

/// <summary>Small horizontal slider (volume, brush size): thin track, round knob.</summary>
public sealed class MiniSlider : Control
{
    static readonly IBrush Track = new SolidColorBrush(Color.Parse("#4a4a4a"));
    static readonly IBrush Fill = new SolidColorBrush(Color.Parse("#f1f1f1"));
    double _value;
    bool _dragging;

    public event Action<double>? Changed;

    public MiniSlider()
    {
        Width = 84;
        Height = 24;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public double Value
    {
        get => _value;
        set { _value = Math.Clamp(value, 0, 1); InvalidateVisual(); }
    }

    void SetFrom(Point point)
    {
        double width = Math.Max(1, Bounds.Width - 12);
        Value = (point.X - 6) / width;
        Changed?.Invoke(_value);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _dragging = true;
        e.Pointer.Capture(this);
        SetFrom(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) SetFrom(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Value += e.Delta.Y > 0 ? 0.05 : -0.05;
        Changed?.Invoke(_value);
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        double y = Bounds.Height / 2;
        double left = 6, right = Bounds.Width - 6;
        double x = left + (right - left) * _value;
        context.FillRectangle(Track, new Rect(left, y - 1.5, right - left, 3), 1.5f);
        context.FillRectangle(Fill, new Rect(left, y - 1.5, x - left, 3), 1.5f);
        context.DrawEllipse(Fill, null, new Point(x, y), IsPointerOver || _dragging ? 6.5 : 5.5, IsPointerOver || _dragging ? 6.5 : 5.5);
    }
}
