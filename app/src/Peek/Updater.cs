using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;

namespace Peek;

/// <summary>GitHub release updater. Same manifest as Peek 0.1.x
/// (releases/latest/download/Peek-Update.txt: version, bytes, sha256).</summary>
public static class Updater
{
    const string Repository = "https://github.com/minhhoang140800/Peek";

    public static Version Current => typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0);

    public sealed record Release(Version Version, long Bytes, string Sha256)
    {
        public string SetupUrl => $"{Repository}/releases/download/v{Version.ToString(3)}/Peek-Setup.exe";
    }

    static HttpClient Client()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Peek-Updater");
        return client;
    }

    /// <summary>The newer release on GitHub, or null when Peek is current.</summary>
    public static async Task<Release?> CheckAsync(CancellationToken cancel)
    {
        using var client = Client();
        var text = await client.GetStringAsync($"{Repository}/releases/latest/download/Peek-Update.txt", cancel);
        Version? version = null; long bytes = 0; string? sha = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("version=")) Version.TryParse(line[8..], out version);
            else if (line.StartsWith("bytes=")) long.TryParse(line[6..], out bytes);
            else if (line.StartsWith("sha256=")) sha = line[7..].ToLowerInvariant();
        }
        if (version == null || sha == null || bytes <= 0) throw new InvalidDataException("Thông tin cập nhật trên GitHub không hợp lệ.");
        return Normalize(version) > Normalize(Current) ? new Release(version, bytes, sha) : null;
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>Downloads and verifies the installer; returns its path.</summary>
    public static async Task<string> DownloadAsync(Release release, CancellationToken cancel)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Peek", "updates");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, $"Peek-Setup-{release.Version.ToString(3)}.exe");
        if (File.Exists(target) && await HashAsync(target, cancel) == release.Sha256) return target;
        var partial = target + ".part";
        try
        {
            using var client = Client();
            await using var input = await client.GetStreamAsync(release.SetupUrl, cancel);
            await using var output = File.Create(partial);
            await input.CopyToAsync(output, cancel);
        }
        catch
        {
            try { File.Delete(partial); } catch { }
            throw;
        }
        if (new FileInfo(partial).Length != release.Bytes || await HashAsync(partial, cancel) != release.Sha256)
        {
            File.Delete(partial);
            throw new InvalidDataException("Bộ cài tải về không khớp mã kiểm tra.");
        }
        File.Move(partial, target, true);
        return target;
    }

    static async Task<string> HashAsync(string path, CancellationToken cancel)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel)).ToLowerInvariant();
    }

    /// <summary>Runs the installer silently; it closes Peek and starts it again.</summary>
    public static void Install(string setup)
    {
        var info = new ProcessStartInfo(setup) { UseShellExecute = false };
        foreach (var arg in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS", "/RELAUNCH" })
            info.ArgumentList.Add(arg);
        Process.Start(info);
    }
}
