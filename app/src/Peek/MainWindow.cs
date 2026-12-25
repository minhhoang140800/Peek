using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Peek;

public sealed partial class MainWindow : Window
{
    // ---- palette ----
    static readonly IBrush Bg = Brush.Parse("#0f0f0f");
    static readonly IBrush Bar = Brush.Parse("#161616");
    static readonly IBrush Text = Brush.Parse("#f1f1f1");
    static readonly IBrush Dim = Brush.Parse("#a3a3a3");
    static readonly IBrush Faint = Brush.Parse("#6b6b6b");
    static readonly IBrush EdgeFill = new SolidColorBrush(Color.FromArgb(0x2E, 0xA0, 0xA0, 0xA0));

    // ---- icons (24x24 paths) ----
    const string IconPlay = "M8 5.5v13a1 1 0 0 0 1.5.86l10.3-6.5a1 1 0 0 0 0-1.72L9.5 4.64A1 1 0 0 0 8 5.5z";
    const string IconPause = "M7 5h3.2v14H7zM13.8 5H17v14h-3.2z";
    const string IconVolume = "M4 9h3.5L12 5v14l-4.5-4H4z M15.5 8.5a5 5 0 0 1 0 7 M18 6a8.5 8.5 0 0 1 0 12";
    const string IconMute = "M4 9h3.5L12 5v14l-4.5-4H4z M16 9l5 6 M21 9l-5 6";
    const string IconCamera = "M4 8.5A1.5 1.5 0 0 1 5.5 7h2.3l1.4-2h5.6l1.4 2h2.3A1.5 1.5 0 0 1 20 8.5v9A1.5 1.5 0 0 1 18.5 19h-13A1.5 1.5 0 0 1 4 17.5z M15.2 13a3.2 3.2 0 1 1-6.4 0a3.2 3.2 0 1 1 6.4 0";
    const string IconFull = "M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5";
    const string IconMore = "M3.3 12a1.7 1.7 0 1 0 3.4 0a1.7 1.7 0 1 0-3.4 0M10.3 12a1.7 1.7 0 1 0 3.4 0a1.7 1.7 0 1 0-3.4 0M17.3 12a1.7 1.7 0 1 0 3.4 0a1.7 1.7 0 1 0-3.4 0";
    const string IconPrev = "M15 5l-7 7 7 7";
    const string IconNext = "M9 5l7 7-7 7";
    const string IconNote = "M9 18V5l11-2v13 M9 18a2.5 2.5 0 1 1-5 0a2.5 2.5 0 1 1 5 0 M20 16a2.5 2.5 0 1 1-5 0a2.5 2.5 0 1 1 5 0";

    readonly Settings _settings = Settings.Load();

    // ---- layout ----
    readonly Grid _root = new();
    readonly Border _titleRow = new();
    readonly TextBlock _fileName = new();
    readonly TextBlock _filePath = new();
    readonly Button _updateButton = new();
    readonly Button _moreButton = new();
    readonly Panel _stage = new() { Background = Brushes.Black };
    readonly ImageView _imageView = new();
    readonly VideoHost _videoHost = new() { IsVisible = false };
    readonly StackPanel _audioPanel = new() { IsVisible = false, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 14 };
    readonly TextBlock _audioTitle = new();
    readonly TextBlock _message = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
    readonly Border _controls = new();
    readonly SeekBar _seekBar = new();
    readonly Grid _mediaRow = new();
    readonly Grid _imageRow = new();
    readonly Button _playButton = new();
    readonly Button _muteButton = new();
    readonly MiniSlider _volume = new();
    readonly TextBlock _time = new();
    readonly Button _speedButton = new();
    readonly Button _shotButton = new();
    readonly Button _zoomButton = new();
    readonly Button _imageZoomButton = new();
    readonly TextBlock _position = new();
    readonly TextBlock _orderLabel = new();
    readonly TextBlock _imageInfo = new();

    // Popups draw above the video window (it is a separate native window).
    readonly Popup _leftEdge = new();
    readonly Popup _rightEdge = new();
    readonly Popup _toast = new();
    readonly TextBlock _toastText = new();
    readonly Popup _hoverTime = new();
    readonly TextBlock _hoverTimeText = new();

    // ---- state ----
    Mpv? _mpv;
    string? _current;
    MediaKind _kind;
    List<MediaEntry> _list = new();
    string? _listFolder;
    int _index = -1;
    CancellationTokenSource? _imageCancel;
    CancellationTokenSource? _prefetchCancel;
    LoadedImage? _shown;
    CancellationTokenSource? _listCancel;
    readonly Dictionary<string, LoadedImage> _cache = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> _cacheOrder = new();
    double _speed = 1;
    double _videoZoom;
    readonly DispatcherTimer _mediaTimer;
    readonly DispatcherTimer _edgeTimer;
    readonly DispatcherTimer _toastTimer;
    readonly DispatcherTimer _clickTimer;
    bool _lastPaused = true;
    int _lastSecond = -1;
    int _mouseTicks;
    bool _buffering;
    double _lastDuration = -1;
    string? _pendingMedia;
    Updater.Release? _available;
    WindowState _beforeFullscreen = WindowState.Normal;

    public MainWindow()
    {
        Title = "Peek";
        Background = Bg;
        Width = _settings.Width;
        Height = _settings.Height;
        MinWidth = 480;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (_settings.Maximized) WindowState = WindowState.Maximized;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 32;
        ExtendClientAreaChromeHints = Avalonia.Platform.ExtendClientAreaChromeHints.PreferSystemChrome;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;
        Foreground = Text;
        // Tooltips are labels only: the pointer passes through them to the buttons below.
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<ToolTip>())
        {
            Setters = { new Avalonia.Styling.Setter(IsHitTestVisibleProperty, false) },
        });
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (_kind != MediaKind.Video || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            StepZoom(e.Delta.Y > 0 ? 1 : -1, null);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        BuildTitle();
        BuildStage();
        BuildControls();
        BuildPopups();
        BuildContextMenu();

        _root.RowDefinitions = new RowDefinitions("32,*,Auto");
        Grid.SetRow(_titleRow, 0);
        Grid.SetRow(_stage, 1);
        Grid.SetRow(_controls, 2);
        _root.Children.Add(_titleRow);
        _root.Children.Add(_stage);
        _root.Children.Add(_controls);
        Content = _root;

        _mediaTimer = Timer(100, DispatcherPriority.Background, RefreshMedia);
        _edgeTimer = Timer(80, DispatcherPriority.Background, RefreshEdges);
        _toastTimer = Timer(2600, DispatcherPriority.Background, () => { _toast.IsOpen = false; _toastTimer!.Stop(); });
        _clickTimer = Timer(260, DispatcherPriority.Input, () => { _clickTimer!.Stop(); TogglePause(); });
        // The edge bars follow the mouse whether or not Peek is the active window.
        Opened += (_, _) => { _edgeTimer.Start(); FitChrome(); };
        ScalingChanged += (_, _) => FitChrome();
        Closing += (_, _) => SaveWindow();
        ShowEmpty();
        DispatcherTimer.RunOnce(() => _ = AutoUpdateAsync(), TimeSpan.FromSeconds(12));
    }

    /// <summary>A stopped timer (the Avalonia constructor with a callback starts it at once).</summary>
    static DispatcherTimer Timer(int milliseconds, DispatcherPriority priority, Action tick)
    {
        var timer = new DispatcherTimer(priority) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => tick();
        return timer;
    }

    // =====================================================================
    // Layout
    // =====================================================================

    /// <summary>Icon drawn in a fixed 24x24 box scaled to size, so every glyph keeps its
    /// position inside the box (centred chevrons, dots on the caption line).</summary>
    static Control MakeIcon(string data, bool filled = false, double size = 18, IBrush? brush = null)
    {
        var path = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data),
            StrokeThickness = filled ? 0 : 1.7,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        };
        if (filled) path.Fill = brush ?? Text; else path.Stroke = brush ?? Text;
        var box = new Canvas { Width = 24, Height = 24 };
        box.Children.Add(path);
        return new Viewbox { Width = size, Height = size, Stretch = Stretch.Uniform, Child = box };
    }

    static Button FlatButton(object content, string tip, double minWidth = 36)
    {
        var button = new Button
        {
            Content = content,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 0),
            Height = 34,
            MinWidth = minWidth,
            CornerRadius = new CornerRadius(8),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Focusable = false,
            Foreground = Text,
        };
        SetTip(button, tip);
        return button;
    }

    /// <summary>Tooltip shown above the button, never under the pointer, so it cannot
    /// cover the neighbouring buttons (it used to block hovering/clicking them).</summary>
    static void SetTip(Control control, object? tip)
    {
        ToolTip.SetTip(control, tip);
        ToolTip.SetPlacement(control, PlacementMode.Top);
        ToolTip.SetVerticalOffset(control, -6);
        ToolTip.SetShowDelay(control, 500);
    }

    void BuildTitle()
    {
        var logo = new Image { Width = 16, Height = 16, Margin = new Thickness(12, 0, 10, 0) };
        try { logo.Source = new Avalonia.Media.Imaging.Bitmap(Path.Combine(AppContext.BaseDirectory, "peek.ico")); } catch { }
        _fileName.VerticalAlignment = VerticalAlignment.Center;
        _fileName.Foreground = Text;
        _filePath.VerticalAlignment = VerticalAlignment.Center;
        _filePath.Foreground = Faint;
        _filePath.Margin = new Thickness(8, 0, 0, 0);
        _filePath.TextTrimming = TextTrimming.CharacterEllipsis;

        _updateButton.IsVisible = false;
        _updateButton.Background = Brush.Parse("#2a2a2a");
        _updateButton.Foreground = Text;
        _updateButton.Height = 26;
        _updateButton.Padding = new Thickness(10, 0);
        _updateButton.CornerRadius = new CornerRadius(6);
        _updateButton.VerticalContentAlignment = VerticalAlignment.Center;
        _updateButton.Margin = new Thickness(0, 0, 6, 0);
        _updateButton.Focusable = false;
        _updateButton.Click += (_, _) => InstallUpdate();

        var more = FlatButton(MakeIcon(IconMore, true, 16), "Thêm");
        more.Height = 28;
        _moreButton.Content = more.Content;
        CopyLook(more, _moreButton);
        _moreButton.Click += (_, _) => OpenMenu();

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(logo);
        left.Children.Add(_fileName);
        left.Children.Add(_filePath);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 146, 0) };
        right.Children.Add(_updateButton);
        right.Children.Add(_moreButton);
        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        dock.Children.Add(left);
        _titleRow.Background = Bg;
        _titleRow.Child = dock;
        _titleRow.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_titleRow).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) { WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; return; }
            BeginMoveDrag(e);
        };
    }

    static void CopyLook(Button from, Button to)
    {
        to.Background = from.Background;
        to.BorderThickness = from.BorderThickness;
        to.Padding = from.Padding;
        to.Height = from.Height;
        to.MinWidth = from.MinWidth;
        to.CornerRadius = from.CornerRadius;
        to.VerticalContentAlignment = from.VerticalContentAlignment;
        to.HorizontalContentAlignment = from.HorizontalContentAlignment;
        to.Focusable = false;
        to.Foreground = from.Foreground;
        SetTip(to, ToolTip.GetTip(from));
    }

    void BuildStage()
    {
        _videoHost.Created += handle => { if (_pendingMedia != null) Dispatcher.UIThread.Post(StartPendingMedia); };
        _audioPanel.Children.Add(new Border
        {
            Width = 180, Height = 180, CornerRadius = new CornerRadius(16), Background = Brush.Parse("#1c1c1c"),
            Child = new ContentControl { Content = MakeIcon(IconNote, false, 60, Faint), Foreground = Faint, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        _audioTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _audioTitle.FontSize = 17;
        _audioPanel.Children.Add(_audioTitle);
        _message.Foreground = Dim;
        _stage.Children.Add(_imageView);
        _stage.Children.Add(_videoHost);
        _stage.Children.Add(_audioPanel);
        _stage.Children.Add(_message);
        _stage.PointerPressed += (_, e) =>
        {
            // Click on the audio area or empty stage toggles playback, like the video surface.
            if (_kind == MediaKind.Audio && e.GetCurrentPoint(_stage).Properties.IsLeftButtonPressed) TogglePause();
        };
        _imageView.ZoomChanged += () =>
        {
            _imageZoomButton.Content = _imageView.IsFit ? "Vừa khung" : $"{_imageView.ZoomPercent:0}%";
            _imageZoomButton.Foreground = _imageView.IsFit ? Dim : Text;
        };
        _imageView.WheelZoom += (step, at) => StepZoom(step, at);
        _videoHost.Clicked += () => { _clickTimer.Stop(); _clickTimer.Start(); ReclaimKeyboard(); };
        _videoHost.DoubleClicked += () => { _clickTimer.Stop(); ToggleFullscreen(); ReclaimKeyboard(); };
        _videoHost.ZoomWheel += step => StepZoom(step, null);
        _videoHost.Pan += PanVideo;
    }

    void BuildControls()
    {
        _controls.Background = Bar;
        _controls.BorderBrush = Brush.Parse("#1d1d1d");
        _controls.BorderThickness = new Thickness(0, 1, 0, 0);

        // Media row: play, volume, time | speed, screenshot, zoom, fullscreen.
        _playButton.Content = MakeIcon(IconPlay, true);
        CopyLook(FlatButton(null!, "Phát / tạm dừng (Space)"), _playButton);
        _playButton.Click += (_, _) => TogglePause();
        _muteButton.Content = MakeIcon(IconVolume);
        CopyLook(FlatButton(null!, "Tắt tiếng (M)"), _muteButton);
        _muteButton.Click += (_, _) => ToggleMute();
        _volume.Value = _settings.Volume / 100;
        _volume.Changed += value => SetVolume(value * 100);
        _volume.Margin = new Thickness(0, 0, 10, 0);
        _time.VerticalAlignment = VerticalAlignment.Center;
        _speedButton.Content = "x1";
        CopyLook(FlatButton(null!, "Tốc độ"), _speedButton);
        _speedButton.Foreground = Dim;
        _speedButton.Click += (_, _) => OpenSpeedMenu();
        _shotButton.Content = MakeIcon(IconCamera);
        CopyLook(FlatButton(null!, "Chụp khung hình (Ctrl+S)"), _shotButton);
        _shotButton.Click += (_, _) => Screenshot();
        _zoomButton.Content = "Vừa khung";
        CopyLook(FlatButton(null!, "Zoom (Ctrl + lăn chuột, chuột giữa để kéo)"), _zoomButton);
        _zoomButton.Foreground = Dim;
        _zoomButton.Click += (_, _) => OpenZoomMenu(_zoomButton);
        var full = FlatButton(MakeIcon(IconFull), "Toàn màn hình (F11)");
        full.Click += (_, _) => ToggleFullscreen();

        var mediaLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        mediaLeft.Children.Add(_playButton);
        mediaLeft.Children.Add(_muteButton);
        mediaLeft.Children.Add(_volume);
        mediaLeft.Children.Add(_time);
        var mediaRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        mediaRight.Children.Add(_speedButton);
        mediaRight.Children.Add(_shotButton);
        mediaRight.Children.Add(_zoomButton);
        mediaRight.Children.Add(full);
        _mediaRow.ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto");
        _mediaRow.Height = 46;
        _mediaRow.Margin = new Thickness(10, 0);
        Grid.SetColumn(mediaRight, 2);
        _mediaRow.Children.Add(mediaLeft);
        _mediaRow.Children.Add(mediaRight);

        // Image row: prev/next, position, order, info | zoom.
        var prev = FlatButton(MakeIcon(IconPrev), "Ảnh trước (←)");
        prev.Click += (_, _) => Navigate(-1);
        var next = FlatButton(MakeIcon(IconNext), "Ảnh sau (→)");
        next.Click += (_, _) => Navigate(1);
        _position.VerticalAlignment = VerticalAlignment.Center;
        _position.Margin = new Thickness(10, 0);
        _orderLabel.VerticalAlignment = VerticalAlignment.Center;
        _orderLabel.Foreground = Dim;
        _orderLabel.FontSize = 12;
        _imageInfo.VerticalAlignment = VerticalAlignment.Center;
        _imageInfo.Foreground = Faint;
        _imageInfo.FontSize = 12;
        _imageInfo.Margin = new Thickness(14, 0, 0, 0);
        _imageZoomButton.Content = "Vừa khung";
        CopyLook(FlatButton(null!, "Zoom (Ctrl + lăn chuột, kéo chuột để di ảnh)"), _imageZoomButton);
        _imageZoomButton.Foreground = Dim;
        _imageZoomButton.Click += (_, _) => OpenZoomMenu(_imageZoomButton);
        var imageLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        imageLeft.Children.Add(prev);
        imageLeft.Children.Add(next);
        imageLeft.Children.Add(_position);
        imageLeft.Children.Add(_orderLabel);
        imageLeft.Children.Add(_imageInfo);
        _imageRow.ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto");
        _imageRow.Height = 46;
        _imageRow.Margin = new Thickness(10, 0);
        var imageRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        Grid.SetColumn(imageRight, 2);
        _imageZoomButton.VerticalAlignment = VerticalAlignment.Center;
        _imageRow.Children.Add(imageLeft);
        _imageRow.Children.Add(imageRight);
        BuildTools(imageRight);
        imageRight.Children.Add(_imageZoomButton);

        _seekBar.Seek += (seconds, final) => _mpv?.Command("seek", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), final ? "absolute+exact" : "absolute+keyframes");
        _seekBar.HoverChanged += ShowHoverTime;

        var stack = new StackPanel();
        stack.Children.Add(_seekBar);
        stack.Children.Add(_mediaRow);
        stack.Children.Add(_imageRow);
        _controls.Child = stack;
    }

    void BuildPopups()
    {
        foreach (var (popup, left) in new[] { (_leftEdge, true), (_rightEdge, false) })
        {
            var bar = new Border
            {
                Width = 48,
                CornerRadius = new CornerRadius(10),
                Background = EdgeFill,
                Opacity = 0.9,
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new ContentControl { Content = MakeIcon(left ? IconPrev : IconNext, false, 28, Brush.Parse("#d8d8d8")), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            bool goBack = left;
            bar.PointerPressed += (_, e) => { if (e.GetCurrentPoint(bar).Properties.IsLeftButtonPressed) { Navigate(goBack ? -1 : 1); e.Handled = true; } };
            popup.Child = bar;
            popup.PlacementTarget = _stage;
            popup.Placement = PlacementMode.AnchorAndGravity;
            popup.PlacementAnchor = left ? Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft : Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopRight;
            popup.PlacementGravity = left ? Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight : Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomLeft;
            popup.HorizontalOffset = left ? 8 : -8;
            popup.VerticalOffset = 8;
            popup.IsLightDismissEnabled = false;
            popup.ShouldUseOverlayLayer = false;
            _root.Children.Add(popup);
        }

        _toastText.Foreground = Text;
        _toastText.FontSize = 13;
        _toast.Child = new Border { Background = Brush.Parse("#212121"), BorderBrush = Brush.Parse("#303030"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 9), Child = _toastText };
        _toast.PlacementTarget = _stage;
        _toast.Placement = PlacementMode.AnchorAndGravity;
        _toast.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.Top;
        _toast.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.Bottom;
        _toast.VerticalOffset = 14;
        _toast.ShouldUseOverlayLayer = false;
        _root.Children.Add(_toast);

        _hoverTimeText.Foreground = Text;
        _hoverTimeText.FontSize = 12;
        _hoverTime.Child = new Border { Background = Brush.Parse("#e0000000"), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3), Child = _hoverTimeText };
        _hoverTime.PlacementTarget = _seekBar;
        _hoverTime.Placement = PlacementMode.AnchorAndGravity;
        _hoverTime.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft;
        _hoverTime.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.Top;
        _hoverTime.ShouldUseOverlayLayer = false;
        _hoverTime.IsHitTestVisible = false;
        _root.Children.Add(_hoverTime);
    }

    void ShowHoverTime(double? seconds, double x)
    {
        if (seconds is not { } value) { _hoverTime.IsOpen = false; return; }
        _hoverTimeText.Text = FormatTime(value);
        _hoverTime.HorizontalOffset = x;
        _hoverTime.VerticalOffset = -6;
        if (!_hoverTime.IsOpen) _hoverTime.IsOpen = true;
        else { _hoverTime.IsOpen = false; _hoverTime.IsOpen = true; }
    }

    // =====================================================================
    // Opening and navigation
    // =====================================================================

    void ShowEmpty()
    {
        _controls.IsVisible = false;
        _fileName.Text = "Peek";
        _filePath.Text = "";
        _message.Text = "Mở ảnh, video hoặc nhạc bằng Peek, hoặc kéo thả file vào đây.";
        _message.IsVisible = true;
    }

    IntPtr _launcher;
    string? _orderSource;

    public void Open(string path) => Open(path, IntPtr.Zero);

    public void Open(string path, IntPtr launcher)
    {
        _launcher = launcher;
        Log.Write("open " + path);
        if (Media.KindOf(path) != MediaKind.None)
        {
            // Show at once; a missing file reports itself through the image/video loader.
            Show(path);
            LoadList(Path.GetDirectoryName(path)!, path);
            return;
        }
        // Folders (or unknown paths) are checked off the UI thread: network shares can stall.
        _listCancel?.Cancel();
        var cancel = _listCancel = new CancellationTokenSource();
        var order = _settings.Order;
        _ = Task.Run(() => Directory.Exists(path) ? FolderList.Load(path, order, _launcher) : null, cancel.Token).ContinueWith(task =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (cancel.IsCancellationRequested) return;
                var list = task.IsCompletedSuccessfully ? task.Result : null;
                if (list == null) { Toast("Không mở được: " + path); return; }
                if (list.Count == 0) { Toast("Thư mục không có ảnh hay video."); return; }
                _current = null;
                ApplyList(path, list);
                Show(list[0].Path);
                _index = 0;
                UpdatePosition();
            });
        });
    }

    void LoadList(string folder, string? select)
    {
        _listCancel?.Cancel();
        var cancel = _listCancel = new CancellationTokenSource();
        var order = _settings.Order;
        var launcherWindow = _launcher;
        _ = Task.Run(() => FolderList.Load(folder, order, launcherWindow), cancel.Token).ContinueWith(task =>
        {
            if (task.IsCanceled || task.IsFaulted || cancel.IsCancellationRequested) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (cancel.IsCancellationRequested) return;
                ApplyList(folder, task.Result);
                Prefetch();
            });
        });
    }

    void ApplyList(string folder, List<MediaEntry> list)
    {
        _list = list;
        _listFolder = folder;
        _orderSource = (list as MediaList)?.Source;
        _index = _current == null ? -1 : list.FindIndex(e => string.Equals(e.Path, _current, StringComparison.OrdinalIgnoreCase));
        UpdatePosition();
    }

    void UpdatePosition()
    {
        if (_index >= 0)
        {
            // Position among files of the same kind, the ones next/previous walk through.
            var kind = _list[_index].Kind;
            int rank = 0, total = 0;
            for (int i = 0; i < _list.Count; i++)
            {
                if (_list[i].Kind != kind) continue;
                total++;
                if (i <= _index) rank++;
            }
            _position.Text = $"{rank} / {total}";
        }
        else _position.Text = "";
        _orderLabel.Text = _settings.Order switch
        {
            ListOrder.Explorer => _orderSource == "rustyfiles" ? "Theo rustyfiles" : "Theo Explorer",
            ListOrder.Name => "Tên A-Z",
            _ => "Mới sửa trước",
        };
    }

    async void Navigate(int step)
    {
        if (Editing && !await LeaveToolAsync()) return;
        int next = Neighbor(step);
        if (next < 0) return;
        _index = next;
        Show(_list[next].Path);
        UpdatePosition();
    }

    /// <summary>Index of the previous/next file of the same kind (image, video or audio),
    /// wrapping around the folder; -1 when there is no other file of that kind.</summary>
    int Neighbor(int step)
    {
        if (_list.Count == 0 || _index < 0) return -1;
        var kind = _list[_index].Kind;
        for (int i = 1; i < _list.Count; i++)
        {
            int at = ((_index + step * i) % _list.Count + _list.Count) % _list.Count;
            if (_list[at].Kind == kind) return at;
        }
        return -1;
    }

    void Show(string path)
    {
        if (Editing) EndTool();
        _current = path;
        _kind = Media.KindOf(path);
        _fileName.Text = Path.GetFileName(path);
        _filePath.Text = "· " + Path.GetDirectoryName(path);
        Title = Path.GetFileName(path) + " - Peek";
        _message.IsVisible = false;
        _controls.IsVisible = true;
        if (_listFolder != null && !string.Equals(_listFolder, Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase))
        {
            _list = new();
            _index = -1;
        }
        else if (_list.Count > 0)
        {
            _index = _list.FindIndex(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        }
        UpdatePosition();
        if (_kind == MediaKind.Image) ShowImage(path);
        else ShowMedia(path, _kind);
    }

    // ---- images ----

    void ShowImage(string path)
    {
        _mediaTimer.Stop();
        _mpv?.Stop();
        _videoHost.IsVisible = false;
        _audioPanel.IsVisible = false;
        _imageView.IsVisible = true;
        _seekBar.IsVisible = false;
        _mediaRow.IsVisible = false;
        _imageRow.IsVisible = true;
        _hoverTime.IsOpen = false;

        _imageCancel?.Cancel();
        _prefetchCancel?.Cancel();
        if (_cache.TryGetValue(path, out var cached))
        {
            Display(cached, path);
            Prefetch();
            return;
        }
        var cancel = _imageCancel = new CancellationTokenSource();
        var slow = DispatcherTimer.RunOnce(() => { if (!cancel.IsCancellationRequested) { _message.Text = "Đang mở…"; _message.IsVisible = true; } }, TimeSpan.FromMilliseconds(350));
        _ = Task.Run(() => ImageLoader.Load(path, cancel.Token), cancel.Token).ContinueWith(task =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                slow.Dispose();
                if (cancel.IsCancellationRequested || _current != path)
                {
                    if (task.IsCompletedSuccessfully) Remember(path, task.Result);
                    return;
                }
                _message.IsVisible = false;
                if (task.IsCompletedSuccessfully)
                {
                    Display(Remember(path, task.Result), path);
                    Prefetch();
                }
                else
                {
                    _imageView.Show(null);
                    _imageInfo.Text = "";
                    Log.Write("image failed " + path + ": " + task.Exception?.InnerException);
                    _message.Text = "Không mở được ảnh này.\n" + (task.Exception?.InnerException?.Message ?? "");
                    _message.IsVisible = true;
                }
            });
        });
    }

    string? _shownPath;

    void Display(LoadedImage image, string? path = null)
    {
        _shown = image;
        if (path != null) _shownPath = path;
        _imageView.Show(image);
        int w = image.SourceWidth, h = image.SourceHeight;
        if (image.Orientation >= 5) (w, h) = (h, w);
        _imageInfo.Text = $"{image.Note} · {w} × {h}";
    }

    /// <summary>Caches a decoded image and returns the instance that is kept (an
    /// earlier copy of the same file wins; the duplicate is released).</summary>
    LoadedImage Remember(string path, LoadedImage image)
    {
        if (_cache.TryGetValue(path, out var existing))
        {
            if (!ReferenceEquals(existing, image) && !ReferenceEquals(image, _shown)) image.Dispose();
            return existing;
        }
        _cache[path] = image;
        _cacheOrder.Add(path);
        // Keep the shown image plus a few neighbours; release the rest at once.
        while (_cacheOrder.Count > 5)
        {
            var old = _cacheOrder.FirstOrDefault(p => !string.Equals(p, _current, StringComparison.OrdinalIgnoreCase)
                && !(_cache.TryGetValue(p, out var c) && ReferenceEquals(c, _shown)));
            if (old == null) break;
            _cacheOrder.Remove(old);
            if (_cache.Remove(old, out var gone)) gone.Dispose();
        }
        return image;
    }

    void Prefetch()
    {
        if (_kind != MediaKind.Image || _index < 0 || _list.Count < 2) return;
        var wanted = new[] { 1, -1 }
            .Select(Neighbor).Where(i => i >= 0).Select(i => _list[i])
            .Where(e => e.Kind == MediaKind.Image && !_cache.ContainsKey(e.Path))
            .Select(e => e.Path).Distinct().ToList();
        if (wanted.Count == 0) return;
        _prefetchCancel?.Cancel();
        var token = (_prefetchCancel = new CancellationTokenSource()).Token;
        _ = Task.Run(() =>
        {
            foreach (var path in wanted)
            {
                if (token.IsCancellationRequested) return;
                try
                {
                    var image = ImageLoader.Load(path, token);
                    Dispatcher.UIThread.Post(() => { if (token.IsCancellationRequested && !_cache.ContainsKey(path)) image.Dispose(); else Remember(path, image); }, DispatcherPriority.Background);
                }
                catch { }
            }
        });
    }

    // ---- video and audio ----

    void ShowMedia(string path, MediaKind kind)
    {
        _imageCancel?.Cancel();
        _imageView.IsVisible = false;
        _imageView.Show(null);
        _shown = null;
        _imageRow.IsVisible = false;
        _seekBar.IsVisible = true;
        _mediaRow.IsVisible = true;
        _shotButton.IsVisible = kind == MediaKind.Video;
        _zoomButton.IsVisible = kind == MediaKind.Video;
        _audioPanel.IsVisible = kind == MediaKind.Audio;
        _audioTitle.Text = Path.GetFileNameWithoutExtension(path);
        // The video window stays in the tree for audio too, so mpv keeps one surface.
        _videoHost.IsVisible = true;
        // Audio keeps mpv's window alive as a 1 px corner dot (black on black).
        bool audio = kind == MediaKind.Audio;
        _videoHost.Width = audio ? 1 : double.NaN;
        _videoHost.Height = audio ? 1 : double.NaN;
        _videoHost.HorizontalAlignment = audio ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        _videoHost.VerticalAlignment = audio ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        _lastSecond = -1;
        _lastDuration = -1;
        _seekBar.Update(0, 0);
        _time.Text = "0:00";
        _pendingMedia = path;
        if (_videoHost.Handle != IntPtr.Zero) StartPendingMedia();
    }

    void StartPendingMedia()
    {
        var path = _pendingMedia;
        if (path == null || _videoHost.Handle == IntPtr.Zero) return;
        _pendingMedia = null;
        if (_mpv == null)
        {
            try
            {
                _mpv = new Mpv(_videoHost.Handle);
                _mpv.Message += message => Dispatcher.UIThread.Post(() => OnMpvMessage(message));
                _mpv.FileLoaded += ok => Dispatcher.UIThread.Post(() =>
                {
                    if (!ok && _current != null && _kind != MediaKind.Image)
                    {
                        Log.Write("mpv could not play " + _current);
                        _message.Text = "Không phát được file này.";
                        _message.IsVisible = true;
                    }
                });
            }
            catch (Exception error)
            {
                Log.Write("mpv start failed: " + error);
                _message.Text = "Không khởi động được trình phát (libmpv): " + error.Message;
                _message.IsVisible = true;
                return;
            }
        }
        _mpv.SetDouble("volume", _settings.Volume);
        _mpv.SetString("mute", _settings.Muted ? "yes" : "no");
        _mpv.SetDouble("speed", _speed);
        _mpv.SetString("vid", _kind == MediaKind.Video ? "auto" : "no");
        SetVideoZoom(0);
        UpdateMuteIcon();
        _mpv.Load(path);
        _mediaTimer.Start();
    }

    void OnMpvMessage(string message)
    {
        switch (message)
        {
            case "click":
                // Wait briefly so a double-click toggles fullscreen without pausing.
                _clickTimer.Stop();
                _clickTimer.Start();
                ReclaimKeyboard();
                break;
            case "dblclick":
                _clickTimer.Stop();
                ToggleFullscreen();
                break;
            case "zoom-in": StepZoom(1, null); break;
            case "zoom-out": StepZoom(-1, null); break;
        }
    }

    void RefreshMedia()
    {
        var mpv = _mpv;
        if (mpv == null || _kind == MediaKind.Image) return;
        // mpv may (re)create its inner window; keep it disabled so clicks reach Peek.
        if (++_mouseTicks % 10 == 1) _videoHost.CaptureMouseFromPlayer();
        // Network buffering: a quiet notice over the video while mpv waits for data.
        if (mpv.Buffering != _buffering)
        {
            _buffering = mpv.Buffering;
            if (_buffering) { _toastTimer.Stop(); _toastText.Text = "Đang tải video từ ổ mạng…"; _toast.IsOpen = true; }
            else if (_toastText.Text == "Đang tải video từ ổ mạng…") _toast.IsOpen = false;
        }
        bool paused = mpv.Paused || mpv.Ended;
        if (paused != _lastPaused)
        {
            _lastPaused = paused;
            _playButton.Content = MakeIcon(paused ? IconPlay : IconPause, true);
        }
        double time = mpv.Time, duration = mpv.Duration;
        _seekBar.Update(time, duration);
        int second = (int)time;
        if (second != _lastSecond || Math.Abs(duration - _lastDuration) > 0.5)
        {
            _lastSecond = second;
            _lastDuration = duration;
            _time.Inlines = new Avalonia.Controls.Documents.InlineCollection
            {
                new Avalonia.Controls.Documents.Run(FormatTime(time)),
                new Avalonia.Controls.Documents.Run(" / " + FormatTime(duration)) { Foreground = Dim },
            };
        }
    }

    static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var t = TimeSpan.FromSeconds(Math.Floor(seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    void TogglePause()
    {
        if (_mpv == null || _kind == MediaKind.Image) return;
        if (_mpv.Ended)
        {
            _mpv.Command("seek", "0", "absolute");
            _mpv.Command("set", "pause", "no");
            return;
        }
        _mpv.Command("cycle", "pause");
    }

    void SetVolume(double volume)
    {
        _settings.Volume = Math.Clamp(volume, 0, 100);
        _volume.Value = _settings.Volume / 100;
        if (_settings.Muted && volume > 0) { _settings.Muted = false; _mpv?.SetString("mute", "no"); }
        _mpv?.SetDouble("volume", _settings.Volume);
        UpdateMuteIcon();
    }

    void ToggleMute()
    {
        _settings.Muted = !_settings.Muted;
        _mpv?.SetString("mute", _settings.Muted ? "yes" : "no");
        UpdateMuteIcon();
    }

    void UpdateMuteIcon() => _muteButton.Content = MakeIcon(_settings.Muted || _settings.Volume == 0 ? IconMute : IconVolume);

    void SetSpeed(double speed)
    {
        _speed = speed;
        _speedButton.Content = "x" + speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        _speedButton.Foreground = speed == 1 ? Dim : Text;
        _mpv?.SetDouble("speed", speed);
    }

    void OpenSpeedMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedRight };
        foreach (var speed in new[] { 0.25, 0.5, 1, 1.25, 1.5, 2, 2.5 })
        {
            var value = speed;
            var item = new MenuItem { Header = (speed == _speed ? "✓  " : "     ") + "x" + speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) };
            item.Click += (_, _) => SetSpeed(value);
            menu.Items.Add(item);
        }
        menu.ShowAt(_speedButton);
    }

    static readonly double[] ZoomPresets = { 25, 50, 75, 100, 125, 150, 200 };
    double _videoPercent;          // 0 = fit
    double _panX, _panY;

    /// <summary>Video fit scale: displayed pixels per source pixel when fitting the window.</summary>
    double VideoFitPercent()
    {
        var mpv = _mpv;
        if (mpv == null || mpv.VideoWidth <= 0 || mpv.VideoHeight <= 0) return 100;
        double scaling = RenderScaling;
        double w = _stage.Bounds.Width * scaling, h = _stage.Bounds.Height * scaling;
        return Math.Min(w / mpv.VideoWidth, h / mpv.VideoHeight) * 100;
    }

    double CurrentZoomPercent() => _kind == MediaKind.Image
        ? (_imageView.IsFit ? _imageView.FitPercent : _imageView.ZoomPercent)
        : (_videoPercent <= 0 ? VideoFitPercent() : _videoPercent);

    /// <summary>Sets zoom in percent of source pixels (0 = fit window).</summary>
    void SetZoomPercent(double percent, Point? at = null)
    {
        if (_kind == MediaKind.Image)
        {
            if (at is { } point) _imageView.SetPercentAt(percent, point); else _imageView.SetPercent(percent);
            return;
        }
        SetVideoZoomPercent(percent);
    }

    void SetVideoZoomPercent(double percent)
    {
        _videoPercent = percent;
        double fit = VideoFitPercent();
        double zoom = percent <= 0 ? 0 : Math.Log2(percent / fit);
        if (Math.Abs(zoom) < 0.01) { zoom = 0; }
        if (zoom == 0) { _videoPercent = 0; _panX = _panY = 0; }
        _videoZoom = zoom;
        _mpv?.SetDouble("video-zoom", zoom);
        _mpv?.SetDouble("video-pan-x", _panX);
        _mpv?.SetDouble("video-pan-y", _panY);
        _zoomButton.Content = _videoPercent <= 0 ? "Vừa khung" : $"{_videoPercent:0}%";
        _zoomButton.Foreground = _videoPercent <= 0 ? Dim : Text;
    }

    void SetVideoZoom(double zoom) => SetVideoZoomPercent(zoom == 0 ? 0 : VideoFitPercent() * Math.Pow(2, zoom));

    /// <summary>Ctrl+wheel / Ctrl+plus/minus: next preset (fit sits among them by size).</summary>
    void StepZoom(int step, Point? at)
    {
        if (_kind == MediaKind.Audio || _current == null) return;
        double fit = _kind == MediaKind.Image ? _imageView.FitPercent : VideoFitPercent();
        var levels = ZoomPresets.Select(p => (percent: p, value: p)).ToList();
        levels.Add((0, fit));
        levels = levels.OrderBy(l => l.value).ThenBy(l => l.percent).ToList();
        double now = CurrentZoomPercent();
        var next = step > 0 ? levels.FirstOrDefault(l => l.value > now + 0.5) : levels.LastOrDefault(l => l.value < now - 0.5);
        if (next == default && step < 0 && levels.Count > 0 && levels[0].value < now - 0.5) next = levels[0];
        if (next == default) return;
        SetZoomPercent(next.percent, at);
    }

    void OpenZoomMenu(Control anchor)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedRight };
        bool fit = _kind == MediaKind.Image ? _imageView.IsFit : _videoPercent <= 0;
        double now = CurrentZoomPercent();
        void Add(string label, double percent, bool selected)
        {
            var item = new MenuItem { Header = (selected ? "✓  " : "     ") + label };
            item.Click += (_, _) => SetZoomPercent(percent);
            menu.Items.Add(item);
        }
        Add("Vừa khung", 0, fit);
        foreach (var preset in ZoomPresets) Add($"{preset:0}%", preset, !fit && Math.Abs(now - preset) < 0.5);
        menu.ShowAt(anchor);
    }

    /// <summary>Middle-drag on the video: move the zoomed picture (mpv pan is a fraction of the shown size).</summary>
    void PanVideo(int dx, int dy)
    {
        var mpv = _mpv;
        if (mpv == null || _videoZoom == 0 || mpv.VideoWidth <= 0) return;
        double shown = CurrentZoomPercent() / 100;
        _panX = Math.Clamp(_panX + dx / (mpv.VideoWidth * shown), -2, 2);
        _panY = Math.Clamp(_panY + dy / (mpv.VideoHeight * shown), -2, 2);
        mpv.SetDouble("video-pan-x", _panX);
        mpv.SetDouble("video-pan-y", _panY);
    }

    /// <summary>Test hook: where the title row, caption buttons and bottom bar land on screen.</summary>
    void LogGeometry()
    {
        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        Win32.GetWindowRect(hwnd, out var window);
        Win32.GetClientRect(hwnd, out var client);
        Win32.DwmGetWindowAttribute(hwnd, 5, out var caption, 16);
        string At(Control c) => c.IsVisible && c.Bounds.Height > 0
            ? $"{c.PointToScreen(new Point(0, 0))}..{c.PointToScreen(new Point(c.Bounds.Width, c.Bounds.Height))}" : "hidden";
        Log.Write($"geom: state={WindowState} dpi={Win32.GetDpiForWindow(hwnd)} offscreen={OffScreenMargin} decoration={WindowDecorationMargin} " +
                  $"window={window} client={client} caption={caption}");
        Log.Write($"geom: title={At(_titleRow)} more={At(_moreButton)} name={At(_fileName)} path={At(_filePath)} root={At(_root)}");
        Log.Write($"geom: controls={At(_controls)} image-row={At(_imageRow)} position={At(_position)} order={At(_orderLabel)} info={At(_imageInfo)} zoom={At(_imageZoomButton)} tool0={At(_toolButtons[0])}");
    }

    void Screenshot()
    {
        if (_mpv == null || _kind != MediaKind.Video || _current == null) return;
        try { Directory.CreateDirectory(_settings.ScreenshotFolder); }
        catch (Exception error) { Toast("Không tạo được thư mục lưu ảnh: " + error.Message); return; }
        var t = TimeSpan.FromSeconds(Math.Max(0, _mpv.Time));
        var name = $"{Path.GetFileNameWithoutExtension(_current)} {(int)t.TotalMinutes:00}m{t.Seconds:00}s{t.Milliseconds:000}";
        var target = Path.Combine(_settings.ScreenshotFolder, name + ".png");
        for (int i = 2; File.Exists(target); i++) target = Path.Combine(_settings.ScreenshotFolder, $"{name} ({i}).png");
        var saved = target;
        _mpv.CommandWithReply(ok => Dispatcher.UIThread.Post(() =>
            ToastLogged(ok ? "Đã lưu khung hình  " + saved : "Không chụp được khung hình")), "screenshot-to-file", target, "video");
    }

    void ToggleFullscreen()
    {
        bool full = WindowState != WindowState.FullScreen;
        if (full) _beforeFullscreen = WindowState;
        WindowState = full ? WindowState.FullScreen : _beforeFullscreen;
        _titleRow.IsVisible = !full;
        _root.RowDefinitions[0].Height = full ? new GridLength(0) : new GridLength(_titleHeight);
    }

    const double _titleHeight = 32;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // The window rect is final only after the state change is processed.
        if (change.Property == WindowStateProperty) Dispatcher.UIThread.Post(FitChrome, DispatcherPriority.Background);
    }

    /// <summary>
    /// Keeps the custom title row and bottom bar inside the visible area. A maximized window
    /// hangs its frame width (8 px at 100%) off every screen edge, which cut the top of the
    /// title row and the bottom of the control bar. Also sizes the title row to the system
    /// caption buttons so the "..." button and file name share their centre line.
    /// </summary>
    void FitChrome()
    {
        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (hwnd == IntPtr.Zero) return;
        double scale = RenderScaling;
        var margin = default(Thickness);
        if (WindowState == WindowState.Maximized && Screens.ScreenFromWindow(this) is { } screen && Win32.GetWindowRect(hwnd, out var window))
        {
            var work = screen.WorkingArea;
            margin = new Thickness(Math.Max(0, work.X - window.Left) / scale, Math.Max(0, work.Y - window.Top) / scale,
                                   Math.Max(0, window.Right - work.Right) / scale, Math.Max(0, window.Bottom - work.Bottom) / scale);
        }
        _root.Margin = margin;
        // The system caption buttons fill the title-bar height counted from the window top,
        // which sits off screen when maximized; extend it by that part so the visible buttons
        // span exactly the title row (same centre line as the "..." button and file name).
        double hint = _titleHeight + margin.Top;
        if (ExtendClientAreaTitleBarHeightHint != hint) ExtendClientAreaTitleBarHeightHint = hint;
        if (WindowState != WindowState.FullScreen) _root.RowDefinitions[0].Height = new GridLength(_titleHeight);
    }

    // =====================================================================
    // Edge bars (previous / next)
    // =====================================================================

    void RefreshEdges()
    {
        if (Neighbor(1) < 0 || WindowState == WindowState.Minimized || !_stage.IsVisible || Editing)
        {
            ShowEdges(false, false);
            return;
        }
        if (!Win32.GetCursorPos(out var cursor)) return;
        if (!Win32.CursorOverOwnWindow(cursor)) { ShowEdges(false, false); return; }
        var point = this.PointToClient(new PixelPoint(cursor.X, cursor.Y));
        var origin = _stage.TranslatePoint(new Point(0, 0), this) ?? default;
        var local = point - origin;
        var size = _stage.Bounds.Size;
        bool inside = local.Y >= 0 && local.Y <= size.Height && local.X >= 0 && local.X <= size.Width;
        const double zone = 84;
        ShowEdges(inside && local.X < zone, inside && local.X > size.Width - zone);
    }

    void ShowEdges(bool left, bool right)
    {
        double height = Math.Max(60, _stage.Bounds.Height - 16);
        foreach (var (popup, show) in new[] { (_leftEdge, left), (_rightEdge, right) })
        {
            if (popup.Child is Border bar && (double.IsNaN(bar.Height) || Math.Abs(bar.Height - height) > 0.5)) bar.Height = height;
            if (popup.IsOpen != show) popup.IsOpen = show;
        }
    }

    // =====================================================================
    // Keyboard, menu, files
    // =====================================================================

    void OnKey(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (Editing)
        {
            if (e.Key == Key.Escape) { _ = LeaveToolAsync(); e.Handled = true; }
            else if (e.Key is Key.Left or Key.Right or Key.Delete or Key.F2 or Key.PageUp or Key.PageDown) e.Handled = true;
            if (e.Handled || e.Source is TextBox) return;
        }
        bool media = _kind is MediaKind.Video or MediaKind.Audio && _mpv != null;
        switch (e.Key)
        {
            case Key.Space or Key.K when media: TogglePause(); break;
            case Key.Left when ctrl: Navigate(-1); break;
            case Key.Right when ctrl: Navigate(1); break;
            case Key.Left when media: _mpv!.Command("seek", "-5"); break;
            case Key.Right when media: _mpv!.Command("seek", "5"); break;
            case Key.Left or Key.PageUp: Navigate(-1); break;
            case Key.Right or Key.PageDown: Navigate(1); break;
            case Key.Up when media: SetVolume(_settings.Volume + 5); break;
            case Key.Down when media: SetVolume(_settings.Volume - 5); break;
            case Key.M when media: ToggleMute(); break;
            case Key.S when ctrl: Screenshot(); break;
            case Key.C when ctrl && e.KeyModifiers.HasFlag(KeyModifiers.Shift): CopyFile(); break;
            case Key.C when ctrl: if (_kind == MediaKind.Image) CopyPicture(); else CopyFile(); break;
            case Key.F11: ToggleFullscreen(); break;
            case Key.Escape when WindowState == WindowState.FullScreen: ToggleFullscreen(); break;
            case Key.F2: _ = RenameAsync(); break;
            case Key.Delete: Delete(); break;
            case Key.D0 when ctrl: SetZoomPercent(0); break;
            case Key.OemPlus or Key.Add when ctrl: StepZoom(1, null); break;
            case Key.OemMinus or Key.Subtract when ctrl: StepZoom(-1, null); break;
            default: return;
        }
        e.Handled = true;
    }

    void OpenMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        bool has = _current != null;
        MenuItem Item(string header, Action action, bool enabled = true, string? key = null)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, InputGesture = key == null ? null : KeyGesture.Parse(key) };
            item.Click += (_, _) => action();
            return item;
        }
        menu.Items.Add(Item("Mở thư mục chứa file", () => Win32.RevealInExplorer(_current!), has));
        menu.Items.Add(Item("Đổi tên", () => _ = RenameAsync(), has, "F2"));
        menu.Items.Add(Item("Sao chép đường dẫn", () => _ = Clipboard?.SetTextAsync(_current!), has));
        menu.Items.Add(Item("Xoá vào thùng rác", Delete, has, "Delete"));
        menu.Items.Add(new Separator());
        foreach (var (order, label) in new[] { (ListOrder.Newest, "Mới sửa trước"), (ListOrder.Explorer, "Theo cửa sổ Explorer"), (ListOrder.Name, "Tên A-Z") })
        {
            var value = order;
            menu.Items.Add(Item((_settings.Order == order ? "✓  " : "     ") + label, () => SetOrder(value)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Thư mục lưu ảnh chụp…", () => _ = PickScreenshotFolderAsync()));
        menu.Items.Add(Item("Đặt Peek làm app mặc định", MakeDefault));
        menu.Items.Add(Item("Kiểm tra cập nhật", () => _ = CheckUpdateAsync(true)));
        menu.Items.Add(Item($"Peek {Updater.Current.ToString(3)}", () => { }, false));
        menu.ShowAt(_moreButton);
    }

    void SetOrder(ListOrder order)
    {
        _settings.Order = order;
        _settings.Save();
        UpdatePosition();
        if (_current != null) LoadList(Path.GetDirectoryName(_current)!, _current);
    }

    async Task PickScreenshotFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Thư mục lưu ảnh chụp", AllowMultiple = false });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (path == null) return;
        _settings.ScreenshotFolder = path;
        _settings.Save();
        Toast("Ảnh chụp sẽ lưu vào " + path);
    }

    void MakeDefault()
    {
        Toast("Đang đặt Peek làm app mặc định…");
        _ = Task.Run(Shell.MakeDefault).ContinueWith(t => Dispatcher.UIThread.Post(() => Toast(t.IsCompletedSuccessfully ? t.Result : "Không đặt được app mặc định.")));
    }

    /// <summary>mpv keeps the playing file open; release it for rename/delete.</summary>
    double ReleaseMedia()
    {
        if (_mpv == null || _kind == MediaKind.Image) return 0;
        double at = _mpv.Time;
        _mediaTimer.Stop();
        _mpv.Stop();
        return at;
    }

    async Task RenameAsync()
    {
        var path = _current;
        if (path == null) return;
        var name = await RenameDialog.AskAsync(this, Path.GetFileName(path));
        if (name == null || name == Path.GetFileName(path)) return;
        var target = Path.Combine(Path.GetDirectoryName(path)!, name);
        double at = ReleaseMedia();
        await Task.Delay(_kind == MediaKind.Image ? 0 : 150);
        try
        {
            await Task.Run(() => File.Move(path, target));
        }
        catch (Exception error)
        {
            Toast("Không đổi tên được: " + error.Message);
            target = path;
        }
        if (_cache.Remove(path, out var image)) { _cache[target] = image; _cacheOrder.Remove(path); _cacheOrder.Add(target); }
        int i = _list.FindIndex(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) _list[i] = _list[i] with { Path = target };
        if (_current != path) return;
        Show(target);
        if (_kind != MediaKind.Image && at > 0) SeekWhenCurrent(target, at);
    }

    /// <summary>Restores a playback position shortly after reopening, only if that file is still shown.</summary>
    void SeekWhenCurrent(string path, double at) =>
        DispatcherTimer.RunOnce(() =>
        {
            if (string.Equals(_current, path, StringComparison.OrdinalIgnoreCase) && _kind != MediaKind.Image)
                _mpv?.Command("seek", at.ToString(System.Globalization.CultureInfo.InvariantCulture), "absolute");
        }, TimeSpan.FromMilliseconds(400));

    async void Delete()
    {
        var path = _current;
        if (path == null) return;
        bool recycle = Win32.HasRecycleBin(path);
        if (!recycle && !await RenameDialog.ConfirmAsync(this, "Xoá file",
                $"Ổ này không có thùng rác, nên \"{Path.GetFileName(path)}\" sẽ bị xoá vĩnh viễn, không khôi phục được.",
                "Xoá vĩnh viễn"))
            return;
        if (_current != path) return;
        bool media = _kind != MediaKind.Image;
        double at = ReleaseMedia();
        await Task.Delay(media ? 150 : 0);
        bool ok = await Task.Run(() => Win32.Recycle(path));
        if (!ok)
        {
            Toast("Không xoá được file.");
            // Put the file back on screen where it was.
            if (_current == path && media)
            {
                Show(path);
                if (at > 0) SeekWhenCurrent(path, at);
            }
            return;
        }
        _cache.Remove(path, out var image);
        _cacheOrder.Remove(path);
        int i = _list.FindIndex(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) _list.RemoveAt(i);
        Toast((recycle ? "Đã chuyển vào thùng rác: " : "Đã xoá vĩnh viễn: ") + Path.GetFileName(path));
        if (_current == path)
        {
            if (_list.Count == 0) { _current = null; _imageView.Show(null); _shown = null; _mediaTimer.Stop(); ShowEmpty(); }
            else
            {
                _index = Math.Min(Math.Max(i, 0), _list.Count - 1);
                Show(_list[_index].Path);
            }
        }
        else
        {
            // The user moved on meanwhile; keep the position pointing at what is shown.
            _index = _current == null ? -1 : _list.FindIndex(e => string.Equals(e.Path, _current, StringComparison.OrdinalIgnoreCase));
            UpdatePosition();
        }
        if (image != null && !ReferenceEquals(image, _shown)) image.Dispose();
    }

    void OnDrop(object? sender, DragEventArgs e)
    {
        var file = e.Data.GetFiles()?.FirstOrDefault()?.TryGetLocalPath();
        if (file != null) Open(file);
    }

    void ToastLogged(string text) { Log.Write(text); Toast(text); }

    void Toast(string text)
    {
        _toastText.Text = text;
        _toast.IsOpen = false;
        _toast.IsOpen = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // =====================================================================
    // Updates
    // =====================================================================

    async Task AutoUpdateAsync()
    {
        if ((DateTime.UtcNow - _settings.LastUpdateCheck).TotalHours < 12) return;
        await CheckUpdateAsync(false);
    }

    bool _checkingUpdate;

    async Task CheckUpdateAsync(bool manual)
    {
        if (_checkingUpdate) { if (manual) Toast("Đang kiểm tra cập nhật…"); return; }
        _checkingUpdate = true;
        if (manual) Toast("Đang kiểm tra cập nhật…");
        try
        {
            var release = await Updater.CheckAsync(CancellationToken.None);
            _settings.LastUpdateCheck = DateTime.UtcNow;
            _settings.Save();
            if (release == null) { if (manual) Toast($"Peek {Updater.Current.ToString(3)} là bản mới nhất."); return; }
            _ = await Updater.DownloadAsync(release, CancellationToken.None);
            _available = release;
            _updateButton.Content = $"Cập nhật {release.Version.ToString(3)}";
            _updateButton.IsVisible = true;
            if (manual) Toast($"Đã tải bản {release.Version.ToString(3)}. Bấm \"Cập nhật\" trên thanh tiêu đề để cài.");
        }
        catch (Exception error)
        {
            Log.Write("update check failed: " + error.Message);
            if (manual) Toast("Không kiểm tra được cập nhật: " + error.Message);
        }
        finally { _checkingUpdate = false; }
    }

    async void InstallUpdate()
    {
        if (_available == null) return;
        try
        {
            var setup = await Updater.DownloadAsync(_available, CancellationToken.None);
            SaveWindow();
            Updater.Install(setup);
            Close();
        }
        catch (Exception error)
        {
            Toast("Không cài được bản cập nhật: " + error.Message);
        }
    }

    void SaveWindow()
    {
        if (WindowState == WindowState.Normal) { _settings.Width = Width; _settings.Height = Height; }
        if (WindowState != WindowState.FullScreen) _settings.Maximized = WindowState == WindowState.Maximized;
        _settings.Save();
    }

    /// <summary>Automation hook (peek.exe --cmd name), used for testing without real input.</summary>
    public void RunCommand(string command)
    {
        switch (command)
        {
            case "screenshot": Screenshot(); break;
            case "pause": TogglePause(); break;
            case "next": Navigate(1); break;
            case "snap":
                // Layout check: renders Avalonia's own content (the mpv window is not included).
                var size = new PixelSize(Math.Max(1, (int)Bounds.Width), Math.Max(1, (int)Bounds.Height));
                using (var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(size))
                {
                    bitmap.Render(this);
                    bitmap.Save(Path.Combine(Path.GetTempPath(), "peek-snap.png"));
                }
                break;
            case "maximize": WindowState = WindowState.Maximized; break;
            case "restore": WindowState = WindowState.Normal; break;
            case "geom": LogGeometry(); break;
            case "order": Log.Write($"order: {_orderLabel.Text} index={_index} first: " + string.Join(" | ", _list.Take(6).Select(e => Path.GetFileName(e.Path)))); break;
            case "edges": _edgeTimer.Stop(); ShowEdges(true, true); break;
            case "menu": OpenMenu(); break;
            case "copy-image": CopyPicture(); break;
            case "copy-file": CopyFile(); break;
            case "context": ShowContextMenu(_stage, new Point(200, 200)); break;
            case "tool-crop": StartTool(Tool.Crop); break;
            case "tool-erase": StartTool(Tool.Erase); break;
            case "zoom-200": SetZoomPercent(200); break;
            case "ai-test": _ = AiSelfTestAsync(); break;
            case "speed": OpenSpeedMenu(); break;
            case "prev": Navigate(-1); break;
            case "state":
                if (_mpv != null && _kind != MediaKind.Image)
                    Log.Write("mpv: " + string.Join(" ", new[] { "frame-drop-count", "decoder-frame-drop-count", "vo-delayed-frame-count",
                        "paused-for-cache", "demuxer-cache-duration", "cache-speed", "hwdec-current", "estimated-vf-fps" }
                        .Select(n => n + "=" + (_mpv.GetString(n) ?? "-"))));
                Log.Write($"state: file={_current} kind={_kind} index={_index}/{_list.Count} time={_mpv?.Time:0.00} duration={_mpv?.Duration:0.00} paused={_mpv?.Paused} ended={_mpv?.Ended}");
                break;
        }
    }

    /// <summary>Clicking the video gives the mpv child window focus; keys belong to Peek.</summary>
    void ReclaimKeyboard()
    {
        Activate();
        if (TryGetPlatformHandle()?.Handle is { } handle) Win32.SetFocus(handle);
        Focus();
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = _settings.Maximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _mpv?.Dispose();
    }
}
