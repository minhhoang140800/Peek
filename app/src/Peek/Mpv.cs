using System.Runtime.InteropServices;
using System.Text;

namespace Peek;

/// <summary>
/// Thin libmpv client. Every call from the UI is asynchronous (never waits on the
/// mpv core), and events are read on one background thread that only stores the
/// latest values. The UI polls those values a few times per second, so playback
/// never queues per-frame work on the UI thread.
/// </summary>
public sealed class Mpv : IDisposable
{
    const string Lib = "libmpv-2.dll";

    [DllImport(Lib)] static extern IntPtr mpv_create();
    [DllImport(Lib)] static extern int mpv_initialize(IntPtr ctx);
    [DllImport(Lib)] static extern void mpv_terminate_destroy(IntPtr ctx);
    [DllImport(Lib)] static extern int mpv_set_option_string(IntPtr ctx, byte[] name, byte[] value);
    [DllImport(Lib)] static extern int mpv_command_async(IntPtr ctx, ulong reply, IntPtr[] args);
    [DllImport(Lib)] static extern int mpv_set_property_async(IntPtr ctx, ulong reply, byte[] name, int format, ref double data);
    [DllImport(Lib)] static extern int mpv_observe_property(IntPtr ctx, ulong reply, byte[] name, int format);
    [DllImport(Lib)] static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);
    [DllImport(Lib)] static extern void mpv_wakeup(IntPtr ctx);
    [DllImport(Lib)] static extern IntPtr mpv_get_property_string(IntPtr ctx, byte[] name);
    [DllImport(Lib)] static extern void mpv_free(IntPtr data);

    /// <summary>Synchronous read, for diagnostics only (never from the UI's hot path).</summary>
    public string? GetString(string name)
    {
        if (_ctx == IntPtr.Zero) return null;
        var p = mpv_get_property_string(_ctx, U8(name));
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); } finally { mpv_free(p); }
    }

    const int FormatString = 1, FormatFlag = 3, FormatInt64 = 4, FormatDouble = 5;
    const int EventShutdown = 1, EventCommandReply = 5, EventStartFile = 6, EventEndFile = 7, EventFileLoaded = 8,
        EventClientMessage = 16, EventPropertyChange = 22;

    [StructLayout(LayoutKind.Sequential)]
    struct MpvEvent { public int Id; public int Error; public ulong Reply; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)]
    struct MpvProperty { public IntPtr Name; public int Format; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)]
    struct MpvClientMessage { public int Count; public IntPtr Args; }

    IntPtr _ctx;
    readonly IntPtr _handle;
    readonly Thread _events;
    volatile bool _disposed;
    long _nextReply = 1000;
    readonly Dictionary<ulong, Action<bool>> _replies = new();

    // Latest values, written by the event thread, read by the UI timer.
    public volatile bool Paused;
    public volatile bool Ended;
    public volatile bool Loaded;
    /// <summary>Playback waits for the network (cache-pause).</summary>
    public volatile bool Buffering;
    volatile bool _started;
    long _entry = -1;
    double _time, _duration;
    public double Time { get => Volatile.Read(ref _time); private set => Volatile.Write(ref _time, value); }
    public double Duration { get => Volatile.Read(ref _duration); private set => Volatile.Write(ref _duration, value); }
    public volatile string? VideoSize;
    long _videoWidth, _videoHeight;
    /// <summary>Displayed video size in pixels (after aspect correction), 0 until known.</summary>
    public long VideoWidth => Interlocked.Read(ref _videoWidth);
    public long VideoHeight => Interlocked.Read(ref _videoHeight);

    /// <summary>Raised on the event thread for mpv key bindings (script-message peek ...).</summary>
    public event Action<string>? Message;
    /// <summary>Raised on the event thread when a file finished loading or failed.</summary>
    public event Action<bool>? FileLoaded;

    public Mpv(IntPtr hostWindow)
    {
        _ctx = mpv_create();
        if (_ctx == IntPtr.Zero) throw new InvalidOperationException("libmpv could not start");
        _handle = _ctx;
        // Rendering and decoding stay inside mpv; Peek only sends commands.
        Option("wid", hostWindow.ToInt64().ToString());
        Option("vo", "gpu");
        Option("gpu-api", "d3d11");
        Option("hwdec", "auto-safe");
        Option("keep-open", "yes");
        Option("idle", "yes");
        Option("osc", "no");
        Option("osd-level", "0");
        Option("input-default-bindings", "no");
        Option("input-vo-keyboard", "no");
        Option("input-builtin-bindings", "no");
        Option("cursor-autohide", "no");
        Option("force-window", "yes");
        Option("background-color", "#000000");
        Option("background", "color");
        Option("cache", "yes");
        // Network shares are often barely faster than high-bitrate videos (a 100 Mbit link
        // vs a 73 Mbit clip). Read in large blocks, buffer a few seconds before starting and,
        // when the buffer runs dry, pause until 3 s are buffered again instead of stuttering.
        // What was read stays in memory, so seeking back or replaying needs no new download.
        Option("stream-buffer-size", "1MiB");
        Option("demuxer-max-bytes", "192MiB");
        Option("demuxer-max-back-bytes", "192MiB");
        Option("demuxer-readahead-secs", "60");
        Option("cache-pause-initial", "yes");
        Option("cache-pause-wait", "3");
        Option("hr-seek", "yes");
        Option("screenshot-format", "png");
        Option("screenshot-png-compression", "3");
        Option("audio-display", "no");
        Option("terminal", "no");
        Option("msg-level", "all=no");
        Option("config", "no");
        Option("load-scripts", "no");
        Option("ytdl", "no");
        // Test runs (PEEK_INSTANCE) never play sound; PEEK_MPV_OPTS="k=v;k=v" tries options.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PEEK_INSTANCE"))) Option("ao", "null");
        foreach (var pair in (Environment.GetEnvironmentVariable("PEEK_MPV_OPTS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=');
            if (at > 0) Option(pair[..at], pair[(at + 1)..]);
        }
        var log = Environment.GetEnvironmentVariable("PEEK_MPV_LOG");
        if (!string.IsNullOrEmpty(log)) { Option("log-file", log); Option("msg-level", "all=v"); }
        if (mpv_initialize(_ctx) < 0)
        {
            mpv_terminate_destroy(_ctx);
            _ctx = IntPtr.Zero;
            throw new InvalidOperationException("libmpv could not initialize");
        }
        Observe(1, "time-pos", FormatDouble);
        Observe(2, "duration", FormatDouble);
        Observe(3, "pause", FormatFlag);
        Observe(4, "eof-reached", FormatFlag);
        Observe(5, "dwidth", FormatInt64);
        Observe(6, "dheight", FormatInt64);
        Observe(7, "paused-for-cache", FormatFlag);
        // Mouse actions on the video surface come back as script messages.
        Command("keybind", "MBTN_LEFT", "script-message peek click");
        Command("keybind", "MBTN_LEFT_DBL", "script-message peek dblclick");
        Command("keybind", "Ctrl+WHEEL_UP", "script-message peek zoom-in");
        Command("keybind", "Ctrl+WHEEL_DOWN", "script-message peek zoom-out");
        _events = new Thread(EventLoop) { IsBackground = true, Name = "mpv-events", Priority = ThreadPriority.BelowNormal };
        _events.Start();
    }

    static byte[] U8(string text) => Encoding.UTF8.GetBytes(text + "\0");

    void Option(string name, string value) => mpv_set_option_string(_ctx, U8(name), U8(value));

    void Observe(ulong id, string name, int format) => mpv_observe_property(_ctx, id, U8(name), format);

    public void Command(params string[] args) => CommandWithReply(null, args);

    public void CommandWithReply(Action<bool>? done, params string[] args)
    {
        if (_ctx == IntPtr.Zero) return;
        var handles = new IntPtr[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                var bytes = U8(args[i]);
                handles[i] = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, handles[i], bytes.Length);
            }
            ulong reply = 0;
            if (done != null)
            {
                reply = (ulong)Interlocked.Increment(ref _nextReply);
                lock (_replies) _replies[reply] = done;
            }
            // mpv copies the arguments before returning.
            if (mpv_command_async(_ctx, reply, handles) < 0 && done != null)
            {
                lock (_replies) _replies.Remove(reply);
                done(false);
            }
        }
        finally
        {
            foreach (var handle in handles)
                if (handle != IntPtr.Zero) Marshal.FreeHGlobal(handle);
        }
    }

    public void SetDouble(string name, double value)
    {
        if (_ctx == IntPtr.Zero) return;
        mpv_set_property_async(_ctx, 0, U8(name), FormatDouble, ref value);
    }

    public void SetString(string name, string value) => Command("set", name, value);

    public void Load(string path)
    {
        Loaded = false;
        _started = false;
        Ended = false;
        Time = 0;
        Duration = 0;
        VideoSize = null;
        Command("loadfile", path, "replace");
        Command("set", "pause", "no");
    }

    public void Stop() => Command("stop");

    void EventLoop()
    {
        while (!_disposed)
        {
            var pointer = mpv_wait_event(_handle, -1);
            if (_disposed) return;
            if (pointer == IntPtr.Zero) continue;
            var ev = Marshal.PtrToStructure<MpvEvent>(pointer);
            switch (ev.Id)
            {
                case EventShutdown:
                    return;
                case EventPropertyChange:
                    ReadProperty(ev);
                    break;
                case EventFileLoaded:
                    Loaded = true;
                    Ended = false;
                    FileLoaded?.Invoke(true);
                    break;
                case EventStartFile:
                    // mpv_event_start_file { int64 playlist_entry_id }
                    Interlocked.Exchange(ref _entry, Marshal.ReadInt64(ev.Data));
                    _started = true;
                    break;
                case EventEndFile:
                    // mpv_event_end_file { int reason; int error; int64 playlist_entry_id; ... }.
                    // Only an error (reason 4) of the newest started entry counts; the
                    // replaced file also ends after every loadfile.
                    if (_started && !Loaded && Marshal.ReadInt32(ev.Data) == 4
                        && Marshal.ReadInt64(ev.Data, 8) == Interlocked.Read(ref _entry))
                        FileLoaded?.Invoke(false);
                    break;
                case EventCommandReply:
                    Action<bool>? done = null;
                    lock (_replies)
                        if (_replies.Remove(ev.Reply, out var found)) done = found;
                    done?.Invoke(ev.Error >= 0);
                    break;
                case EventClientMessage:
                    var message = Marshal.PtrToStructure<MpvClientMessage>(ev.Data);
                    if (message.Count >= 2)
                    {
                        var first = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(message.Args, 0));
                        var second = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(message.Args, IntPtr.Size));
                        if (first == "peek" && second != null) Message?.Invoke(second);
                    }
                    break;
            }
        }
    }

    void ReadProperty(MpvEvent ev)
    {
        var property = Marshal.PtrToStructure<MpvProperty>(ev.Data);
        bool has = property.Format != 0 && property.Data != IntPtr.Zero;
        switch (ev.Reply)
        {
            case 1: Time = has ? Marshal.PtrToStructure<double>(property.Data) : 0; break;
            case 2: Duration = has ? Marshal.PtrToStructure<double>(property.Data) : 0; break;
            case 3: Paused = has && Marshal.ReadInt32(property.Data) != 0; break;
            case 4: Ended = has && Marshal.ReadInt32(property.Data) != 0; break;
            case 5: Interlocked.Exchange(ref _videoWidth, has ? Marshal.ReadInt64(property.Data) : 0); break;
            case 6: Interlocked.Exchange(ref _videoHeight, has ? Marshal.ReadInt64(property.Data) : 0); break;
            case 7: Buffering = has && Marshal.ReadInt32(property.Data) != 0; break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var ctx = _ctx;
        _ctx = IntPtr.Zero;
        if (ctx == IntPtr.Zero) return;
        mpv_wakeup(ctx);
        // Destroying mpv can wait for its threads; do it off the UI thread.
        // The event thread exits after the wakeup; only then is the context destroyed.
        new Thread(() => { _events.Join(); mpv_terminate_destroy(ctx); }) { IsBackground = true }.Start();
    }
}
