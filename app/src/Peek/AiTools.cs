using System.Net.Http;
using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace Peek;

/// <summary>
/// On-device AI for two image tools. Models are downloaded the first time a tool is
/// used (never bundled), verified by SHA-256, and kept in %LOCALAPPDATA%\Peek\models.
/// ONNX sessions are created on demand (DirectML GPU, CPU fallback) and released
/// after a short idle time so viewing pictures never holds AI memory.
/// </summary>
public static class AiTools
{
    public sealed record Model(string File, string Url, long Bytes, string Sha256, string Label);

    /// <summary>MI-GAN pipeline (MIT): image + mask in, inpainted image out.</summary>
    public static readonly Model Inpaint = new("migan_pipeline_v2.onnx",
        "https://huggingface.co/andraniksargsyan/migan/resolve/main/migan_pipeline_v2.onnx",
        28079181, "6f1f3530a1a2324b19752018ce756088b07973cda8d7d890034ace5c8a48c40b", "xoá vật thể");

    /// <summary>BiRefNet Lite FP32 (MIT): 1024x1024 image in, foreground mask out.
    /// (The FP16 file fails on DirectML; FP32 runs on the GPU.)</summary>
    public static readonly Model Matting = new("birefnet_lite.onnx",
        "https://huggingface.co/onnx-community/BiRefNet_lite-ONNX/resolve/main/onnx/model.onnx",
        224005088, "5600024376f572a557870a5eb0afb1e5961636bef4e1e22132025467d0f03333", "tách nền");

    static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Peek", "models");

    static readonly object Gate = new();
    static readonly Dictionary<string, InferenceSession> Sessions = new();
    static readonly Dictionary<string, DateTime> LastUse = new();
    static readonly Dictionary<string, int> InUse = new();
    static readonly HashSet<string> Verified = new();
    // One download and one inference per model file at a time: no shared .part file,
    // and a GPU session is never disposed while another run uses it.
    static readonly Dictionary<string, SemaphoreSlim> ModelLocks = new();

    static SemaphoreSlim LockFor(string key)
    {
        lock (Gate)
        {
            if (!ModelLocks.TryGetValue(key, out var gate)) ModelLocks[key] = gate = new SemaphoreSlim(1, 1);
            return gate;
        }
    }
    static Timer? _idle;

    /// <summary>Path of a ready model, downloading it first if needed. progress: 0..1.</summary>
    public static async Task<string> EnsureAsync(Model model, Action<double>? progress, CancellationToken cancel)
    {
        var gate = LockFor("download:" + model.File);
        await gate.WaitAsync(cancel);
        try { return await EnsureCoreAsync(model, progress, cancel); }
        finally { gate.Release(); }
    }

    static async Task<string> EnsureCoreAsync(Model model, Action<double>? progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(Folder);
        var target = Path.Combine(Folder, model.File);
        if (File.Exists(target) && new FileInfo(target).Length == model.Bytes)
        {
            lock (Gate) if (Verified.Contains(target)) return target;
            // A cached file is trusted only after its checksum matches (once per run).
            await using (var check = File.OpenRead(target))
            {
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(check, cancel)).ToLowerInvariant();
                if (hash == model.Sha256) { lock (Gate) Verified.Add(target); return target; }
            }
            Log.Write("ai: cached model " + model.File + " is damaged, downloading again");
        }
        var partial = target + ".part";
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Peek");
            using var response = await client.GetAsync(model.Url, HttpCompletionOption.ResponseHeadersRead, cancel);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(cancel);
            await using (var output = File.Create(partial))
            {
                var buffer = new byte[1 << 16];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancel)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                    done += read;
                    progress?.Invoke(Math.Min(1, done / (double)model.Bytes));
                }
            }
            await using (var check = File.OpenRead(partial))
            {
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(check, cancel)).ToLowerInvariant();
                if (hash != model.Sha256) throw new InvalidDataException("File mô hình tải về bị lỗi (sai mã kiểm tra).");
            }
            File.Move(partial, target, true);
            lock (Gate) Verified.Add(target);
            return target;
        }
        catch
        {
            try { File.Delete(partial); } catch { }
            throw;
        }
    }

    // Models whose GPU (DirectML) run failed once; they stay on the CPU afterwards.
    static readonly HashSet<string> CpuOnly = new();

    /// <summary>Runs on the GPU session; if DirectML cannot execute the graph, retries on the CPU.</summary>
    static T RunWithFallback<T>(string path, Func<InferenceSession, T> run)
    {
        var gate = LockFor("run:" + path);
        gate.Wait();
        lock (Gate) InUse[path] = InUse.GetValueOrDefault(path) + 1;
        try { return RunOnce(path, run); }
        finally
        {
            lock (Gate) { InUse[path] = InUse.GetValueOrDefault(path) - 1; LastUse[path] = DateTime.UtcNow; }
            gate.Release();
        }
    }

    static T RunOnce<T>(string path, Func<InferenceSession, T> run)
    {
        try { return run(Session(path)); }
        catch (OnnxRuntimeException error)
        {
            lock (Gate)
            {
                if (CpuOnly.Contains(path)) throw;
                Log.Write("ai: GPU run failed for " + Path.GetFileName(path) + ", retrying on CPU: " + error.Message.Split('\n')[0]);
                CpuOnly.Add(path);
                if (Sessions.Remove(path, out var gpu)) gpu.Dispose();
            }
            return run(Session(path));
        }
    }

    static InferenceSession Session(string path)
    {
        lock (Gate)
        {
            LastUse[path] = DateTime.UtcNow;
            if (Sessions.TryGetValue(path, out var existing)) return existing;
            InferenceSession session;
            try
            {
                if (CpuOnly.Contains(path)) throw new InvalidOperationException("CPU only");
                var gpu = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
                // Without graph fusion DirectML runs node by node: far lower peak VRAM,
                // so 4 GB cards (GTX 1650) can run BiRefNet at 1024 px.
                gpu.AddSessionConfigEntry("ep.dml.disable_graph_fusion", "1");
                gpu.AppendExecutionProvider_DML(0);
                session = new InferenceSession(path, gpu);
                Log.Write("ai: " + Path.GetFileName(path) + " on DirectML");
            }
            catch (Exception error)
            {
                Log.Write("ai: DirectML unavailable (" + error.Message + "), using CPU");
                session = new InferenceSession(path, new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL });
            }
            Sessions[path] = session;
            _idle ??= new Timer(_ => ReleaseIdle(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
            return session;
        }
    }

    /// <summary>Frees models not used for two minutes (GPU and RAM).</summary>
    static void ReleaseIdle()
    {
        lock (Gate)
        {
            foreach (var path in Sessions.Keys.ToList())
            {
                if (InUse.GetValueOrDefault(path) > 0 || DateTime.UtcNow - LastUse[path] < TimeSpan.FromMinutes(2)) continue;
                Sessions[path].Dispose();
                Sessions.Remove(path);
                LastUse.Remove(path);
            }
            if (Sessions.Count == 0) { _idle?.Dispose(); _idle = null; }
        }
    }

    /// <summary>Removes the masked area (mask byte 255 = erase) and returns a new picture.</summary>
    public static SKBitmap RemoveObjects(string modelPath, SKBitmap image, byte[] eraseMask)
    {
        int w = image.Width, h = image.Height;
        var rgb = new DenseTensor<byte>(new[] { 1, 3, h, w });
        var mask = new DenseTensor<byte>(new[] { 1, 1, h, w });
        var pixels = image.Pixels; // SKColor array (unpremultiplied ARGB)
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var c = pixels[y * w + x];
                rgb[0, 0, y, x] = c.Red;
                rgb[0, 1, y, x] = c.Green;
                rgb[0, 2, y, x] = c.Blue;
                // MI-GAN: 0 = area to fill, 255 = keep.
                mask[0, 0, y, x] = eraseMask[y * w + x] > 127 ? (byte)0 : (byte)255;
            }
        }
        var output = RunWithFallback(modelPath, session =>
        {
            var names = session.InputMetadata.Keys.ToList();
            var inputs = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor(names.FirstOrDefault(n => n.Contains("image")) ?? names[0], rgb),
                NamedOnnxValue.CreateFromTensor(names.FirstOrDefault(n => n.Contains("mask")) ?? names[1], mask),
            };
            using var results = session.Run(inputs);
            return results.First().AsTensor<byte>().ToDenseTensor();
        });
        var result = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        var colors = new SKColor[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                colors[i] = eraseMask[i] > 127
                    ? new SKColor(output[0, 0, y, x], output[0, 1, y, x], output[0, 2, y, x], 255)
                    : pixels[i];
            }
        result.Pixels = colors;
        return result;
    }

    /// <summary>Foreground cut-out: the picture with a transparent background.</summary>
    public static SKBitmap RemoveBackground(string modelPath, SKBitmap image)
    {
        const int size = 1024;
        using var small = image.Resize(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul), SKFilterQuality.Medium);
        float[] mean = { 0.485f, 0.456f, 0.406f }, std = { 0.229f, 0.224f, 0.225f };
        var alpha = RunWithFallback(modelPath, session => Matte(session, small, mean, std));
        return Compose(image, alpha, size);
    }

    static byte[] Matte(InferenceSession session, SKBitmap small, float[] mean, float[] std)
    {
        const int size = 1024;
        var meta = session.InputMetadata.First();
        bool half = meta.Value.ElementType == typeof(Float16);
        var pixels = small.Pixels;
        NamedOnnxValue input;
        if (half)
        {
            var tensor = new DenseTensor<Float16>(new[] { 1, 3, size, size });
            for (int i = 0; i < size * size; i++)
            {
                var c = pixels[i];
                int y = i / size, x = i % size;
                tensor[0, 0, y, x] = (Float16)((c.Red / 255f - mean[0]) / std[0]);
                tensor[0, 1, y, x] = (Float16)((c.Green / 255f - mean[1]) / std[1]);
                tensor[0, 2, y, x] = (Float16)((c.Blue / 255f - mean[2]) / std[2]);
            }
            input = NamedOnnxValue.CreateFromTensor(meta.Key, tensor);
        }
        else
        {
            var tensor = new DenseTensor<float>(new[] { 1, 3, size, size });
            for (int i = 0; i < size * size; i++)
            {
                var c = pixels[i];
                int y = i / size, x = i % size;
                tensor[0, 0, y, x] = (c.Red / 255f - mean[0]) / std[0];
                tensor[0, 1, y, x] = (c.Green / 255f - mean[1]) / std[1];
                tensor[0, 2, y, x] = (c.Blue / 255f - mean[2]) / std[2];
            }
            input = NamedOnnxValue.CreateFromTensor(meta.Key, tensor);
        }
        using var results = session.Run(new[] { input });
        // "output_image" (or the last output) is the full-resolution prediction; apply sigmoid.
        var raw = results.FirstOrDefault(r => r.Name == "output_image") ?? results.Last();
        var alpha = new byte[size * size];
        if (raw.Value is Tensor<Float16> h16)
        {
            int i = 0;
            foreach (var v in h16) { if (i >= alpha.Length) break; alpha[i++] = Sigmoid((float)v); }
        }
        else
        {
            int i = 0;
            foreach (var v in raw.AsTensor<float>()) { if (i >= alpha.Length) break; alpha[i++] = Sigmoid(v); }
        }
        return alpha;
    }

    static SKBitmap Compose(SKBitmap image, byte[] alpha, int size)
    {
        using var maskSmall = new SKBitmap(new SKImageInfo(size, size, SKColorType.Gray8, SKAlphaType.Opaque));
        System.Runtime.InteropServices.Marshal.Copy(alpha, 0, maskSmall.GetPixels(), alpha.Length);
        using var maskFull = maskSmall.Resize(new SKImageInfo(image.Width, image.Height, SKColorType.Gray8, SKAlphaType.Opaque), SKFilterQuality.High);
        var maskBytes = maskFull.Bytes;
        int stride = maskFull.RowBytes;
        var source = image.Pixels;
        var colors = new SKColor[source.Length];
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
            {
                int i = y * image.Width + x;
                var c = source[i];
                byte a = (byte)(maskBytes[y * stride + x] * c.Alpha / 255);
                colors[i] = new SKColor(c.Red, c.Green, c.Blue, a);
            }
        var result = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul)) { Pixels = colors };
        return result;
    }

    static byte Sigmoid(float v) => (byte)Math.Clamp(255f / (1f + MathF.Exp(-v)), 0f, 255f);
}
