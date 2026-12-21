namespace Peek;

public enum MediaKind { None, Image, Video, Audio }

public enum ListOrder { Newest, Explorer, Name }

public sealed record MediaEntry(string Path, DateTime Modified, DateTime Created, long Size, MediaKind Kind);

public static class Media
{
    public static readonly string[] ImageTypes =
    {
        "apng", "avif", "bmp", "gif", "jpeg", "jpg", "png", "tif", "tiff", "webp", "jfif", "jpe", "psd", "psb",
        "heic", "heif", "hif", "jxr", "wdp", "hdp", "ico", "cur", "dds", "dng", "cr2", "cr3", "nef", "nrw", "arw",
        "srf", "sr2", "orf", "rw2", "raf", "srw", "pef", "kdc", "mrw", "3fr", "erf",
    };
    public static readonly string[] VideoTypes =
        { "3gp", "avi", "m2ts", "m4v", "mkv", "mov", "mp4", "mpeg", "mpg", "mts", "ogv", "ts", "webm", "wmv", "flv" };
    public static readonly string[] AudioTypes =
        { "aac", "aiff", "alac", "flac", "m4a", "mp3", "oga", "ogg", "opus", "wav", "wma" };

    static readonly Dictionary<string, MediaKind> Kinds = BuildKinds();

    static Dictionary<string, MediaKind> BuildKinds()
    {
        var map = new Dictionary<string, MediaKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in ImageTypes) map["." + e] = MediaKind.Image;
        foreach (var e in VideoTypes) map["." + e] = MediaKind.Video;
        foreach (var e in AudioTypes) map["." + e] = MediaKind.Audio;
        return map;
    }

    public static MediaKind KindOf(string path) =>
        Kinds.TryGetValue(System.IO.Path.GetExtension(path), out var kind) ? kind : MediaKind.None;
}

/// <summary>Lists the media files of one folder in the chosen order, off the UI thread.</summary>
public static class FolderList
{
    public static List<MediaEntry> Load(string folder, ListOrder order)
    {
        var items = new List<MediaEntry>();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            RecurseSubdirectories = false,
        };
        // FileInfo from enumeration carries the find data, so no extra round trip per file on SMB.
        foreach (var info in new DirectoryInfo(folder).EnumerateFiles("*", options))
        {
            var kind = Media.KindOf(info.Name);
            if (kind != MediaKind.None)
                items.Add(new MediaEntry(info.FullName, info.LastWriteTimeUtc, info.CreationTimeUtc, info.Length, kind));
        }
        var sort = order switch
        {
            ListOrder.Name => "prop:System.ItemNameDisplay;",
            ListOrder.Explorer => ExplorerSort.ForFolder(folder) ?? "prop:-System.DateModified;",
            _ => "prop:-System.DateModified;",
        };
        Sort(items, sort);
        return items;
    }

    static void Sort(List<MediaEntry> items, string sortColumns)
    {
        // Only the first column decides; ties fall back to natural name order like Explorer.
        var first = sortColumns.Replace("prop:", "").Split(';', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "System.ItemNameDisplay";
        bool descending = first.StartsWith('-');
        var key = first.TrimStart('-');
        Comparison<MediaEntry> byName = (a, b) => Win32.StrCmpLogicalW(Path.GetFileName(a.Path), Path.GetFileName(b.Path));
        Comparison<MediaEntry> primary = key switch
        {
            "System.DateModified" => (a, b) => a.Modified.CompareTo(b.Modified),
            "System.DateCreated" => (a, b) => a.Created.CompareTo(b.Created),
            "System.Size" => (a, b) => a.Size.CompareTo(b.Size),
            "System.ItemTypeText" or "System.ItemType" or "System.FileExtension" =>
                (a, b) => string.Compare(Path.GetExtension(a.Path), Path.GetExtension(b.Path), StringComparison.OrdinalIgnoreCase),
            _ => byName,
        };
        items.Sort((a, b) =>
        {
            int result = primary(a, b);
            if (descending) result = -result;
            return result != 0 ? result : byName(a, b);
        });
    }
}

/// <summary>Reads the sort order of an open Explorer window showing a folder.</summary>
static class ExplorerSort
{
    public static string? ForFolder(string folder)
    {
        string? result = null;
        // Shell automation needs an STA thread; bound the wait so a busy Explorer never stalls Peek.
        var thread = new Thread(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type == null) return;
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic windows = shell.Windows();
                int count = windows.Count;
                var wanted = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        dynamic window = windows.Item(i);
                        if (window == null) continue;
                        dynamic document = window.Document;
                        string path = document.Folder.Self.Path;
                        if (string.Equals(Path.TrimEndingDirectorySeparator(path), wanted, StringComparison.OrdinalIgnoreCase))
                        {
                            result = document.SortColumns;
                            return;
                        }
                    }
                    catch { /* Internet Explorer windows, closing windows */ }
                }
            }
            catch { }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join(1500);
        return result;
    }
}
