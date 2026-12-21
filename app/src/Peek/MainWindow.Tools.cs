using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;

namespace Peek;

/// <summary>Image tools: crop, resize, erase objects (MI-GAN), remove background (BiRefNet).
/// Each tool works on a copy and saves a new file beside the original.</summary>
public sealed partial class MainWindow
{
    const string IconCrop = "M7 3v14h14M3 7h14v14";
    const string IconResize = "M4 6a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z M9 15l6-6M11 9h4v4";
    const string IconErase = "M14 4l6 6-9 9H6l-3-3z M9 9l6 6M11 19h9";
    const string IconCut = "M12 3a5 5 0 0 1 5 5c0 3-2 4-2 6H9c0-2-2-3-2-6a5 5 0 0 1 5-5z M4 21h16";

    enum Tool { None, Crop, Resize, Erase, Background }

    Tool _tool;
    int _toolGeneration;   // bumps on every start/end; late async results check it
    EditOverlay? _overlay;
    readonly Popup _modeBar = new();
    readonly StackPanel _modeContent = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _toolStatus = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brush.Parse("#a3a3a3"), FontSize = 12 };
    SKBitmap? _editBitmap;          // current working copy (upright BGRA)
    SKBitmap? _editUndo;            // one step back for erase
    LoadedImage? _editShown;        // what the view shows while editing
    string? _editPath;
    bool _editDirty;
    CancellationTokenSource? _toolCancel;
    readonly Button[] _toolButtons = new Button[4];

    void BuildTools(StackPanel right)
    {
        _overlay = new EditOverlay(_imageView);
        _overlay.WheelZoom += (step, at) => StepZoom(step, at);
        _overlay.Changed += () => _imageView.InvalidateVisual();
        _stage.Children.Insert(_stage.Children.IndexOf(_imageView) + 1, _overlay);
        _imageView.ZoomChanged += () => _overlay.InvalidateVisual();

        var items = new (Tool tool, string icon, string label, string tip)[]
        {
            (Tool.Crop, IconCrop, "Cắt", "Cắt ảnh (lưu bản mới)"),
            (Tool.Resize, IconResize, "Kích thước", "Đổi kích thước (lưu bản mới)"),
            (Tool.Erase, IconErase, "Xoá vật thể", "Tô lên vật cần xoá, AI lấp lại nền"),
            (Tool.Background, IconCut, "Tách nền", "AI tách nền, lưu PNG nền trong suốt"),
        };
        for (int i = 0; i < items.Length; i++)
        {
            var (tool, icon, label, tip) = items[i];
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(MakeIcon(icon, false, 16, Dim));
            content.Children.Add(new TextBlock { Text = label, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center });
            var button = FlatButton(content, tip);
            button.Click += (_, _) => StartTool(tool);
            right.Children.Add(button);
            _toolButtons[i] = button;
        }
        right.Children.Add(new Border { Width = 1, Height = 18, Background = Brush.Parse("#2a2a2a"), Margin = new Thickness(6, 0) });

        _modeBar.Child = new Border
        {
            Background = Brush.Parse("#1c1c1c"),
            BorderBrush = Brush.Parse("#303030"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 6),
            Child = _modeContent,
        };
        _modeBar.PlacementTarget = _stage;
        _modeBar.Placement = PlacementMode.AnchorAndGravity;
        _modeBar.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.Top;
        _modeBar.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.Bottom;
        _modeBar.VerticalOffset = 12;
        _modeBar.IsLightDismissEnabled = false;
        _modeBar.ShouldUseOverlayLayer = false;
        _root.Children.Add(_modeBar);
    }

    bool Editing => _tool != Tool.None;

    Button ModeButton(string text, Action click, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(12, 5),
            CornerRadius = new CornerRadius(8),
            Focusable = false,
            Background = primary ? Brush.Parse("#f1f1f1") : Brush.Parse("#2a2a2a"),
            Foreground = primary ? Brush.Parse("#111111") : Text,
            FontWeight = primary ? FontWeight.SemiBold : FontWeight.Normal,
        };
        button.Click += (_, _) => click();
        return button;
    }

    static TextBlock ModeLabel(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush.Parse("#a3a3a3"), Margin = new Thickness(2, 0, 6, 0) };

    async void StartTool(Tool tool)
    {
        if (_kind != MediaKind.Image || _shown == null || _current == null) return;
        // The picture on screen must be the current file (not the previous one still showing while loading).
        if (!string.Equals(_shownPath, _current, StringComparison.OrdinalIgnoreCase)) { Toast("Ảnh đang tải, thử lại sau giây lát."); return; }
        if (Editing && !await LeaveToolAsync()) return;
        int generation = ++_toolGeneration;
        _tool = tool;
        _editPath = _current;
        _editDirty = false;
        ShowEdges(false, false);
        var shown = _shown;
        _toolStatus.Text = "";
        _modeContent.Children.Clear();
        _modeContent.Children.Add(ModeLabel("Đang chuẩn bị…"));
        _modeBar.IsOpen = true;
        SKBitmap baked;
        try
        {
            baked = await Task.Run(() => ImageEdit.Bake(shown));
        }
        catch (Exception error)
        {
            if (generation != _toolGeneration) return;
            Toast("Không chỉnh được ảnh này: " + error.Message);
            EndTool();
            return;
        }
        if (generation != _toolGeneration || _current != _editPath) { baked.Dispose(); return; }
        _editBitmap = baked;
        ShowEdit(_editBitmap);
        switch (tool)
        {
            case Tool.Crop: BuildCropBar(); break;
            case Tool.Resize: BuildResizeBar(); break;
            case Tool.Erase: BuildEraseBar(); break;
            case Tool.Background: BuildBackgroundBar(); RunBackground(); break;
        }
    }

    void ShowEdit(SKBitmap bitmap)
    {
        var old = _editShown;
        _editShown = new LoadedImage(ImageEdit.ToAvalonia(bitmap), 1, bitmap.Width, bitmap.Height, "");
        _imageView.Show(_editShown);
        old?.Dispose();
        _imageInfo.Text = $"{bitmap.Width} × {bitmap.Height}";
    }

    void EndTool()
    {
        _toolGeneration++;
        _toolCancel?.Cancel();
        _tool = Tool.None;
        _modeBar.IsOpen = false;
        _overlay?.Stop();
        _imageView.Checkerboard = false;
        _editBitmap?.Dispose(); _editBitmap = null;
        _editUndo?.Dispose(); _editUndo = null;
        var temp = _editShown;
        _editShown = null;
        if (_shown != null && _current != null && Media.KindOf(_current) == MediaKind.Image) Display(_shown);
        else _imageView.Show(null);
        temp?.Dispose();
    }

    /// <summary>Esc / navigation while editing: confirm only when there is unsaved AI work.</summary>
    async Task<bool> LeaveToolAsync()
    {
        if (!Editing) return true;
        if (_editDirty && !await RenameDialog.ConfirmAsync(this, "Bỏ chỉnh sửa", "Kết quả chưa được lưu. Bỏ đi?", "Bỏ"))
            return false;
        EndTool();
        return true;
    }

    async void SaveEdit(Func<SKBitmap, SKBitmap> make, string suffix)
    {
        var path = _editPath;
        if (path == null || _editBitmap == null) return;
        int generation = _toolGeneration;
        // The save works on its own copy, so leaving the tool meanwhile cannot free its pixels.
        var bitmap = _editBitmap.Copy();
        _modeContent.IsEnabled = false;
        try
        {
            var saved = await Task.Run(() =>
            {
                using (bitmap)
                {
                    var result = make(bitmap);
                    try { return ImageEdit.SaveBeside(path, result, suffix); }
                    finally { if (!ReferenceEquals(result, bitmap)) result.Dispose(); }
                }
            });
            if (generation != _toolGeneration) { Toast("Đã lưu " + Path.GetFileName(saved)); return; }
            EndTool();
            Toast("Đã lưu " + Path.GetFileName(saved));
            Open(saved, _launcher);
        }
        catch (Exception error)
        {
            Log.Write("save edit failed: " + error);
            Toast("Không lưu được: " + error.Message);
        }
        finally { _modeContent.IsEnabled = true; }
    }

    // ---------------- crop ----------------

    void BuildCropBar()
    {
        _overlay!.Start(EditMode.Crop, _editBitmap!.Width, _editBitmap.Height);
        _modeContent.Children.Clear();
        _modeContent.Children.Add(ModeLabel("Cắt"));
        foreach (var (label, ratio) in new[] { ("Tự do", 0.0), ("1:1", 1.0), ("4:3", 4 / 3.0), ("3:4", 3 / 4.0), ("16:9", 16 / 9.0), ("9:16", 9 / 16.0) })
        {
            var value = ratio;
            _modeContent.Children.Add(ModeButton(label, () => _overlay.SetRatio(value)));
        }
        _modeContent.Children.Add(ModeButton("Huỷ", EndTool));
        _modeContent.Children.Add(ModeButton("Lưu bản mới", () =>
        {
            var r = _overlay.CropRect;
            var rect = new SKRectI((int)Math.Round(r.Left), (int)Math.Round(r.Top), (int)Math.Round(r.Right), (int)Math.Round(r.Bottom));
            SaveEdit(b => ImageEdit.Crop(b, rect), "cắt");
        }, true));
    }

    // ---------------- resize ----------------

    void BuildResizeBar()
    {
        int w0 = _editBitmap!.Width, h0 = _editBitmap.Height;
        var width = new TextBox { Text = w0.ToString(), Width = 76, VerticalContentAlignment = VerticalAlignment.Center };
        var height = new TextBox { Text = h0.ToString(), Width = 76, VerticalContentAlignment = VerticalAlignment.Center };
        bool syncing = false;
        width.TextChanged += (_, _) =>
        {
            if (syncing || !int.TryParse(width.Text, out var w) || w <= 0) return;
            syncing = true; height.Text = Math.Max(1, (int)Math.Round(w * (double)h0 / w0)).ToString(); syncing = false;
        };
        height.TextChanged += (_, _) =>
        {
            if (syncing || !int.TryParse(height.Text, out var h) || h <= 0) return;
            syncing = true; width.Text = Math.Max(1, (int)Math.Round(h * (double)w0 / h0)).ToString(); syncing = false;
        };
        _modeContent.Children.Clear();
        _modeContent.Children.Add(ModeLabel("Kích thước"));
        _modeContent.Children.Add(width);
        _modeContent.Children.Add(ModeLabel("×"));
        _modeContent.Children.Add(height);
        foreach (var percent in new[] { 25, 50, 75 })
        {
            var p = percent;
            _modeContent.Children.Add(ModeButton($"{p}%", () => width.Text = Math.Max(1, w0 * p / 100).ToString()));
        }
        _modeContent.Children.Add(ModeButton("Huỷ", EndTool));
        _modeContent.Children.Add(ModeButton("Lưu bản mới", () =>
        {
            if (!int.TryParse(width.Text, out var w) || !int.TryParse(height.Text, out var h) || w < 1 || h < 1 || w > 20000 || h > 20000)
            {
                Toast("Kích thước không hợp lệ (1 - 20000 px).");
                return;
            }
            SaveEdit(b => ImageEdit.Resize(b, w, h), $"{w}x{h}");
        }, true));
    }

    // ---------------- erase objects ----------------

    void BuildEraseBar()
    {
        _overlay!.Start(EditMode.Brush, _editBitmap!.Width, _editBitmap.Height);
        var brush = new MiniSlider { Value = 0.25, Width = 90 };
        brush.Changed += v => { _overlay.BrushScreenRadius = 4 + v * 120; };
        _overlay.BrushScreenRadius = 4 + 0.25 * 120;
        _modeContent.Children.Clear();
        _modeContent.Children.Add(ModeLabel("Xoá vật thể · tô lên vật cần xoá"));
        _modeContent.Children.Add(ModeLabel("Cọ"));
        _modeContent.Children.Add(brush);
        _modeContent.Children.Add(_toolStatus);
        _modeContent.Children.Add(ModeButton("Hoàn tác", UndoErase));
        _modeContent.Children.Add(ModeButton("Xoá vùng tô", RunErase));
        _modeContent.Children.Add(ModeButton("Huỷ", () => _ = LeaveToolAsync()));
        _modeContent.Children.Add(ModeButton("Lưu bản mới", () =>
        {
            if (!_editDirty) { Toast("Chưa xoá gì. Tô lên vật cần xoá rồi bấm \"Xoá vùng tô\"."); return; }
            SaveEdit(b => b, "đã xoá vật thể");
        }, true));
        _toolStatus.Text = "";
    }

    void UndoErase()
    {
        if (_editUndo == null) return;
        _editBitmap?.Dispose();
        _editBitmap = _editUndo;
        _editUndo = null;
        ShowEdit(_editBitmap);
        _overlay?.ClearMask();
    }

    async void RunErase()
    {
        if (_overlay?.Mask is not { } mask || !_overlay.HasMask || _editBitmap == null) { Toast("Tô lên vật cần xoá trước."); return; }
        var cancel = _toolCancel = new CancellationTokenSource();
        int generation = _toolGeneration;
        var source = _editBitmap.Copy();   // the AI task owns this copy
        var area = (byte[])mask.Clone();
        _modeContent.IsEnabled = false;
        try
        {
            var model = await AiTools.EnsureAsync(AiTools.Inpaint, p => Dispatcher.UIThread.Post(() => _toolStatus.Text = $"Tải mô hình lần đầu {p:P0}"), cancel.Token);
            _toolStatus.Text = "Đang xoá…";
            var started = DateTime.UtcNow;
            SKBitmap result;
            try { result = await Task.Run(() => AiTools.RemoveObjects(model, source, area)); }
            finally { source.Dispose(); }
            if (generation != _toolGeneration || _editBitmap == null) { result.Dispose(); return; }
            _editUndo?.Dispose();
            _editUndo = _editBitmap;
            _editBitmap = result;
            _editDirty = true;
            ShowEdit(result);
            _overlay.ClearMask();
            _toolStatus.Text = $"Xong ({(DateTime.UtcNow - started).TotalSeconds:0.0} giây)";
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Write("erase failed: " + error);
            if (generation == _toolGeneration) _toolStatus.Text = "";
            Toast("Không xoá được: " + error.Message);
        }
        finally { _modeContent.IsEnabled = true; }
    }

    // ---------------- remove background ----------------

    void BuildBackgroundBar()
    {
        _modeContent.Children.Clear();
        _modeContent.Children.Add(ModeLabel("Tách nền"));
        _modeContent.Children.Add(_toolStatus);
        _modeContent.Children.Add(ModeButton("Huỷ", () => _ = LeaveToolAsync()));
        _modeContent.Children.Add(ModeButton("Lưu PNG", () =>
        {
            if (!_editDirty) return;
            SaveEdit(b => b, "tách nền");
        }, true));
    }

    async void RunBackground()
    {
        var cancel = _toolCancel = new CancellationTokenSource();
        int generation = _toolGeneration;
        if (_editBitmap == null) return;
        var source = _editBitmap.Copy();   // the AI task owns this copy
        _toolStatus.Text = "Đang tách nền…";
        try
        {
            var model = await AiTools.EnsureAsync(AiTools.Matting, p => Dispatcher.UIThread.Post(() => _toolStatus.Text = $"Tải mô hình lần đầu {p:P0}"), cancel.Token);
            _toolStatus.Text = "Đang tách nền…";
            var started = DateTime.UtcNow;
            SKBitmap result;
            try { result = await Task.Run(() => AiTools.RemoveBackground(model, source)); }
            finally { source.Dispose(); }
            if (generation != _toolGeneration || _editBitmap == null) { result.Dispose(); return; }
            _editBitmap.Dispose();
            _editBitmap = result;
            _editDirty = true;
            _imageView.Checkerboard = true;
            ShowEdit(result);
            _toolStatus.Text = $"Xong ({(DateTime.UtcNow - started).TotalSeconds:0.0} giây)";
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Log.Write("background failed: " + error);
            if (generation == _toolGeneration) _toolStatus.Text = "";
            Toast("Không tách nền được: " + error.Message);
        }
    }

    /// <summary>Automation: runs both AI tools and crop/resize on the shown image into %TEMP%.</summary>
    async Task AiSelfTestAsync()
    {
        if (_shown == null) { Log.Write("ai-test: no image"); return; }
        var shown = _shown;
        var temp = Path.Combine(Path.GetTempPath(), "peek-ai-test.png");
        try
        {
            await Task.Run(async () =>
            {
                using var bitmap = ImageEdit.Bake(shown);
                int w = bitmap.Width, h = bitmap.Height;
                var area = new byte[w * h];
                for (int y = h / 10; y < h * 9 / 10; y++)
                    for (int x = w / 40; x < w / 15; x++) area[y * w + x] = 255;
                var t = DateTime.UtcNow;
                var inpaint = await AiTools.EnsureAsync(AiTools.Inpaint, null, CancellationToken.None);
                using (var erased = AiTools.RemoveObjects(inpaint, bitmap, area))
                    Log.Write("ai-test: erase " + (DateTime.UtcNow - t).TotalSeconds.ToString("0.00") + " s -> " + ImageEdit.SaveBeside(temp, erased, "erase"));
                t = DateTime.UtcNow;
                var matting = await AiTools.EnsureAsync(AiTools.Matting, null, CancellationToken.None);
                using (var cut = AiTools.RemoveBackground(matting, bitmap))
                    Log.Write("ai-test: background " + (DateTime.UtcNow - t).TotalSeconds.ToString("0.00") + " s -> " + ImageEdit.SaveBeside(temp, cut, "bg"));
                using (var part = ImageEdit.Crop(bitmap, new SKRectI(10, 10, w / 2, h / 2)))
                    Log.Write("ai-test: crop -> " + ImageEdit.SaveBeside(temp, part, "crop"));
                using (var small = ImageEdit.Resize(bitmap, w / 2, h / 2))
                    Log.Write("ai-test: resize -> " + ImageEdit.SaveBeside(temp, small, "resize"));
            });
        }
        catch (Exception error) { Log.Write("ai-test failed: " + error); }
    }
}
