#if STUDIO_INTEGRATION
using VisionAiCopilot.Core;
using System.Text.Json;
using OpenCvSharp;
using Studio;
using System.Globalization;

static class LightingKit
{
    public static async Task Verify(string dir, bool live)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var processor = new RoiImageProcessor();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var ai = new AiClient(http);
        var settings = new AppSettings { Provider = Protocol.Gemini, Model = Protocol.GeminiModels[0] };
        var csv = new List<string> { "file,roi,x,y,w,h,mean,std,p5,p50,p95,otsu,over_percent,under_percent,lap_var,noise,inspection" };
        string PathFor(string filename) => Path.Combine(dir, filename);
        string Save(string name, Recipe recipe)
        {
            recipe.Validate();
            var file = PathFor($"Recipes/{name}.json");
            File.WriteAllText(file, JsonSerializer.Serialize(recipe, new JsonSerializerOptions(Recipe.Json) { WriteIndented = true }));
            return file;
        }
        var op = Spec.All.Single(x => x.Id == "bridge_span_detect").Create();
        op.Params["bright_thresh"] = 120d;
        op.Params["min_bridge_width"] = 4d;
        op.Params["min_bridge_ratio"] = .22;
        var lighting = new Recipe { Rois = [new Roi { RoiId = "ROI 1", Bounds = new(308, 866, 234, 80), UseMarkFixture = false, DetectAlgorithms = [op] }] };
        string config = Save("Lighting", lighting);
        var runs = new List<(string file, string recipe)>();
        foreach (var f in Directory.GetFiles(PathFor("Lighting"), "*.png").Order()) runs.Add((f, config));
        for (int i = 1; i <= 4; i++)
        {
            string id = "pcb" + i;
            using var mask = Cv2.ImRead(PathFor($"Masks/{id}-defect-mask.png"), ImreadModes.Grayscale);
            var roi = Cv2.BoundingRect(mask);
            roi = new Rect(roi.X - 4, roi.Y - 4, roi.Width + 8, roi.Height + 8).Intersect(new Rect(0, 0, mask.Width, mask.Height));
            var diff = Spec.All.Single(x => x.Id == "golden_absdiff").Create();
            diff.Params["diff_thresh"] = 48d;
            diff.Params["min_diff_area"] = 8d;
            string ok = PathFor($"VisA/{id}-normal.png");
            using var normal = Cv2.ImRead(ok);
            using var reference = new Mat(normal, roi);
            string program = Save(id, new Recipe
            {
                Rois = [new Roi{RoiId="ROI 1",Bounds=roi,UseMarkFixture=false,
                DetectAlgorithms=[diff],References={{diff.Id,Pixels.Png(reference)}}}]
            });
            runs.Add((ok, program)); runs.Add((PathFor($"VisA/{id}-defect.png"), program));
        }
        foreach (var (file, recipe) in runs)
        {
            var station = new Station { Recipe = JsonSerializer.Deserialize<Recipe>(File.ReadAllText(recipe), Recipe.Json)! };
            using var image = Cv2.ImRead(file);
            var name = Path.GetFileName(file);
            station.Show(Frame.From(image, name, "FOV 1"));
            station.Selection = station.Recipe.Rois[0];
            station.Last = station.Inspect(station.Require());
            var snap = JsonSerializer.Deserialize<SnapshotResponse>(JsonSerializer.Serialize(station.Snapshot(), Recipe.Json), JsonDefaults.Options)!;
            var r = snap.Rois.Single();
            var analysis = processor.Analyze(image, r, snap.LastResult);
            using var crop = analysis.Crop;
            var m = analysis.Metrics;
            var result = station.Last.Result.OverallOk ? "OK" : "NG";
            if (recipe != config && (result == "OK") != name.Contains("normal")) throw new Exception($"Unexpected result: {name} {result}");
            var line = $"{name},ROI 1,{r.X},{r.Y},{r.Width},{r.Height},{m.Mean:F2},{m.StandardDeviation:F2},{m.P5:F2},{m.P50:F2},{m.P95:F2},{m.OtsuThreshold},{100 * m.OverexposedRatio:F2},{100 * m.UnderexposedRatio:F2},{m.LaplacianVariance:F2},{m.HighFrequencyNoiseEstimate:F2},{result}";
            Console.WriteLine(line);
            csv.Add(line);
            if (live && recipe == config)
            {
                var advice = await ai.LightingAsync(settings, snap, analysis);
                File.WriteAllText(PathFor(name + ".advice.json"), JsonSerializer.Serialize(advice, JsonDefaults.Options));
                Console.WriteLine(advice.ImagingStatus);
            }
        }
        File.WriteAllLines(PathFor("measurements.csv"), csv);
    }
}
#endif
