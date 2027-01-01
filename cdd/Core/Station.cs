using System.Net;
using System.Text;
using System.Text.Json;
using OpenCvSharp;

namespace Studio;

public record Frame(string Name, string FovId, string Png, int Width, int Height, object? Camera = null)
{
    public string Id { get; } = "img_" + Guid.NewGuid().ToString("N");
    public static Frame From(Mat image, string name, string fov, object? camera = null)
    {
        if (image.Empty()) throw new ArgumentException("无法读取图片 " + name);
        return new(name, fov, Pixels.Png(image), image.Width, image.Height, camera);
    }
}
public record Batch(Config RoiConfig, string[] ImageIds);
public class Station
{
    public List<Frame> Gallery { get; } = [];
    public Frame? Current { get; private set; }
    public Recipe Recipe { get; set; } = new();
    public Box? Selection { get; set; }
    public Roi? Selected => Selection as Roi;
    public Run? Last { get; set; }
    public string Mode => Current?.Camera == null ? "offline_programming" : "online_camera";
    public Action? Updated;
    public Func<Frame>? CaptureForLighting { get; set; }

    private object ReadCameraFrame()
    {
        var capture = CaptureForLighting ?? throw new InvalidOperationException("请在 CCD 设置中开启“允许本机助手抓拍”。");
        var frame = capture();
        if (frame.Camera == null) throw new InvalidOperationException("未取得相机帧。");
        // Keep the programming image, previous inspection and gallery untouched.
        var transient = new Station { Recipe = Recipe, Selection = Selection };
        transient.Show(frame);
        return JsonSerializer.SerializeToElement(transient.Snapshot(), Recipe.Json);
    }

    private Fixture LocateFrame(Frame frame)
    {
        if (Recipe.Marks.Count == 0) return Fixture.Identity;
        if (Last?.Result.ImageId == frame.Id) return Last.Result.MarkResult;
        using var raw = Pixels.Decode(frame.Png);
        try { return Engine.Locate(raw, Recipe.Marks); }
        catch (Exception ex) when (ex is OpenCVException or ArgumentException or FormatException)
        {
            // A broken template must not prevent whole-frame exposure checks.
            return new(false, 0, 0, 0, 0);
        }
    }

    public void Show(Frame frame) { Current = frame; Last = null; }
    public Frame Require() => Current ?? throw new ArgumentException("请先取图");
    public Run Inspect(Frame frame, Roi? only = null)
    {
        using var raw = Pixels.Decode(frame.Png);
        return Engine.Inspect(raw, frame.Id, Recipe, only);
    }
    public object Snapshot()
    {
        var f = Require();
        return new
        {
            ok = true,
            error = (string?)null,
            work_mode = Mode,
            fov_id = f.FovId,
            fov_name = f.Name,
            image_id = f.Id,
            image_name = f.Name,
            image_width = f.Width,
            image_height = f.Height,
            raw_image_base64 = f.Png,
            result_overlay_base64 = Last?.Overlay,
            selected_roi_preproc_base64 = Last?.Processed.GetValueOrDefault(Selected?.RoiId ?? ""),
            camera_params = f.Camera,
            selected_roi_id = Selected?.RoiId,
            marks = Recipe.Marks.Select(m => new { m.MarkId, m.X, m.Y, m.W, m.H, m.SearchMargin, m.MinScore, has_template = m.Template != null }).ToArray(),
            rois = Recipe.Rois.Select(r => new { r.RoiId, r.X, r.Y, r.W, r.H, r.UseMarkFixture, r.CombineLogic, r.Preprocess, r.DetectAlgorithms }).ToArray(),
            sample_library = Gallery.Select(g => new { image_id = g.Id, image_name = g.Name, fov_id = g.FovId }).ToArray(),
            mark_result = LocateFrame(f),
            last_result = Last?.Result
        };
    }
    public object Handle(string route, string body)
    {
        if (route == "GET /api/health") return new { ok = true, app = "CcdVisionStudio", version = "1.1", work_mode = Mode };
        if (route == "GET /api/snapshot") return JsonSerializer.SerializeToElement(Snapshot(), Recipe.Json);
        if (route == "POST /api/lighting-frame") return ReadCameraFrame();
        var current = Require();
        Batch? batch = null;
        Config? config;
        if (route == "POST /api/run-batch")
        {
            batch = JsonSerializer.Deserialize<Batch>(body, Recipe.Json);
            if (batch?.ImageIds is not { Length: > 0 }) throw new ArgumentException("缺少 image_ids");
            config = batch.RoiConfig;
        }
        else if (route == "POST /api/apply-config") config = JsonSerializer.Deserialize<Config>(body, Recipe.Json);
        else throw new ArgumentException("无效路径");
        var frames = batch?.ImageIds.Select(id => Gallery.SingleOrDefault(f => f.Id == id) ?? throw new ArgumentException("样本不存在 " + id)).ToList();
        ArgumentNullException.ThrowIfNull(config);
        config.Apply(Recipe);
        var id = config.RoiId;
        Selection = Recipe.Rois.Single(r => r.RoiId == id);
        Last = null;
        List<object> results = [];
        if (frames != null) foreach (var f in frames)
            {
                var run = Inspect(f);
                var row = run.Result.RoiResults.Single(r => r.RoiId == id);
                results.Add(new { image_id = f.Id, image_name = f.Name, is_ok = row.IsOk, mark_matched = run.Result.MarkResult.Matched, roi_result = row, result_overlay_base64 = run.Overlay, roi_preproc_base64 = run.Processed.GetValueOrDefault(id) });
            }
        Last = Inspect(current); Updated?.Invoke();
        if (batch != null) return new { ok = true, error = (string?)null, roi_id = id, batch_results = results };
        return new { ok = true, error = (string?)null, roi_id = id, roi_result = Last.Result.RoiResults.Single(r => r.RoiId == id), last_result = Last.Result, result_overlay_base64 = Last.Overlay, roi_preproc_base64 = Last.Processed.GetValueOrDefault(id) };
    }
}

public sealed class LocalApi : IDisposable
{
    readonly HttpListener listener = new();
    public int Port { get; }
    public LocalApi(int port, Func<string, string, object> dispatch)
    {
        Port = port;
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        try { listener.Start(); } catch { listener.Close(); throw; }
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                try
                {
                    var ctx = await listener.GetContextAsync();
                    using var response = ctx.Response;
                    var req = ctx.Request;
                    response.KeepAlive = false;
                    response.Headers["Cache-Control"] = "no-store";
                    response.ContentType = "application/json; charset=utf-8";
                    byte[] data;
                    try
                    {
                        if (req.Headers["Origin"] is string origin && origin != $"http://127.0.0.1:{Port}") throw new ArgumentException("禁止跨域请求");
                        string body = "";
                        if (req.HttpMethod == "POST")
                        {
                            var buffer = new byte[1024 * 1024 + 1]; int count = 0;
                            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                            while (count < buffer.Length)
                            {
                                int read = await req.InputStream.ReadAsync(buffer.AsMemory(count), timeout.Token);
                                if (read == 0) break;
                                count += read;
                            }
                            if (count == buffer.Length) throw new ArgumentException("请求超过 1 MiB");
                            body = new UTF8Encoding(false, true).GetString(buffer, 0, count);
                        }
                        var value = dispatch(req.HttpMethod + " " + req.Url!.AbsolutePath, body);
                        data = JsonSerializer.SerializeToUtf8Bytes(value, Recipe.Json);
                    }
                    catch (Exception ex)
                    {
                        response.StatusCode = 400;
                        data = JsonSerializer.SerializeToUtf8Bytes(new { ok = false, error = ex.GetBaseException().Message });
                    }
                    response.ContentLength64 = data.Length;
                    await response.OutputStream.WriteAsync(data);
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException) { if (!listener.IsListening) break; }
            }
        });
    }
    public void Dispose() => listener.Close();
}
