using System.Diagnostics;
using Microsoft.Win32;

namespace Peek;

/// <summary>Per-user Shell registration (Default apps, Open with) and one-click
/// "make Peek the default" via the bundled PS-SFTA script. Same ProgIDs
/// (Peek.&lt;ext&gt;) as Peek 0.1.x so existing defaults keep working.</summary>
public static class Shell
{
    const string AppName = "Peek";
    const string Capabilities = @"Software\Peek\Capabilities";
    const string Application = @"Software\Classes\Applications\peek.exe";

    static IEnumerable<(string Kind, string[] Types, string Icon)> Groups(string dir) => new[]
    {
        ("image", Media.ImageTypes, Path.Combine(dir, "image.ico")),
        ("video", Media.VideoTypes, Path.Combine(dir, "video.ico")),
        ("audio", Media.AudioTypes, Path.Combine(dir, "audio.ico")),
    };

    static void Set(string key, string? name, string value)
    {
        using var k = Registry.CurrentUser.CreateSubKey(key, true);
        k.SetValue(name ?? "", value, RegistryValueKind.String);
    }

    public static void Register(string exe)
    {
        var dir = Path.GetDirectoryName(exe)!;
        var open = $"\"{exe}\" \"%1\"";
        var icon = $"\"{exe}\",0";
        Set(Capabilities, "ApplicationName", AppName);
        Set(Capabilities, "ApplicationDescription", "Fast photo and video viewer");
        Set(Capabilities, "ApplicationIcon", icon);
        Set(@"Software\RegisteredApplications", AppName, Capabilities);
        Set(Application, "FriendlyAppName", AppName);
        Set(Application + @"\shell\open\command", null, open);
        foreach (var (kind, types, iconFile) in Groups(dir))
        {
            foreach (var type in types)
            {
                var progId = "Peek." + type;
                var cls = @"Software\Classes\" + progId;
                Set(cls, null, $"{type.ToUpperInvariant()} {kind}");
                Set(cls + @"\DefaultIcon", null, $"\"{iconFile}\"");
                Set(cls + @"\Application", "ApplicationName", AppName);
                Set(cls + @"\Application", "ApplicationIcon", icon);
                Set(cls + @"\shell", null, "open");
                Set(cls + @"\shell\open\command", null, open);
                // Peek 0.1.x added an "Open in new Peek window" verb; 2.0 has one window per file.
                Registry.CurrentUser.DeleteSubKeyTree(cls + @"\shell\peek.newwindow", false);
                Set(@"Software\Classes\." + type + @"\OpenWithProgids", progId, "");
                Set(Application + @"\SupportedTypes", "." + type, "");
                Set(Capabilities + @"\FileAssociations", "." + type, progId);
            }
        }
        Notify();
    }

    public static void Unregister()
    {
        foreach (var type in Media.ImageTypes.Concat(Media.VideoTypes).Concat(Media.AudioTypes))
        {
            var progId = "Peek." + type;
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + progId, false);
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\." + type + @"\OpenWithProgids", true);
            key?.DeleteValue(progId, false);
        }
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true)) key?.DeleteValue(AppName, false);
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Peek", false);
        Registry.CurrentUser.DeleteSubKeyTree(Application, false);
        Notify();
    }

    static void Notify() => Win32.SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

    /// <summary>Blocking; run on a worker. Returns a user-facing message.</summary>
    public static string MakeDefault()
    {
        var exe = Environment.ProcessPath!;
        Register(exe);
        var script = Path.Combine(Path.GetDirectoryName(exe)!, "peek-defaults.ps1");
        if (!File.Exists(script)) return OpenSettings("thiếu peek-defaults.ps1");
        var types = string.Join(",", Media.ImageTypes.Concat(Media.VideoTypes).Concat(Media.AudioTypes));
        var info = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-Extensions", types })
            info.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(info)!;
            var read = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(60000))
            {
                try { process.Kill(true); } catch { }
                return OpenSettings("PowerShell không phản hồi");
            }
            var output = read.Wait(5000) ? read.Result : "";
            var line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("ok=")) ?? "";
            var count = int.TryParse(line.Split(' ')[0].Replace("ok=", ""), out var n) ? n : 0;
            Notify();
            if (count == 0) return OpenSettings(output.Trim().Split('\n').LastOrDefault() ?? "không rõ lỗi");
            var failed = line.Contains("failed=") ? line[(line.IndexOf("failed=") + 7)..].Trim() : "";
            return failed.Length > 0
                ? $"Peek là app mặc định cho {count} loại file. Windows giữ app cũ cho: {failed}"
                : $"Peek là app mặc định cho {count} loại file.";
        }
        catch (Exception error)
        {
            return OpenSettings(error.Message);
        }
    }

    static string OpenSettings(string reason)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=Peek") { UseShellExecute = true });
        }
        catch { }
        return "Không đặt tự động được (" + reason + "), đã mở trang Ứng dụng mặc định của Windows.";
    }
}
