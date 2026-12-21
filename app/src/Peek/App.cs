using System.IO.Pipes;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Peek;

public sealed class App : Application
{
    public static string? InitialPath;
    public static string? PipeName;
    public static IntPtr InitialLauncher;

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) => { Log.Write("ui: " + e.Exception); e.Handled = true; };
            var window = new MainWindow();
            desktop.MainWindow = window;
            window.Show();
            if (InitialPath != null) window.Open(InitialPath, InitialLauncher);
            if (PipeName != null) Listen(PipeName, window);
        }
        base.OnFrameworkInitializationCompleted();
    }

    static void Listen(string name, MainWindow window)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1);
                    pipe.WaitForConnection();
                    using var reader = new StreamReader(pipe);
                    // A client that never finishes its line must not block later launches.
                    using var timeout = new CancellationTokenSource(2000);
                    string? path;
                    try { path = reader.ReadLineAsync(timeout.Token).AsTask().GetAwaiter().GetResult(); }
                    catch (OperationCanceledException) { continue; }
                    if (path != null && path.Length > 32767) continue;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (path != null && path.StartsWith("cmd:")) { window.RunCommand(path[4..]); return; }
                        var parts = (path ?? "").Split('	');
                        var launcher = parts.Length > 1 && long.TryParse(parts[1], out var h) ? new IntPtr(h) : IntPtr.Zero;
                        if (!string.IsNullOrWhiteSpace(parts[0])) window.Open(parts[0], launcher);
                        window.BringToFront();
                    });
                }
                catch (IOException) { Thread.Sleep(200); }
            }
        }) { IsBackground = true, Name = "peek-launch" };
        thread.Start();
    }
}
