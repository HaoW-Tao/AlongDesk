using System.Drawing.Imaging;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace AlongDesk;

internal sealed class FlightRecorder(bool enabled = false, int capacity = 32)
{
    public sealed record StepRecord(long Sequence, DateTimeOffset Timestamp, string Method, double ElapsedMs,
        bool Ok, string? ErrorCode, string? WindowId, int? X, int? Y, int? EndX, int? EndY,
        string? FrameFile, JsonElement? ParamsSummary, JsonElement? ResultSummary);

    private sealed class Entry(StepRecord record, byte[]? jpeg)
    {
        public StepRecord Record { get; } = record;
        public byte[]? Jpeg { get; } = jpeg;
    }

    private readonly object _gate = new();
    private readonly Queue<Entry> _entries = new();
    private bool _enabled = enabled;
    private int _capacity = Math.Clamp(capacity, 8, 128);
    private long _sequence;

    public bool Enabled { get { lock (_gate) return _enabled; } }

    public object Status()
    {
        lock (_gate)
        {
            return new
            {
                enabled = _enabled,
                capacity = _capacity,
                count = _entries.Count,
                latestSequence = _sequence
            };
        }
    }

    public object Set(bool? enabledValue, int? capacityValue)
    {
        lock (_gate)
        {
            if (capacityValue is { } cap)
            {
                if (cap is < 8 or > 128) throw new ArgumentException("capacity must be 8..128.");
                _capacity = cap;
                while (_entries.Count > _capacity) _entries.Dequeue();
            }
            if (enabledValue is { } en) _enabled = en;
            return new { enabled = _enabled, capacity = _capacity, count = _entries.Count, latestSequence = _sequence };
        }
    }

    public object Clear()
    {
        lock (_gate)
        {
            int removed = _entries.Count;
            _entries.Clear();
            return new { cleared = removed, count = 0 };
        }
    }

    public void Record(string method, JsonElement parameters, double elapsedMs, bool ok, string? errorCode,
        string? windowId, JsonElement? result, byte[]? pngOrJpegBytes)
    {
        if (method.StartsWith("recorder.", StringComparison.Ordinal)) return;
        lock (_gate)
        {
            if (!_enabled) return;
            long seq = ++_sequence;
            byte[]? jpeg = pngOrJpegBytes is { Length: > 0 } raw ? CompressJpeg(raw) : null;
            string? frameFile = jpeg is not null ? $"frames/step-{seq:D5}.jpg" : null;
            int? x = TryInt(parameters, "x"), y = TryInt(parameters, "y");
            int? endX = TryInt(parameters, "endX"), endY = TryInt(parameters, "endY");
            JsonElement? paramsSummary = SanitizeParams(method, parameters);
            JsonElement? resultSummary = SanitizeResult(result);
            StepRecord step = new(seq, DateTimeOffset.UtcNow, method, Math.Round(elapsedMs, 2), ok, errorCode,
                windowId, x, y, endX, endY, frameFile, paramsSummary, resultSummary);
            _entries.Enqueue(new(step, jpeg));
            while (_entries.Count > _capacity) _entries.Dequeue();
        }
    }

    public object Export(string outputPath, bool overwrite = false)
    {
        string path = Path.GetFullPath(outputPath);
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("outputPath must end with .zip.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Entry[] snapshot;
        lock (_gate) snapshot = _entries.ToArray();

        using FileStream stream = new(path, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using ZipArchive zip = new(stream, ZipArchiveMode.Create);
        int frames = 0;
        foreach (Entry item in snapshot)
        {
            if (item.Jpeg is not null && item.Record.FrameFile is { } name)
            {
                using Stream entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                entry.Write(item.Jpeg);
                frames++;
            }
        }
        string manifestJson = JsonSerializer.Serialize(new { exportedAt = DateTimeOffset.UtcNow, count = snapshot.Length,
            steps = snapshot.Select(e => e.Record).ToArray() }, Protocol.Json);
        WriteText(zip, "manifest.json", manifestJson);
        WriteText(zip, "viewer.html", BuildHtmlViewer(manifestJson));
        return new { outputPath = path, steps = snapshot.Length, frames, viewerEntry = "viewer.html" };
    }

    public static byte[]? CapturePreviewPng(Rectangle region)
    {
        if (region.Width <= 0 || region.Height <= 0) return null;
        using Bitmap bitmap = new(region.Width, region.Height, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bitmap);
        g.CopyFromScreen(region.Location, Point.Empty, region.Size);
        using MemoryStream ms = new();
        bitmap.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static byte[]? CompressJpeg(byte[] pngBytes)
    {
        try
        {
            using MemoryStream src = new(pngBytes);
            using Image image = Image.FromStream(src);
            int maxDim = 1280;
            double scale = Math.Min(1.0, Math.Min((double)maxDim / image.Width, (double)maxDim / image.Height));
            int tw = Math.Max(1, (int)Math.Round(image.Width * scale));
            int th = Math.Max(1, (int)Math.Round(image.Height * scale));
            using Bitmap resized = new(tw, th);
            using (Graphics g = Graphics.FromImage(resized)) g.DrawImage(image, 0, 0, tw, th);
            ImageCodecInfo? codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using MemoryStream dst = new();
            if (codec is not null)
            {
                using EncoderParameters ep = new(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 72L);
                resized.Save(dst, codec, ep);
            }
            else resized.Save(dst, ImageFormat.Jpeg);
            return dst.ToArray();
        }
        catch { return null; }
    }

    private static int? TryInt(JsonElement p, string name) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt32() : null;

    private static JsonElement SanitizeParams(string method, JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object) return p.Clone();
        Dictionary<string, object?> dict = [];
        foreach (JsonProperty prop in p.EnumerateObject())
        {
            if (method == "clipboard.set" && prop.Name == "text") { dict["textLength"] = prop.Value.GetString()?.Length ?? 0; continue; }
            dict[prop.Name] = prop.Value.Clone();
        }
        return JsonSerializer.SerializeToElement(dict, Protocol.Json);
    }

    private static JsonElement? SanitizeResult(JsonElement? result)
    {
        if (result is not { ValueKind: JsonValueKind.Object } obj) return result;
        Dictionary<string, object?> dict = [];
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (prop.Name == "imageBase64") continue;
            dict[prop.Name] = prop.Value.Clone();
        }
        return JsonSerializer.SerializeToElement(dict, Protocol.Json);
    }

    private static void WriteText(ZipArchive zip, string name, string content)
    {
        using StreamWriter writer = new(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string BuildHtmlViewer(string manifestJson) => $$"""
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8"><title>AlongDesk Flight Recorder</title>
        <style>body{font-family:system-ui,sans-serif;margin:0;display:flex;height:100vh;background:#111;color:#eee}
        #list{width:340px;overflow:auto;border-right:1px solid #333;padding:8px}
        .step{padding:8px;margin:4px 0;background:#1d1d1d;border-radius:6px;cursor:pointer;border:1px solid #2b2b2b}
        .step.active{border-color:#4ea1ff;background:#222c3a}.err{color:#ff6b6b}#stage{flex:1;display:flex;flex-direction:column;padding:12px;overflow:auto}
        img{max-width:100%;max-height:70vh;object-fit:contain;border:1px solid #333}pre{background:#181818;padding:10px;border-radius:6px;overflow:auto}</style>
        </head><body><div id="list"></div><div id="stage"><img id="img"><pre id="meta"></pre></div><script>
        const data={{manifestJson}};const list=document.getElementById('list'),img=document.getElementById('img'),meta=document.getElementById('meta');
        function show(i){document.querySelectorAll('.step').forEach((n,k)=>n.classList.toggle('active',k===i));
        const s=data.steps[i];if(!s)return;img.src=s.frameFile||'';img.style.display=s.frameFile?'block':'none';meta.textContent=JSON.stringify(s,null,2);}
        data.steps.forEach((s,i)=>{const d=document.createElement('div');d.className='step'+(s.ok?'':' err');
        d.textContent=`#${s.sequence} ${s.method} (${s.elapsedMs}ms)`+(s.errorCode?` [${s.errorCode}]`:'');d.onclick=()=>show(i);list.appendChild(d);});
        if(data.steps.length)show(data.steps.length-1);
        </script></body></html>
        """;
}
