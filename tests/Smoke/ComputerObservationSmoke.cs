using System.Drawing.Imaging;
using System.Text.Json;
using AlongDesk;

internal static class ComputerObservationSmoke
{
    private static JsonElement J(object value) => ComputerProtocol.Json(value);
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject(Action action, string code)
    {
        try { action(); }
        catch (Exception ex) when (Protocol.ErrorCode(ex) == code) { return; }
        throw new Exception("Expected " + code);
    }

    private static void Probe()
    {
        JsonElement old = ComputerProbe.Run(J(new { probe = "image" }));
        string abandoned = old.GetProperty("image").GetProperty("path").GetString()!;
        File.SetLastWriteTimeUtc(abandoned, DateTime.UtcNow.AddMinutes(-3));
        // Read actual pixels with a decoder independent of the CLI's PNG encoder.
        var probe = ComputerProbe.Run(J(new { probe = "image" }));
        Require(!File.Exists(abandoned), "expired CLI probe required Host to clean up");
        var image = probe.GetProperty("image");
        Require(!probe.TryGetProperty("observationId", out _), "probe observation");
        var probeId = probe.Id("probeId");
        var (code, x, y) = DecodeProbe(image);
        JsonElement Answer(string number, double a, double b) =>
            ComputerProbe.Run(J(new { probe = "image", probeId, answer = new { code = number, x = a, y = b } }));
        Require(!Answer("bad", .5, .5).Flag("readable"), "wrong digits accepted");
        Require(Answer(code, 0, 0).Flag("readable") && !Answer(code, 0, 0).Flag("geometry"), "probe geometry unchecked");
        Require(Answer(code, x / 480.0, y / 240.0).Flag("passed"), "failed to answer the actual generated image");
        Require(!File.Exists(image.GetProperty("path").GetString()), "answered probe was not removed");
    }

    internal static (string Code, int X, int Y) DecodeProbe(JsonElement image)
    {
        using var stream = new MemoryStream(ComputerFiles.ReadImage(image));
        using var bitmap = new Bitmap(stream);
        Require(bitmap.Size == new Size(480, 240), "probe dimensions or identity");
        int i = Enumerable.Range(0, 6).Single(n => bitmap.GetPixel(80 + 160 * (n % 3), 24 + 120 * (n / 3)).B == 225);
        int x = 80 + 160 * (i % 3), y = 60 + 120 * (i / 3);
        long[] masks = [0x3a33ae62e, 0x11842108e, 0x3a211111f, 0x78217043e, 0x8ca97c42,
            0x7e10f043e, 0x3a10f462e, 0x7c2222108, 0x3a317462e, 0x3a317842e];
        string code = "";
        for (int d = 0; d < 4; d++)
        {
            long mask = 0;
            for (int row = 0; row < 7; row++)
            for (int col = 0; col < 5; col++)
                mask = mask * 2 + (bitmap.GetPixel(x - 44 + d * 24 + col * 4, y - 12 + row * 4).R == 255 ? 1 : 0);
            code += Array.IndexOf(masks, mask);
        }
        return (code, x, y);
    }

    private static byte[] SyntheticPng(bool changed)
    {
        using var bitmap = new Bitmap(1600, 900);
        using (var graphics = Graphics.FromImage(bitmap)) graphics.Clear(Color.White);
        if (changed) bitmap.SetPixel(100, 50, Color.Blue);
        using var png = new MemoryStream();
        bitmap.Save(png, ImageFormat.Png);
        return png.ToArray();
    }

    private static ElementInfo Button(string id, string name, string automationId = "target") => new()
    {
        WindowId = "w", ElementId = id, Name = name, Enabled = true, Focused = true,
        AutomationId = automationId, ControlType = 50000, ClassName = "Button",
        SupportedPatterns = ["Invoke"], Bounds = new(200, 130, 64, 32)
    };

    internal static async Task RunAsync()
    {
        Probe();
        string id = Guid.NewGuid().ToString("N");
        string dir = Path.Combine(ComputerFiles.Root, id);
        int captures = 0, reads = 0;
        bool changed = false, failImage = false, failTree = false, truncated = false, changeDpi = false;
        bool verifyCapture = false, relay = false;
        ElementInfo[] controls = [Button("a", "Start")];
        byte[]? scaled = null;
        var png = SyntheticPng(false);
        var update = SyntheticPng(true);
        var bounds = new { x = 120, y = 80, width = 1600, height = 900 };
        var client = new { x = 140, y = 120, width = 1500, height = 840 };
        Action? interrupt = null;
        Task<WorkerResult> Call(string method, object args, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var p = J(args);
            var window = new { windowId = "w", processId = 7, foreground = true, bounds, clientBounds = client,
                dpi = changeDpi && p.Flag("requirePreviousObservation") ? 192 : 144 };
            WorkerResult reply;
            switch (method)
            {
                case "window.list":
                    reply = new(J(new { windows = new[] { window }, truncated = false }), null);
                    break;
                case "window.get":
                    if (p.Flag("requirePreviousObservation")) interrupt?.Invoke();
                    reply = new(J(window), null);
                    break;
                case "element.list":
                case "element.find":
                    reads++;
                    if (failTree) throw new ApiException("uia_unavailable", "No provider");
                    reply = new(method == "element.find" ? J(controls[0]) : J(new ElementList("w", controls, truncated, truncated ? "node_limit" : null)
                    {
                        FocusedElement = new(null, "Editor", "text", false, "Input", 50004, "Edit", true, false, new(1, 1, 30, 20)),
                        SelectedText = "tex", DocumentText = p.Flag("includeDocumentText") ? "text" : null
                    }), null);
                    break;
                case "window.capture":
                    Require(p.Flag("writeFile") == relay, "unexpected direct/relay persistence");
                    verifyCapture = p.Flag("requirePreviousObservation");
                    if (failImage) throw new ApiException("capture_unavailable", "Cannot capture");
                    captures++;
                    if (p.Id("source") == "desktop")
                    {
                        var deskWin = new { windowId = "desktop", processId = 0, title = "Child Desktop", foreground = true,
                            dpi = 144, bounds = new { x = 0, y = 0, width = 1600, height = 900 },
                            clientBounds = new { x = 0, y = 0, width = 1600, height = 900 } };
                        reply = new(J(new
                        {
                            window = deskWin, foregroundWindow = window, windowId = "desktop", captureId = $"c{captures}",
                            source = "desktop", capturedAt = DateTimeOffset.UtcNow, width = 1600, height = 900,
                            imageOrigin = new { x = 0, y = 0 },
                            surfaces = new[] { new { windowId = "desktop", x = 0, y = 0, width = 1600, height = 900, inputAllowed = true } }
                        }), scaled ?? (changed ? update : png));
                        break;
                    }
                    reply = new(J(new
                    {
                        window, windowId = "w", captureId = $"c{captures}", source = p.Id("source"), capturedAt = DateTimeOffset.UtcNow,
                        width = 1600, height = 900, imageOrigin = new { x = 120, y = 80 },
                        surfaces = new[]
                        {
                            new { windowId = "w", x = 0, y = 0, width = 1595, height = 900, inputAllowed = true },
                            new { windowId = "tooltip", x = 10, y = 10, width = 6, height = 6, inputAllowed = false }
                        }
                    }), changed ? update : png);
                    break;
                default: throw new Exception("Unexpected operation: " + method);
            }
            return Task.FromResult(reply);
        }

        using var view = new ComputerObservation(id, Call);
        Task<JsonElement> Observe(object p) => view.ObserveAsync(J(p), default);
        JsonElement Prepare(string method, object p, string? observation, object? expect = null) =>
            view.PrepareAction(method, J(p), observation, expect == null ? null : J(expect));
        void Point(JsonElement value, int x, int y) =>
            Require(value.GetProperty("x").GetInt32() == x && value.GetProperty("y").GetInt32() == y, "coordinate mismatch");
        async Task FailedRefresh(string error)
        {
            try { await Observe(new { mode = "image" }); throw new Exception("Accepted invalid refresh"); }
            catch (ApiException ex) when (ex.Code == error) { }
            Require(view.LatestId == null, "failed observation kept an action reference");
        }

        Reject(() => new ComputerObservation("../", Call), "invalid_request");
        Reject(() => ComputerObservation.Validate(J(new { maxNodes = 65 })), "invalid_request");
        ComputerObservation.Validate(J(new { filter = "interactive", maxNodes = 128, maxDepth = 16 }));
        Reject(() => ComputerObservation.Validate(J(new { scope = "desktop", mode = "tree" })), "invalid_request");
        var deskObs = await Observe(new { scope = "desktop", maxWidth = 800 });
        Require(deskObs.Id("windowId") == "desktop" && deskObs.GetProperty("image").GetProperty("width").GetInt32() == 800, "desktop scope failed");
        var deskClick = Prepare("input.click", new { x = 400, y = 225 }, deskObs.Id("observationId"));
        Point(deskClick, 801, 451);
        var stepPrep = view.PrepareAction("input.click", J(new { x = 100, y = 100 }), deskObs.Id("observationId"), null, keepObservation: true);
        Require(stepPrep.Flag("keepCapture") && stepPrep.Flag("_keepManagedObservation"), "step keepObservation flags missing");
        using (var source = new Bitmap(1600, 900))
        {
            scaled = CaptureEncoding.EncodeCapturePng(source, J(new { maxWidth = 801 }), out var size);
            Require(size == new Size(801, 451), "odd-size worker scaling");
            var reduced = await Observe(new { scope = "desktop", maxWidth = 801 });
            Require(ComputerFiles.ReadImage(reduced.GetProperty("image")).SequenceEqual(scaled), "PNG was re-encoded");
            Point(Prepare("input.click", new { x = 0, y = 0 }, reduced.Id("observationId")), 0, 0);
            Point(Prepare("input.click", new { x = 800, y = 450 }, reduced.Id("observationId")), 1599, 899);
            scaled = null;
        }
        captures = 0;
        Reject(() => ComputerObservation.Validate(J(new { crop = new { x = int.MaxValue, y = 1, width = 2, height = 3 } })), "invalid_request");
        ComputerObservation.Validate(J(new { selector = new { name = "Start" }, maxNodes = 256, maxDepth = 0 }));
        var tree = await Observe(new { });
        string first = tree.Id("observationId");
        Require(captures == 0 && tree.GetProperty("tree").Id("focusedElementId") == "a", "auto did not prefer UIA");
        Prepare("element.invoke", new { elementId = "a" }, first);
        Reject(() => Prepare("input.click", new { x = 1, y = 1 }, first), "image_required");
        Reject(() => Prepare("element.invoke", new { elementId = "b" }, first), "stale_element");
        Reject(() => Prepare("input.type", new { text = "x" }, first, new { focusedElementId = "b" }), "precondition_failed");
        Require(Prepare("input.type", new { text = "x" }, first).GetProperty("expect").Id("focusedElementId") == "a", "missing focus guard");
        await Observe(new { scope = "windows" });
        Require(view.LatestId == first, "window list replaced the latest view");
        view.Invalidate();
        Reject(() => Prepare("input.press", new { key = "A" }, first), "stale_observation");
        Prepare("input.mouseUp", new { }, null);
        Prepare("input.keyDown", new { key = "A", renew = true }, null);
        var full = await Observe(new { mode = "both", annotate = true });
        var image = full.GetProperty("image");
        Require(verifyCapture && ComputerFiles.ReadImage(image).SequenceEqual(png), "original PNG or target binding lost");
        var annotated = full.GetProperty("annotatedImage");
        Require(annotated.Flag("readOnly") && annotated.GetProperty("labels")[0].Id("elementId") == "a", "missing labels");
        string observed = full.Id("observationId");
        var center = Prepare("input.click", new { x = 400, y = 225, viewWidth = 800, viewHeight = 450 }, observed);
        Point(center, 801, 451);
        Require(center.Id("captureId") == "c1" && !center.TryGetProperty("viewWidth", out _), "incorrect capture or leaked view metadata");
        var postWaitPress = view.PrepareAction("input.press", J(new { key = "ENTER" }), observed, null, keepObservation: false, subsequentStep: true, afterWindowWait: true);
        Require(!postWaitPress.TryGetProperty("captureId", out _) && !postWaitPress.GetProperty("expect").TryGetProperty("windowId", out _),
            "post-window.wait keyboard retained pre-wait windowId or captureId");
        Point(Prepare("input.hover", new { x = 0, y = 0, coordinateSpace = "client_pixels" }, observed), 20, 40);
        Point(Prepare("input.move", new { x = 1000, y = 1000, coordinateSpace = "normalized_1000" }, observed), 1519, 879);
        Point(Prepare("input.scroll", new { x = .5, y = .5, coordinateSpace = "image_fraction", delta = 120 }, observed), 800, 450);
        var drag = Prepare("input.drag", new { x = .3, y = .4, coordinateSpace = "image_fraction", path = new[] { new { x = .5, y = .5 } } }, observed);
        Point(drag.GetProperty("path")[0], 800, 450);
        Reject(() => Prepare("input.click", new { x = 1600, y = 90 }, observed), "invalid_request");
        Reject(() => Prepare("input.click", new { x = 1598, y = 90 }, observed), "window_occluded");
        Reject(() => Prepare("input.click", new { x = 12, y = 13 }, observed), "window_occluded");
        Reject(() => Prepare("input.click", new { x = 1, y = 0, coordinateSpace = "image_fraction" }, observed), "invalid_request");
        Reject(() => Prepare("input.click", new { x = 40, y = 50, viewWidth = 800, viewHeight = 350 }, observed), "invalid_request");
        Reject(() => Prepare("input.press", new { captureId = "forged" }, observed), "invalid_request");

        changed = true;
        controls = [Button("b", "Toggle")];
        var next = await Observe(new { mode = "both", diffFrom = observed, keyframes = true });
        var delta = next.GetProperty("diff");
        Require(delta.GetProperty("image").GetProperty("changedPixels").GetInt32() == 1, "pixel diff failed");
        Require(next.GetProperty("tree").Text("selectedText") == "tex" && next.GetProperty("tree").Field("documentText") == null, "delta digest");
        Require(delta.GetProperty("tree").GetProperty("changed")[0].GetInt32() == 0, "UIA diff failed");
        Require(next.GetProperty("keyframes").GetProperty("comparison").Flag("readOnly"), "comparison must be read-only");
        Require(ComputerFiles.ReadImage(image).SequenceEqual(png), "earlier image overwritten");
        Reject(() => Prepare("input.click", new { x = 5, y = 7 }, observed), "stale_observation");
        controls = [Button("c", "Toggle")];
        var unchanged = await Observe(new { mode = "tree", diffFrom = next.Id("observationId") });
        Require(unchanged.GetProperty("tree").GetProperty("elements").GetArrayLength() == 0 &&
            unchanged.GetProperty("tree").GetProperty("references")[0].Id("elementId") == "c", "stable identity did not preserve fresh handles");
        Reject(() => Prepare("element.invoke", new { elementId = "b" }, view.LatestId), "stale_element");
        controls = [Button("s1", "Same", "one"), Button("s2", "Same", "two")];
        await Observe(new { mode = "tree" });
        controls = [Button("s3", "Same", "three"), Button("s4", "Same", "two"), Button("s5", "Same", "one")];
        var reordered = await Observe(new { mode = "tree", diffFrom = view.LatestId });
        var order = reordered.GetProperty("diff").GetProperty("tree");
        Require(order.GetProperty("added")[0].GetInt32() == 0 && order.GetProperty("moved")[0].GetInt32() == 2,
            "same-name insertion or reorder confused by display labels");
        controls = [Button("s6", "Same", "two"), Button("s7", "Same", "one"), Button("s8", "Same", "four")];
        var replaced = (await Observe(new { mode = "tree", diffFrom = view.LatestId })).GetProperty("diff").GetProperty("tree");
        Require(replaced.GetProperty("added")[0].GetInt32() == 2 && replaced.GetProperty("removedPreviousIndices")[0].GetInt32() == 0,
            "tail insertion and head removal lost");
        controls = [Button("d", "Same"), Button("e", "Same")];
        var ambiguous = await Observe(new { mode = "tree", diffFrom = view.LatestId });
        Require(ambiguous.GetProperty("diff").GetProperty("tree").Id("reason") == "ambiguous_identity", "ambiguous tree treated as unique");
        truncated = true;
        var partial = await Observe(new { mode = "tree", diffFrom = view.LatestId, includeDocumentText = true, maxNodes = 1 });
        var digest = partial.GetProperty("tree");
        Require(digest.Flag("truncated") && digest.GetProperty("focusedElement").Id("automationId") == "Input" &&
            digest.Text("selectedText") == "tex" && digest.Text("documentText") == "text", "missing truncated digest");
        Require(partial.GetProperty("tree").Id("format") == "full", "incomplete baseline used");
        truncated = false;
        var missing = await Observe(new { mode = "tree", diffFrom = "missing" });
        Require(missing.GetProperty("diff").GetProperty("tree").Id("reason") == "baseline_unavailable", "missing baseline silently reused");
        controls = [Button("secret", "unused") with { IsPassword = true, Value = "private", Name = "private" }];
        var password = await Observe(new { mode = "tree" });
        Require(!password.GetRawText().Contains("private"), "password field escaped into UIA result");
        Reject(() => Prepare("element.invoke", new { elementId = "secret" }, view.LatestId), "password_element");
        controls = [Button("s9", "Same", "one") with { ParentId = "unlisted" }];
        await Observe(new { mode = "tree", selector = new { automationId = "one", ancestor = new { name = "Panel" } } });
        controls = [Button("s10", "Same", "one") with { ParentId = "another" }];
        var single = await Observe(new { mode = "tree", diffFrom = view.LatestId, selector = new { ancestor = new { name = "Panel" }, automationId = "one" } });
        Require(single.GetProperty("tree").Id("format") == "delta", "find result with an unlisted parent failed to match");
        var partialImage = await Observe(new { mode = "image", source = "window", clientOnly = true,
            crop = new { x = 100, y = 100, width = 840, height = 470 }, maxWidth = 400 });
        var cropped = partialImage.GetProperty("image");
        Point(cropped.GetProperty("sourceRect"), 140, 120);
        Require(cropped.GetProperty("width").GetInt32() == 400 && cropped.GetProperty("height").GetInt32() == 225, "crop or downscale failed");
        Point(Prepare("input.click", new { x = 200, y = 100 }, view.LatestId), 421, 241);
        Reject(() => Prepare("input.click", new { x = 800, y = 50, coordinateSpace = "client_pixels" }, view.LatestId), "outside_observation");
        changeDpi = true;
        await FailedRefresh("window_changed");
        changeDpi = false;
        interrupt = view.Invalidate;
        await FailedRefresh("stale_observation");
        interrupt = null;
        failImage = true;
        await FailedRefresh("capture_unavailable");
        int oldReads = reads;
        var fallback = await Observe(new { mode = "both" });
        Require(fallback.Id("mode") == "tree" && reads == oldReads + 2, "failed image exposed retired element references");
        failImage = false;
        failTree = true;
        var canvas = await Observe(new { mode = "auto" });
        Require(canvas.Id("mode") == "image" && !verifyCapture, "failed UIA did not yield screenshot");
        string damaged = canvas.GetProperty("image").GetProperty("path").GetString()!;
        File.WriteAllBytes(damaged, [1, 2, 3]);
        Reject(() => ComputerFiles.ReadImage(canvas.GetProperty("image")), "invalid_capture");
        var refreshed = await Observe(new { mode = "image", diffFrom = view.LatestId });
        Require(refreshed.GetProperty("diff").GetProperty("image").Id("status") == "full" &&
            ComputerFiles.ReadImage(refreshed.GetProperty("image")).SequenceEqual(update), "damaged baseline replaced current PNG");
        view.Dispose();
        Require(!Directory.Exists(dir), "private PNGs left behind");
        Reject(() => ComputerFiles.ReadImage(image), "attachment_expired");
        relay = true;
        using var relayed = new ComputerObservation(Guid.NewGuid().ToString("N"), Call, direct: false);
        await relayed.ObserveAsync(J(new { mode = "image" }), default);
    }
}
