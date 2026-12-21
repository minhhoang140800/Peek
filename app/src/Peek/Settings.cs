namespace Peek;

/// <summary>Tiny key=value settings file in %APPDATA%\Peek\settings.txt.</summary>
public sealed class Settings
{
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Peek");
    static string FilePath => Path.Combine(Folder, "settings.txt");

    public double Volume = 60;
    public bool Muted;
    public ListOrder Order = ListOrder.Newest;
    public string ScreenshotFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Peek");
    public double Width = 1180, Height = 760;
    public bool Maximized;
    public DateTime LastUpdateCheck;

    public static Settings Load()
    {
        var settings = new Settings();
        try
        {
            foreach (var line in File.ReadAllLines(FilePath))
            {
                var at = line.IndexOf('=');
                if (at <= 0) continue;
                var key = line[..at].Trim();
                var value = line[(at + 1)..].Trim();
                switch (key)
                {
                    case "volume": if (double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)) settings.Volume = Math.Clamp(v, 0, 100); break;
                    case "muted": settings.Muted = value == "1"; break;
                    case "order": if (Enum.TryParse<ListOrder>(value, out var o)) settings.Order = o; break;
                    case "screenshots": if (Path.IsPathFullyQualified(value)) settings.ScreenshotFolder = value; break;
                    case "width": if (double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var w) && double.IsFinite(w)) settings.Width = Math.Clamp(w, 480, 8000); break;
                    case "height": if (double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var h) && double.IsFinite(h)) settings.Height = Math.Clamp(h, 320, 8000); break;
                    case "maximized": settings.Maximized = value == "1"; break;
                    case "update-check": if (long.TryParse(value, out var t) && t >= 0 && t <= DateTime.MaxValue.Ticks) settings.LastUpdateCheck = new DateTime(t, DateTimeKind.Utc); break;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return settings;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var c = System.Globalization.CultureInfo.InvariantCulture;
            var text = string.Join("\n",
                "volume=" + Volume.ToString(c),
                "muted=" + (Muted ? "1" : "0"),
                "order=" + Order,
                "screenshots=" + ScreenshotFolder,
                "width=" + Width.ToString(c),
                "height=" + Height.ToString(c),
                "maximized=" + (Maximized ? "1" : "0"),
                "update-check=" + LastUpdateCheck.Ticks);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, text);
            File.Move(temp, FilePath, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
