using System.Runtime.InteropServices;
using System.Text;
namespace Peek;

public enum MediaKind { None, Image, Video, Audio }

public enum ListOrder { Newest, Explorer, Name }

public sealed record MediaEntry(string Path, DateTime Modified, DateTime Created, long Size, MediaKind Kind);

public static class Media
{
    public static readonly string[] ImageTypes =
    {
        "apng", "avif", "bmp", "gif", "jpeg", "jpg", "png", "tif", "tiff", "webp", "jfif", "jpe", "psd", "psb", "svg", "svgz",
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
    public static List<MediaEntry> Load(string folder, ListOrder order, IntPtr explorer = default)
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
        if (order == ListOrder.Explorer && ExplorerOrder.Names(folder, explorer) is { Count: > 0 } names)
        {
            // Exactly the order the Explorer window shows (sorting, grouping, search results).
            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < names.Count; i++) rank.TryAdd(names[i], i);
            Sort(items, "prop:System.ItemNameDisplay;");
            return new MediaList(items
                .Select((item, i) => (item, key: rank.TryGetValue(Path.GetFileName(item.Path), out var r) ? r : names.Count + i))
                .OrderBy(x => x.key).Select(x => x.item)) { Source = "Explorer" };
        }
        if (order == ListOrder.Explorer && RustyfilesOrder.SortFor(folder) is { } rusty)
        {
            // No Explorer window on the folder, but the rustyfiles file manager is open: use its saved sort.
            Sort(items, rusty);
            return new MediaList(items) { Source = "rustyfiles" };
        }
        // Explorer mode without a readable Explorer window: Explorer's default, natural name order.
        Sort(items, order == ListOrder.Newest ? "prop:-System.DateModified;" : "prop:System.ItemNameDisplay;");
        return new MediaList(items);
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

/// <summary>A folder listing plus where its order came from ("Explorer", "rustyfiles" or null).</summary>
public sealed class MediaList : List<MediaEntry>
{
    public MediaList(IEnumerable<MediaEntry> items) : base(items) { }
    public string? Source { get; init; }
}

/// <summary>
/// Sort order the rustyfiles file manager shows for a folder: per-folder entries in
/// %APPDATA%\rustyfiles\layouts.json ({"d:\\path": {"sort": "Created", "desc": true}}),
/// otherwise default_sort / default_sort_desc in settings.toml.
/// </summary>
static class RustyfilesOrder
{
    public static string? SortFor(string folder)
    {
        try
        {
            if (System.Diagnostics.Process.GetProcessesByName("rustyfiles") is not { Length: > 0 } running) return null;
            foreach (var p in running) p.Dispose();
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "rustyfiles");
            string? sort = null; bool desc = false; string source = "default";
            var layouts = Path.Combine(dir, "layouts.json");
            if (File.Exists(layouts))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(layouts));
                var key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).ToLowerInvariant();
                foreach (var entry in doc.RootElement.EnumerateObject())
                {
                    if (!string.Equals(Path.TrimEndingDirectorySeparator(entry.Name), key, StringComparison.OrdinalIgnoreCase)) continue;
                    if (entry.Value.TryGetProperty("sort", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.String) sort = s.GetString();
                    if (entry.Value.TryGetProperty("desc", out var d) && d.ValueKind is System.Text.Json.JsonValueKind.True) desc = true;
                    source = "folder";
                    break;
                }
            }
            if (sort == null)
            {
                var settings = Path.Combine(dir, "settings.toml");
                if (!File.Exists(settings)) return null;
                foreach (var line in File.ReadLines(settings))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(line, @"^\s*(default_sort|default_sort_desc)\s*=\s*""?([A-Za-z]+)""?");
                    if (!m.Success) continue;
                    if (m.Groups[1].Value == "default_sort") sort = m.Groups[2].Value;
                    else desc = m.Groups[2].Value == "true";
                }
            }
            var column = sort switch
            {
                "Modified" => "System.DateModified",
                "Created" => "System.DateCreated",
                "Size" => "System.Size",
                "Type" => "System.ItemTypeText",
                _ => "System.ItemNameDisplay",   // Name, Tag, Path, Sync
            };
            Log.Write($"explorer order: rustyfiles {source} sort {sort ?? "Name"}{(desc ? " desc" : "")}");
            return "prop:" + (desc ? "-" : "") + column + ";";
        }
        catch (Exception error)
        {
            Log.Write("explorer order: rustyfiles settings unreadable: " + error.Message);
            return null;
        }
    }
}

/// <summary>
/// Reads the item order of an open Explorer window: the window that launched Peek
/// when it shows this folder, otherwise any Explorer window on the folder.
/// Uses IShellBrowser → IShellView → IFolderView in view order (like ImageGlass).
/// </summary>
static class ExplorerOrder
{
    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr result);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        void GetWindow(); void ContextSensitiveHelp(); void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB();
        void SetStatusTextSB(); void EnableModelessSB(); void TranslateAcceleratorSB(); void BrowseObject();
        void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
        [PreserveSig] int QueryActiveShellView(out IntPtr view);
    }

    [ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderView
    {
        void GetCurrentViewMode(); void SetCurrentViewMode();
        [PreserveSig] int GetFolder(ref Guid riid, out IntPtr folder);
        [PreserveSig] int Item(int index, out IntPtr pidl);
        [PreserveSig] int ItemCount(uint flags, out int count);
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void ParseDisplayName(); void EnumObjects(); void BindToObject(); void BindToStorage(); void CompareIDs();
        void CreateViewObject(); void GetAttributesOf(); void GetUIObjectOf();
        [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr strret);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int StrRetToBufW(IntPtr strret, IntPtr pidl, StringBuilder buffer, int size);

    [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);

    static readonly Guid TopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    static readonly Guid IidShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    static readonly Guid IidFolderView = new("cde725b0-ccc9-4519-917e-325d72fab4ce");
    static readonly Guid IidShellFolder = new("000214E6-0000-0000-C000-000000000046");

    // One STA worker for all Explorer queries, so a stuck Explorer cannot pile up threads.
    static readonly object Gate = new();
    static Thread? _busy;

    public static List<string>? Names(string folder, IntPtr launcher)
    {
        lock (Gate)
        {
            if (_busy is { IsAlive: true }) { Log.Write("explorer order: previous query still running"); return null; }
            List<string>? result = null;
            var thread = new Thread(() =>
            {
                try { result = Read(folder, launcher); }
                catch (Exception error) { Log.Write("explorer order failed: " + error.GetType().Name + ": " + error.Message); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            _busy = thread;
            if (!thread.Join(8000)) { Log.Write("explorer order: Explorer did not answer in 8 s"); return null; }
            return result;
        }
    }

    static List<string>? Read(string folder, IntPtr launcher)
    {
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type == null) return null;
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic windows = shell.Windows();
        var wanted = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        object? best = null;
        bool fromLauncher = false;
        int count = windows.Count;
        var seen = new List<string>();
        for (int i = 0; i < count; i++)
        {
            try
            {
                dynamic window = windows.Item(i);
                if (window == null) continue;
                string path = window.Document.Folder.Self.Path;
                seen.Add(path);
                if (!string.Equals(Path.TrimEndingDirectorySeparator(path), wanted, StringComparison.OrdinalIgnoreCase)) continue;
                long hwnd = window.HWND;
                if (launcher != IntPtr.Zero && hwnd == launcher.ToInt64()) { best = window; fromLauncher = true; break; }
                best ??= window;
            }
            catch { /* closing windows, Internet Explorer */ }
        }
        if (best == null)
        {
            Log.Write($"explorer order: no Explorer window on {wanted} ({count} windows: {string.Join(" | ", seen)})");
            return null;
        }
        var names = ViewOrder(best);
        Log.Write($"explorer order: {(fromLauncher ? "launching" : "other")} window, {names?.Count.ToString() ?? "no"} items");
        return names;
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemArray
    {
        void BindToHandler(); void GetPropertyStore(); void GetPropertyDescriptionList(); void GetAttributes();
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetItemAt(uint index, out IShellItem item);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(); void GetParent();
        [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name);
    }

    [ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderViewItems
    {
        void GetCurrentViewMode(); void SetCurrentViewMode(); void GetFolder(); void Item(); void ItemCount();
        [PreserveSig] int Items(uint flags, ref Guid riid, out IntPtr items);
    }

    static List<string>? ViewOrder(object window)
    {
        var provider = (IServiceProvider)window;
        var sid = TopLevelBrowser; var iid = IidShellBrowser;
        if (provider.QueryService(ref sid, ref iid, out var browserPtr) < 0 || browserPtr == IntPtr.Zero) return null;
        var browser = (IShellBrowser)Marshal.GetObjectForIUnknown(browserPtr);
        Marshal.Release(browserPtr);
        if (browser.QueryActiveShellView(out var viewPtr) < 0 || viewPtr == IntPtr.Zero) return null;
        var view = (IFolderViewItems)Marshal.GetObjectForIUnknown(viewPtr);
        Marshal.Release(viewPtr);
        const uint AllView = 0x2, ViewOrder = 0x80000000;
        var arrayId = new Guid("b63ea76d-1f85-456f-a19c-48159efa858b");
        if (view.Items(AllView | ViewOrder, ref arrayId, out var arrayPtr) < 0 || arrayPtr == IntPtr.Zero) return null;
        var array = (IShellItemArray)Marshal.GetObjectForIUnknown(arrayPtr);
        Marshal.Release(arrayPtr);
        if (array.GetCount(out var count) < 0) return null;
        var names = new List<string>((int)count);
        const uint ParentRelativeParsing = 0x80018001;
        for (uint i = 0; i < count; i++)
        {
            if (array.GetItemAt(i, out var item) < 0 || item == null) continue;
            if (item.GetDisplayName(ParentRelativeParsing, out var name) >= 0 && name != IntPtr.Zero)
            {
                names.Add(Marshal.PtrToStringUni(name) ?? "");
                CoTaskMemFree(name);
            }
            Marshal.ReleaseComObject(item);
        }
        return names;
    }
}
