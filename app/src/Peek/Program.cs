using System.IO.Pipes;
using Avalonia;

namespace Peek;

static class Program
{
    // PEEK_INSTANCE gives test runs their own instance, so they never reach the user's window.
    static readonly string PipeName = "peek-2-" + Environment.UserName + Environment.GetEnvironmentVariable("PEEK_INSTANCE");

    [STAThread]
    public static int Main(string[] args)
    {
        // Installer hooks: no window.
        if (args.Length > 0 && args[0] == "--register") { Shell.Register(Environment.ProcessPath!); return 0; }
        if (args.Length > 0 && args[0] == "--unregister") { Shell.Unregister(); return 0; }

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("crash: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write("task: " + e.Exception); e.SetObserved(); };
        if (args.Length > 1 && args[0] == "--cmd") return Forward("cmd:" + args[1]) ? 0 : 1;

        // The Explorer window the file was opened from: Peek follows its order.
        var launcher = ExplorerWindow();

        var path = args.Where(a => a != "--" && !a.StartsWith("--")).LastOrDefault();
        if (path != null)
        {
            try { path = Path.GetFullPath(path); } catch { path = null; }
        }

        // One Peek window: a second launch hands its file to the running one and exits.
        using var mutex = new Mutex(true, "Local\\" + PipeName, out bool first);
        if (!first)
        {
            // The first instance may still be starting its pipe; retry briefly.
            for (int attempt = 0; attempt < 4; attempt++)
                if (Forward((path ?? "") + "	" + launcher.ToInt64())) return 0;
        }

        App.InitialPath = path;
        App.InitialLauncher = launcher;
        App.PipeName = first ? PipeName : null;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    static IntPtr ExplorerWindow()
    {
        var window = Win32.GetForegroundWindow();
        var name = new System.Text.StringBuilder(64);
        Win32.GetClassNameW(window, name, name.Capacity);
        return name.ToString() is "CabinetWClass" or "ExploreWClass" ? window : IntPtr.Zero;
    }

    static bool Forward(string path)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            pipe.Connect(1500);
            using var writer = new StreamWriter(pipe);
            writer.WriteLine(path);
            writer.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions { RenderingMode = new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software } })
            .LogToTrace();
}
