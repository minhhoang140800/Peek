using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Peek;

static class RenameDialog
{
    /// <summary>Yes/No question; true only when the user confirms.</summary>
    public static async Task<bool> ConfirmAsync(Window owner, string title, string text, string yes)
    {
        var ok = new Button { Content = yes, Padding = new Thickness(16, 6) };
        var cancel = new Button { Content = "Huỷ", IsDefault = true, IsCancel = true, Padding = new Thickness(16, 6) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 14, MaxWidth = 460 };
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = title,
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Brush.Parse("#1c1c1c"),
        };
        bool result = false;
        ok.Click += (_, _) => { result = true; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(owner);
        return result;
    }

    public static async Task<string?> AskAsync(Window owner, string current)
    {
        var box = new TextBox { Text = current, MinWidth = 380 };
        var ok = new Button { Content = "Đổi tên", IsDefault = true, Padding = new Thickness(16, 6) };
        var cancel = new Button { Content = "Huỷ", IsCancel = true, Padding = new Thickness(16, 6) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = "Tên mới", Foreground = Brush.Parse("#a3a3a3") });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = "Đổi tên",
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Brush.Parse("#1c1c1c"),
        };
        string? result = null;
        ok.Click += (_, _) => { result = box.Text?.Trim(); dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) =>
        {
            box.Focus();
            // Select the name without its extension, like Explorer.
            var dot = current.LastIndexOf('.');
            box.SelectionStart = 0;
            box.SelectionEnd = dot > 0 ? dot : current.Length;
        };
        await dialog.ShowDialog(owner);
        if (string.IsNullOrWhiteSpace(result) || result.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        return result;
    }
}
