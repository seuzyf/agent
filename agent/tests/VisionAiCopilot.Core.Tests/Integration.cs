using System.Net;
using System.Text.Json;
using VisionAiCopilot.Core;
using OpenCvSharp;
static class Integration
{
    static void Check(bool pass, string test)
    {
        if (!pass) throw new Exception(test);
        Console.WriteLine("   verified " + test);
    }
    public static void ModelRequest()
    {
        var settings = new AppSettings { BaseUrl = "http://127.0.0.1:11434/v1", Port = 18080, Model = "test" };
        Check(settings.VisionUrl == "http://127.0.0.1:18080" && AiClient.Endpoint(settings).Port == 11434, "independent ports");
        using var mat = new Mat(84, 90, MatType.CV_8UC3, new Scalar(79, 82, 103));
        var roi = new RoiDefinition { RoiId = "ROI 1", X = 9, Y = 8, Width = 40, Height = 14 };
        var snapshot = new SnapshotResponse { RawImageBase64 = Convert.ToBase64String(mat.ImEncode(".png")) };
        var analysis = new RoiImageProcessor().Analyze(mat, roi);
        using var crop = analysis.Crop;
        using var http = new HttpClient(new RoutingHandler(request =>
        {
            var data = request.Content!.ReadAsStringAsync().Result;
            using var body = JsonDocument.Parse(data);
            var messages = body.RootElement.GetProperty("messages");
            Check(messages[1].GetProperty("content").GetString() == "检测亮斑", "user goal");
            var payload = messages[2].GetProperty("content");
            Check(!payload[0].GetProperty("text").GetString()!.Contains("base64") && !data.Contains(snapshot.RawImageBase64)
                && payload[2].GetProperty("image_url").GetProperty("url").GetString()!.EndsWith(crop.Base64Png), "cropped image only");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "{\"assistant_message\":\"ok\"}" } } } })) };
        }));
        var reply = new AiClient(http).RequestRoiAsync(settings, snapshot, roi, analysis, false, [], history: [new("user", "检测亮斑")]).GetAwaiter().GetResult();
        Check(reply.AssistantMessage == "ok", "model response parser");
    }
#if STUDIO_INTEGRATION
    public static async Task CcdAsync()
    {
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start(); var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        var station = new Studio.Station();
        using var api = new Studio.LocalApi(port, station.Handle);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        var settings = new AppSettings { Port = port, BaseUrl = "https://example.invalid/v1", Model = "unused" };
        var client = new VisionHttpClient(http, () => settings.VisionUrl);
        Check((await client.GetHealthAsync()).App == "CcdVisionStudio", "CCD health with unrelated model URL");
        try { await client.GetSnapshotAsync(); throw new Exception("expected no image"); }
        catch (HttpRequestException e) { Check(e.StatusCode == HttpStatusCode.BadRequest && e.Message.Contains("拍照取图"), "connected without image"); }
        var dir = Path.Combine(AppContext.BaseDirectory, "Examples");
        foreach (var file in Directory.GetFiles(dir, "*.png").Order())
        {
            using var image = Cv2.ImRead(file);
            station.Gallery.Add(Studio.Frame.From(image, Path.GetFileName(file), "FOV 1"));
        }
        int grabs = 0;
        Studio.Frame Capture()
        {
            var sample = station.Gallery[grabs++];
            using var image = Studio.Pixels.Decode(sample.Png);
            return Studio.Frame.From(image, "camera", "FOV 1", new { device_index = 0, exposure = -4 });
        }
        station.CaptureForLighting = Capture;
        var first = await client.GetLightingAsync(true);
        Check(first.Snapshot.WorkMode == "online_camera" && station.Current == null, "camera without fixed image");
        station.CaptureForLighting = null;
        station.Show(station.Gallery[0]);
        var global = await client.GetSnapshotAsync();
        Check(global.Rois.Count == 0 && global.ImageWidth == 1000, "snapshot before drawing");
        station.Recipe = JsonSerializer.Deserialize<Studio.Recipe>(File.ReadAllText(Path.Combine(dir, "program.json")), Studio.Recipe.Json)!;
        station.Selection = station.Recipe.Rois[0];
        station.Show(station.Gallery[1]);
        var untested = await client.GetLightingAsync(false);
        Check(untested.MarkResult?.Matched == true && station.Last == null, "fixed frame located without inspection");
        station.Show(station.Gallery[3]);
        var missingMark = await client.GetLightingAsync(false);
        try { missingMark.Analyze("ROI 1"); throw new Exception("accepted unlocated ROI"); }
        catch (InvalidDataException e) { Check(e.Message.Contains("Mark"), "unlocated ROI blocked, full image available"); }
        station.Show(station.Gallery[2]);
        station.Last = station.Inspect(station.Require());
        var snap = await client.GetSnapshotAsync();
        var roi = snap.Rois.Single(r => r.RoiId == snap.SelectedRoiId);
        Check(roi.Width == 682 && roi.Height == 212 && snap.Marks[0].Id == "MARK 1" && snap.LastResult?.MarkResult?.Matched == true, "w/h, Mark and selected ROI");
        var processor = new RoiImageProcessor();
        using var raw = processor.DecodePng(snap.RawImageBase64);
        var analysis = processor.Analyze(raw, roi, snap.LastResult);
        using var crop = analysis.Crop;
        Check(analysis.Metrics.PixelCount == 682 * 212 && analysis.Metrics.Targets.Single().AreaPx > 300, "144584 pixels and measured blob area");
        var still = await client.GetLightingAsync(false);
        var last = station.Last;
        Check(still.Snapshot.ImageId == snap.ImageId && still.Snapshot.RawImageBase64 == snap.RawImageBase64, "fixed CCD frame");
        try { await client.GetLightingAsync(true); throw new Exception("camera permission ignored"); }
        catch (HttpRequestException e) { Check(e.Message.Contains("允许本机助手抓拍"), "camera opt-in required"); }
        grabs = 0;
        station.CaptureForLighting = Capture;
        var live = await client.GetLightingAsync(true);
        var rotated = await client.GetLightingAsync(true);
        Check(grabs == 2 && live.Snapshot.ImageId != rotated.Snapshot.ImageId &&
            live.Snapshot.RawImageBase64 != rotated.Snapshot.RawImageBase64 &&
            rotated.Snapshot.CameraParams?.GetProperty("exposure").GetInt32() == -4 &&
            rotated.Snapshot.LastResult == null && string.IsNullOrEmpty(rotated.Snapshot.ResultOverlayBase64) &&
            rotated.MarkResult?.Matched == true, "fresh frames with camera data and no stale results");
        var lighting = rotated.Analyze(roi.RoiId);
        using var lightingCrop = lighting.Crop;
        Check(lighting.Metrics.PixelCount == 682 * 212, "lighting ROI with current Mark");
        station.CaptureForLighting = () => throw new IOException("camera disconnected");
        try { await client.GetLightingAsync(true); throw new Exception("stale camera fallback"); }
        catch (HttpRequestException e) { Check(e.Message.Contains("camera disconnected"), "disconnected camera refuses stale frame"); }
        station.CaptureForLighting = null;
        var after = (await client.GetLightingAsync(false)).Snapshot;
        Check(after.ImageId == snap.ImageId && ReferenceEquals(station.Last, last) &&
            after.SelectedRoiId == snap.SelectedRoiId && after.SampleLibrary.Count == snap.SampleLibrary.Count,
            "fixed frame, selection, inspection and gallery preserved");
        var cfg = JsonSerializer.Deserialize<RoiConfig>(File.ReadAllText(Path.Combine(dir, "roi_config.json")), JsonDefaults.Options)!;
        var trials = new CcdTrials(client);
        SampleExpectation Expected(string id, bool ok) => new() { ImageId = id, ImageName = id, ExpectedIsOk = ok };
        var res = await trials.ExecuteAsync(snap, cfg, [Expected(snap.ImageId, false)]);
        using var overlay = processor.DecodePng(res[0].ResultOverlayBase64!);
        Check(res[0].Matches && overlay.Width == 818 && overlay.Height == 254, "NG with local result crop");
        var rows = await trials.ExecuteAsync(snap, cfg, snap.SampleLibrary.Take(3).Select((s, i) => Expected(s.ImageId, i < 2)).ToArray());
        Check(rows.Count == 3 && rows.All(r => r.Matches), "batch with metadata-only library");
        try { await trials.ExecuteAsync(snap, cfg, [Expected(snap.SampleLibrary[3].ImageId, false)]); throw new Exception("accepted Mark NG"); }
        catch (InvalidDataException e) { Check(e.Message.Contains("Mark"), "Mark failure excluded"); }
        station.Show(Studio.Frame.From(raw, "capture", "FOV 1", new { device_index = 0 }));
        var online = await client.GetSnapshotAsync();
        var mixed = await trials.ExecuteAsync(online, cfg, [Expected(online.ImageId, false), Expected(snap.SampleLibrary[0].ImageId, true)]);
        Check(online.WorkMode == "online_camera" && mixed.All(r => r.Matches), "unsaved capture plus gallery");
        cfg.DetectAlgorithms.Clear();
        try { await trials.ExecuteAsync(online, cfg, [Expected(online.ImageId, false)]); throw new Exception("accepted invalid config"); }
        catch (HttpRequestException e) { Check(e.StatusCode == HttpStatusCode.BadRequest, "HTTP 400 never counted as NG"); }
    }
#endif
}
