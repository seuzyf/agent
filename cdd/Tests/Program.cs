using OpenCvSharp;
using Studio;
using System.Text.Json;
using System.Net.Http.Json;
using System.Net;
using System.Net.Sockets;

int checks = 0;
void Check(bool pass, string label)
{
    if (!pass) throw new Exception("FAIL " + label);
    Console.WriteLine("PASS " + label); checks++;
}
Console.WriteLine("OpenCV " + Cv2.GetVersionString());
using var raw = new Mat(120, 180, MatType.CV_8UC3, Scalar.Black);
Cv2.Rectangle(raw, new Rect(30, 30, 40, 45), Scalar.White, -1);
Cv2.Circle(raw, new(120, 72), 20, new Scalar(0, 0, 255), -1);
var roi = new Roi { RoiId = "ROI 1", Bounds = new(0, 0, 180, 120) };
var recipe = new Recipe { Rois = [roi] };
var png = Pixels.Png(raw);
foreach (var spec in Spec.All.Take(5))
{
    using var img = raw.Clone(); var op = spec.Create();
    op.Validate(true); Pixels.Process(img, op);
    Check(img.Size() == raw.Size() && img.Type() == raw.Type(), spec.Id);
}
using var gray = Pixels.Gray(raw);
foreach (var spec in Spec.All.Skip(5))
{
    var op = spec.Create(); op.Validate(false);
    roi.References[op.Id] = png;
    var result = Pixels.Run(raw, gray, roi, op);
    Console.WriteLine(result.Summary);
    var m = result.Metrics;
    Check(spec.Id switch
    {
        "bw_threshold_blob" => !result.IsOk && result.Detections.Single().Area == 1800,
        "bridge_span_detect" => result.IsOk,
        "gray_stats_presence" => !result.IsOk && Math.Abs(m["ratio"] - 1800d / 21600) < 1e-6,
        "hsv_color_extract" => !result.IsOk && m["ratio"] > .05,
        "ncc_template_match" or "shape_edge_match" => result.IsOk && m["score"] > .99,
        "edge_caliper_1d" => m["edge_px"] == 30,
        "line_pair_width" => m["width_px"] == 40,
        "circle_arc_fit" => result.IsOk && Math.Abs(m["radius"] - 20) < 2,
        "projection_profile" => result.IsOk,
        "local_dyn_threshold" => !result.IsOk,
        "texture_gradient_energy" => m["energy"] > 0,
        "golden_absdiff" => result.IsOk,
        _ => false
    }, spec.Id);
}
using (var changed = raw.Clone())
{
    Cv2.Rectangle(changed, new Rect(80, 20, 12, 12), Scalar.White, -1);
    var diff = Pixels.Run(changed, gray, roi, Spec.All[17].Create());
    Check(!diff.IsOk && diff.Detections.Single().Area == 144, "golden change");
}
var med = Spec.All[1].Create();
var blob = Spec.All[5].Create();
roi.DetectAlgorithms = [blob, Spec.All[6].Create()];
Check(!Engine.Inspect(raw, "x", recipe).Result.OverallOk, "AND");
roi.CombineLogic = "OR";
Check(Engine.Inspect(raw, "x", recipe).Result.OverallOk, "OR");
roi.References.Clear(); roi.DetectAlgorithms.Add(Spec.All[9].Create());
Check(!Engine.Inspect(raw, "x", recipe).Result.OverallOk, "missing reference fails closed");
roi.DetectAlgorithms = [blob];
roi.Bounds = new Rect(25, 25, 55, 60);
string Patch(Rect bounds) { using var patch = new Mat(raw, bounds); return Pixels.Png(patch); }
var m1 = new Mark { MarkId = "MARK 1", Bounds = new Rect(15, 15, 30, 30) };
m1.Template = Patch(m1.Bounds);
recipe.Marks.Add(m1);
using var shifted = new Mat(raw.Size(), raw.Type(), Scalar.Black);
using (var dst = new Mat(shifted, new Rect(8, 4, 172, 116)))
using (var src = new Mat(raw, new Rect(0, 0, 172, 116))) src.CopyTo(dst);
var run = Engine.Inspect(shifted, "shift", recipe);
Check(run.Result.MarkResult is { Matched: true, Dx: 8, Dy: 4 } && run.Result.RoiResults.Single().AlgorithmResults.Single().Detections.Single().X == 5, "fixture translation and crop");
var m2 = new Mark { MarkId = "MARK 2", Bounds = new Rect(100, 52, 40, 40) };
m2.Template = Patch(m2.Bounds); recipe.Marks.Add(m2);
using var rotated = new Mat();
using (var matrix = Cv2.GetRotationMatrix2D(new(90, 60), -4, 1)) Cv2.WarpAffine(raw, rotated, matrix, raw.Size());
var pose = Engine.Locate(rotated, recipe.Marks);
Console.WriteLine(pose);
Check(pose.Matched && Math.Abs(pose.AngleDeg - 4) < 1, "two marks rotation");
using (var crop = pose.Crop(rotated, roi))
{
    using var expected = new Mat(raw, roi.Bounds);
    Check(Cv2.Norm(crop, expected, NormTypes.L1) / crop.Total() / 3 < 15, "rotation corrected pixels");
}
using (var blank = new Mat(raw.Size(), raw.Type(), Scalar.Black))
{
    var miss = Engine.Inspect(blank, "miss", recipe);
    Check(!miss.Result.MarkResult.Matched && !miss.Result.OverallOk, "missing mark");
}
var station = new Station { Recipe = recipe, Selection = roi };
var first = Frame.From(raw, "a.png", "FOV 1"); var second = Frame.From(shifted, "b.png", "FOV 2");
station.Gallery.AddRange([first, second]); station.Show(first);
var other = new Roi { RoiId = "ROI 2", Bounds = new(5, 5, 10, 10), DetectAlgorithms = [blob] };
recipe.Rois.Add(other);
var saved = JsonSerializer.Serialize(recipe, Recipe.Json);
JsonSerializer.Deserialize<Recipe>(saved, Recipe.Json)!.Validate();
var cfg = new Config("1.0", roi.RoiId, "v1", true, "AND", [med], [Spec.All[6].Create()]);
using var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start();
int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
using var api = new LocalApi(port, station.Handle);
using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}/api/") };
var health = await http.GetFromJsonAsync<JsonElement>("health");
Check(health.GetProperty("work_mode").GetString() == "offline_programming", "health");
var json = JsonSerializer.Serialize(cfg, Recipe.Json);
foreach (var invalid in new[] { json.Replace("size\":3", "size\":4"), json.Replace("median_blur", "unknown"), json.Replace("thresh\":180", "thresh\":256"), json.Replace("ROI 1", "ROI 3") })
{
    var bad = await http.PostAsync("apply-config", new StringContent(invalid));
    Check(bad.StatusCode == HttpStatusCode.BadRequest && saved == JsonSerializer.Serialize(recipe, Recipe.Json), "invalid configuration atomic");
}
var apply = await http.PostAsJsonAsync("apply-config", cfg, Recipe.Json);
var answer = await apply.Content.ReadFromJsonAsync<JsonElement>(); Console.WriteLine(apply.StatusCode);
Check(apply.IsSuccessStatusCode && answer.GetProperty("roi_preproc_base64").GetString()!.StartsWith("iVBOR") && other.DetectAlgorithms.Single() == blob && roi.X == 25 && recipe.Marks.Count == 2, "apply config");
var batch = await http.PostAsJsonAsync("run-batch", new Batch(cfg, [second.Id, first.Id]), Recipe.Json);
var res = await batch.Content.ReadFromJsonAsync<JsonElement>();
var rows = res.GetProperty("batch_results");
Check(rows.GetArrayLength() == 2 && rows[0].GetProperty("image_id").GetString() == second.Id && rows[0].GetProperty("mark_matched").GetBoolean(), "batch in order");
var snap = await http.GetFromJsonAsync<JsonElement>("snapshot");
Check(snap.GetProperty("raw_image_base64").GetString() == png && snap.GetProperty("last_result").GetProperty("image_id").GetString() == first.Id && snap.GetProperty("result_overlay_base64").GetString() != png, "snapshot original restored");
Check(!snap.GetProperty("marks")[0].TryGetProperty("template", out _) && !snap.GetProperty("rois")[0].TryGetProperty("references", out _) && snap.GetProperty("selected_roi_preproc_base64").GetString()!.StartsWith("iVBOR"), "snapshot contract");
Console.WriteLine($"{checks} checks passed");
if (args.Length == 1) Examples.Generate(args[0]);
