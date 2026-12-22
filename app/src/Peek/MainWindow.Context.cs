using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;

namespace Peek;

/// <summary>Right-click menu on the picture or video with the everyday file actions.</summary>
public sealed partial class MainWindow
{
    void BuildContextMenu()
    {
        _imageView.ContextRequested += (_, e) =>
        {
            if (Editing || _current == null) return;
            e.Handled = true;
            ShowContextMenu(_imageView, null);
        };
        _videoHost.RightClicked += (x, y) =>
        {
            // The video is a native window: place the menu at the click, in stage coordinates.
            double scale = RenderScaling;
            Dispatcher.UIThread.Post(() => ShowContextMenu(_stage, new Point(x / scale, y / scale)));
        };
    }

    void ShowContextMenu(Control target, Point? at)
    {
        if (_current == null) return;
        var menu = new MenuFlyout();
        if (at is { } point)
        {
            menu.Placement = PlacementMode.AnchorAndGravity;
            menu.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft;
            menu.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight;
            menu.HorizontalOffset = point.X;
            menu.VerticalOffset = point.Y;
        }
        else menu.Placement = PlacementMode.Pointer;
        bool image = _kind == MediaKind.Image;
        MenuItem Item(string header, Action action, string? key = null, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, InputGesture = key == null ? null : KeyGesture.Parse(key) };
            item.Click += (_, _) => action();
            return item;
        }
        if (image) menu.Items.Add(Item("Sao chép ảnh", CopyPicture, "Ctrl+C"));
        else menu.Items.Add(Item("Chụp khung hình", Screenshot, "Ctrl+S", _kind == MediaKind.Video));
        menu.Items.Add(Item("Sao chép file", CopyFile, "Ctrl+Shift+C"));
        menu.Items.Add(Item("Sao chép đường dẫn", () => { _ = Clipboard?.SetTextAsync(_current!); Toast("Đã chép đường dẫn"); }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Mở thư mục chứa file", () => Win32.RevealInExplorer(_current!)));
        menu.Items.Add(Item("Mở bằng app khác…", OpenWith));
        menu.Items.Add(Item("Đổi tên", () => _ = RenameAsync(), "F2"));
        menu.Items.Add(Item("Xoá", Delete, "Delete"));
        if (image)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Cắt", () => StartTool(Tool.Crop)));
            menu.Items.Add(Item("Đổi kích thước", () => StartTool(Tool.Resize)));
            menu.Items.Add(Item("Xoá vật thể", () => StartTool(Tool.Erase)));
            menu.Items.Add(Item("Tách nền", () => StartTool(Tool.Background)));
        }
        menu.ShowAt(target, at == null);
    }

    IntPtr OwnerHandle => TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;

    /// <summary>Copies the picture on screen (pastes into Photoshop, Telegram, Paint, Office…).</summary>
    async void CopyPicture()
    {
        if (_kind != MediaKind.Image || _shown == null) return;
        var shown = _editShown ?? _shown;
        try
        {
            using var bitmap = await Task.Run(() => ImageEdit.Bake(shown));
            ClipboardWin.CopyImage(OwnerHandle, bitmap);
            Toast("Đã chép ảnh");
        }
        catch (Exception error) { Toast("Không chép được ảnh: " + error.Message); }
    }

    void CopyFile()
    {
        if (_current == null) return;
        try
        {
            ClipboardWin.CopyFiles(OwnerHandle, new[] { _current });
            Toast("Đã chép file, dán (Ctrl+V) trong thư mục để sao chép");
        }
        catch (Exception error) { Toast("Không chép được file: " + error.Message); }
    }

    /// <summary>Windows' own "Open with" dialog for the current file.</summary>
    void OpenWith()
    {
        if (_current == null) return;
        try
        {
            var info = new System.Diagnostics.ProcessStartInfo("rundll32.exe") { UseShellExecute = false };
            info.ArgumentList.Add("shell32.dll,OpenAs_RunDLL");
            info.ArgumentList.Add(_current);
            System.Diagnostics.Process.Start(info);
        }
        catch (Exception error) { Toast("Không mở được: " + error.Message); }
    }
}
