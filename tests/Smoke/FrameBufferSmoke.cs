using System.Runtime.InteropServices;
using System.Text.Json;
using AlongDesk;

// Fake only the optional property and the lifecycle of the reusable control.
internal static class FrameBufferSmoke
{
    public static Task RunAsync()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        HostSettings legacy = JsonSerializer.Deserialize<HostSettings>("""{"viewOnly":true}""", Protocol.Json)!;
        Check(legacy.EnableFrameBufferRedirection is null && legacy.ViewOnly, "Legacy settings");
        Check(!legacy.GpuPreview && legacy.RdpFrameIntervalMs == 0 && legacy.GpuPreviewMode == "wgc", "Legacy settings opted into preview");
        PreviewScore[] results = [new("rdp", null, 60, 3, 5), new("wgc", null, 144, 7, 11),
            new("dxgi", null, 144, 5, 8), new("dxgiSync", "fallback", 240, 1, 2), new("eco", null, 30, 2, 5)];
        Comparison comparison = new(240, 250, 4, new("verified", true, true, false), 1920, 1080, 640, 360, results);
        Check(comparison.HighestVisibleFps == 144 && comparison.LowestP95Ms == 5, "Compare every valid result independently");
        var unavailable = comparison with { Results = [new("rdp", "no_desktop_updates")] };
        Check(unavailable.HighestVisibleFps == null && unavailable.LowestP95Ms == null, "No fabricated measurements");
        var jsonResult = JsonSerializer.SerializeToElement(comparison, Protocol.Json);
        Check(jsonResult.GetProperty("recommended").ValueKind == JsonValueKind.Null &&
            jsonResult.GetProperty("results").GetArrayLength() == 5, "Preserve every row without a default pick");
        FrameSample sample = new("wgc");
        double[] source = [100, 400, 2900, 3120];
        var valid = sample.ScoreFrames([(110,1),(120,1),(405,2),(413,-1),(2904,3),(3130,4)], source, 100);
        Check(valid.VisibleFps == 1 && valid.MedianMs == 5 && valid.P95Ms == 10, "Distinct IDs, boundaries, median and P95");
        Check(sample.ScoreFrames([(110,1),(405,2)], source, 100).Error == "incomplete_sample", "Interrupted samples");
        Check(Capabilities.HostMethods.Contains("viewer.benchmark"), "Viewer benchmark discovery");
        foreach (string mode in HostSettings.PreviewModes)
        {
            var preference = legacy with { GpuPreview = true, GpuPreviewMode = mode };
            preference.Validate();
            Check(JsonSerializer.SerializeToElement(preference, Protocol.Json).Deserialize<HostSettings>(Protocol.Json) == preference,
                "GPU mode round trip " + mode);
        }
        try
        {
            (legacy with { GpuPreviewMode = "unsupported" }).Validate();
            throw new Exception("Invalid GPU mode accepted");
        }
        catch (ArgumentException) { }
        try
        {
            (legacy with { RdpFrameIntervalMs = -1 }).Validate();
            throw new Exception("Invalid interval accepted");
        }
        catch (ArgumentException) { }
        foreach (bool? choice in new bool?[] { null, true, false })
        {
            HostSettings settings = legacy with { EnableFrameBufferRedirection = choice };
            JsonElement json = JsonSerializer.SerializeToElement(settings, Protocol.Json);
            Check(json.Deserialize<HostSettings>(Protocol.Json) == settings, "Settings round trip");
            Check(settings.FrameBufferPreference(JsonSerializer.SerializeToElement(new { })) == choice, "Omitted setting");
            Check((settings with { EnableFrameBufferRedirection = true }).FrameBufferPreference(json) == choice,
                "Explicit setting or null reset");
        }
        try
        {
            legacy.FrameBufferPreference(JsonSerializer.SerializeToElement(new { enableFrameBufferRedirection = "true" }));
            throw new Exception("Invalid setting accepted");
        }
        catch (ArgumentException) { }

        RdpFrameBuffer fbr = new();
        int reads = 0, writes = 0, replacements = 0;
        bool current = false;
        void Configure(bool fresh)
        {
            if (fresh) { replacements++; current = false; }
        }
        object Read() { reads++; return current; }
        void Write(bool enabled) { writes++; current = enabled; }

        fbr.Prepare(null, Configure, Read, Write);
        fbr.ReadAfterConnect(Read);
        Check(reads == 0 && writes == 0 && replacements == 0, "Default path touched the control");
        Check(fbr.Status(true) == new FrameBufferStatus("default", null, null, true), "Default to on");
        fbr.Prepare(true, Configure, () => throw new COMException(), Write);
        fbr.ReadAfterConnect(Read);
        Check(fbr.Status(true) == new FrameBufferStatus("unavailable", true, null, false), "Missing key");
        fbr.Prepare(false, Configure, () => "false", Write);
        Check(fbr.Status(false).State == "unavailable" && writes == 0 && reads == 0, "Unexpected property type");

        fbr.Prepare(true, Configure, Read, Write);
        Check(fbr.Status(true) == new FrameBufferStatus("pending", true, null, false), "Premature readback");
        fbr.ReadAfterConnect(() => throw new COMException());
        Check(fbr.Status(true).State == "unknown" && fbr.Status(true).Applied is null, "Unreadable after connect");
        fbr.ReadAfterConnect(Read);
        Check(fbr.Status(null) == new FrameBufferStatus("verified", true, true, true), "Live edit");
        JsonElement status = JsonSerializer.SerializeToElement(fbr.Status(null), Protocol.Json);
        Check(status.GetProperty("state").GetString() == "verified" && status.GetProperty("requested").GetBoolean()
            && status.GetProperty("applied").GetBoolean() && status.GetProperty("reconnectRequired").GetBoolean(),
            "FBR status wire format");
        Check(!fbr.Status(true).ReconnectRequired && writes == 1, "Preference reverted before reconnect");
        fbr.Clear();
        Check(fbr.Status(true) == new FrameBufferStatus("idle", null, null, false), "Disconnect");
        fbr.Prepare(null, Configure, Read, Write);
        Check(!current && replacements == 1 && writes == 1, "Prior override survived default reconnect");

        fbr.Prepare(true, Configure, Read, enabled => { current = enabled; throw new COMException(); });
        Check(!current && replacements == 2 && fbr.Status(true).State == "fallback", "Partially applied write");
        fbr.Prepare(true, Configure, Read, _ => { });
        Check(replacements == 3 && fbr.Status(true).State == "fallback", "Ignored write");
        fbr.Prepare(true, Configure, () => current ? null : (object)false, Write);
        Check(!current && replacements == 4 && fbr.Status(true).State == "fallback", "Unreadable after write");
        fbr.ReadAfterConnect(Read);
        Check(fbr.Status(true).Applied is null, "Fallback reported as verified");
        current = true;
        fbr.Prepare(false, Configure, Read, Write);
        fbr.ReadAfterConnect(Read);
        Check(fbr.Status(false) == new FrameBufferStatus("verified", false, false, false), "Explicit off");
        fbr.ReadAfterConnect(() => true);
        Check(fbr.Status(false) == new FrameBufferStatus("mismatch", false, true, false), "Changed at login");

        try
        {
            fbr.Prepare(true, _ => throw new COMException(), Read, Write);
            throw new Exception("Mandatory RDP setup error was swallowed");
        }
        catch (COMException) { }
        return Task.CompletedTask;
    }
}
