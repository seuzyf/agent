using OpenCvSharp;
using Studio;
using System.Text.Json;

static class Examples
{
    public static void Generate(string path)
    {
        Directory.CreateDirectory(path);
        using var board = new Mat(600, 1000, MatType.CV_8UC3, new Scalar(26, 27, 28));
        var metal = new Scalar(160, 166, 168);
        var dark = new Scalar(32, 34, 36);
        Cv2.Rectangle(board, new Rect(56, 48, 888, 504), new Scalar(58, 60, 62), -1);
        foreach (int x in new[] { 110, 890 })
        {
            Cv2.Circle(board, new(x, 110), 29, metal, -1);
            Cv2.Circle(board, new(x, 110), 17, dark, -1);
            Cv2.Circle(board, new(x, 110), 7, Scalar.White, -1);
            Cv2.Line(board, new(x, 72), new(x, 100), Scalar.White, 4);
        }
        for (int i = 0; i < 8; i++)
        {
            Cv2.Rectangle(board, new Rect(184 + i * 82, 214, 54, 165), metal, -1);
            Cv2.Rectangle(board, new Rect(188 + i * 82, 219, 46, 155), new Scalar(197, 201, 205), -1);
        }
        Cv2.PutText(board, "S-08   /   01", new(175, 480), HersheyFonts.HersheySimplex, 1, metal, 2);
        var recipe = new Recipe();
        foreach (int x in new[] { 110, 890 })
        {
            var mark = new Mark { MarkId = "MARK " + (recipe.Marks.Count + 1), Bounds = new Rect(x - 40, 70, 80, 80) };
            using var template = new Mat(board, mark.Bounds); mark.Template = Pixels.Png(template); recipe.Marks.Add(mark);
        }
        var op = Spec.All[5].Create();
        op.Params["thresh_min"] = 230d;
        var roi = new Roi { RoiId = "ROI 1", Bounds = new Rect(162, 188, 682, 212), Preprocess = [Spec.All[1].Create()], DetectAlgorithms = [op] };
        recipe.Rois.Add(roi);
        var gap = new Roi { RoiId = "ROI 2", Bounds = new Rect(175, 277, 80, 25), DetectAlgorithms = [Spec.All[12].Create()] };
        gap.DetectAlgorithms[0].Params["min_width_px"] = 50d;
        gap.DetectAlgorithms[0].Params["max_width_px"] = 58d;
        recipe.Rois.Add(gap);
        var options = new JsonSerializerOptions(Recipe.Json) { WriteIndented = true };
        File.WriteAllText(Path.Combine(path, "program.json"), JsonSerializer.Serialize(recipe, options));
        File.WriteAllText(Path.Combine(path, "roi_config.json"), JsonSerializer.Serialize(new Config("1.0", roi.RoiId, "v1", true, "AND", roi.Preprocess, roi.DetectAlgorithms), options));
        var loaded = JsonSerializer.Deserialize<Recipe>(File.ReadAllText(Path.Combine(path, "program.json")), Recipe.Json)!;
        loaded.Validate();
        void Sample(Mat img, string name, bool ok, bool match = true)
        {
            var file = Path.Combine(path, name + ".png");
            File.WriteAllBytes(file, img.ImEncode(".png"));
            using var input = Cv2.ImDecode(File.ReadAllBytes(file), ImreadModes.Color);
            var r = Engine.Inspect(input, name, loaded).Result;
            if (r.OverallOk != ok || r.MarkResult.Matched != match || (!ok && match && (r.RoiResults[0].IsOk || !r.RoiResults[1].IsOk))) throw new Exception(name);
            Console.WriteLine("Verified " + name);
        }
        Sample(board, "01_OK", true);
        using var shifted = new Mat(); using var transform = Cv2.GetRotationMatrix2D(new(500, 300), -2, 1);
        Cv2.WarpAffine(board, shifted, transform, board.Size());
        Sample(shifted, "02_OK_rotated", true);
        Cv2.Circle(shifted, new(485, 289), 12, Scalar.White, -1);
        Sample(shifted, "03_NG_blob", false);
        Cv2.Rectangle(shifted, new Rect(45, 40, 140, 140), dark, -1);
        Sample(shifted, "04_NG_mark", false, false);
    }
}
