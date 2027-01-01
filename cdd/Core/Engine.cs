using OpenCvSharp;
using System.Diagnostics;
namespace Studio;

public record Fixture(bool Matched, double Dx, double Dy, double AngleDeg, double Score)
{
    public static Fixture Identity => new(true, 0, 0, 0, 1);
    [System.Text.Json.Serialization.JsonIgnore] public double C => Math.Cos(AngleDeg * Math.PI / 180);
    [System.Text.Json.Serialization.JsonIgnore] public double S => Math.Sin(AngleDeg * Math.PI / 180);
    public Point Map(Point p) => new((int)Math.Round(C * p.X - S * p.Y + Dx), (int)Math.Round(S * p.X + C * p.Y + Dy));
    public Point[] Outline(Box box) => Pixels.Corners(box.Bounds).Select(Map).ToArray();
    public Mat Crop(Mat image, Box box)
    {
        if (!Matched) throw new ArgumentException("Mark 失配");
        if (Outline(box).Any(p => p.X < 0 || p.X >= image.Width || p.Y < 0 || p.Y >= image.Height)) throw new ArgumentException("检测框越界");
        using var matrix = Mat.FromArray(new double[,] { { C, -S, C * box.X - S * box.Y + Dx }, { S, C, S * box.X + C * box.Y + Dy } });
        var output = new Mat();
        Cv2.WarpAffine(image, output, matrix, new(box.W, box.H), InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap, BorderTypes.Replicate);
        return output;
    }
}
public record RoiResult(string RoiId, bool IsOk, double ElapsedMs, List<AlgorithmResult> AlgorithmResults);
public record LastResult(string ImageId, bool OverallOk, double TotalMs, Fixture MarkResult, List<RoiResult> RoiResults);
public record Run(LastResult Result, string Overlay, Dictionary<string, string> Processed);
public static class Engine
{
    public static readonly Scalar Green = new(153, 212, 89), Red = new(99, 99, 255), Amber = new(0, 148, 229);
    public static Fixture Locate(Mat raw, List<Mark> marks)
    {
        if (marks.Count == 0) return Fixture.Identity;
        var pairs = new List<(Point a, Point b)>(); double score = 1;
        foreach (var mark in marks)
        {
            using var patch = Pixels.Decode(mark.Template!);
            int m = mark.SearchMargin;
            var window = new Rect(mark.X - m, mark.Y - m, mark.W + 2 * m, mark.H + 2 * m).Intersect(new Rect(0, 0, raw.Width, raw.Height));
            if (patch.Width != mark.W || patch.Height != mark.H || window.Width < mark.W || window.Height < mark.H) return new(false, 0, 0, 0, 0);
            Cv2.MeanStdDev(patch, out _, out Scalar sd);
            if (sd.Val0 + sd.Val1 + sd.Val2 < .001) return new(false, 0, 0, 0, 0);
            using var search = new Mat(raw, window); using var map = new Mat();
            Cv2.MatchTemplate(search, patch, map, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(map, out _, out double max, out _, out Point p);
            score = Math.Min(max, score);
            if (max < mark.MinScore) return new(false, 0, 0, 0, score);
            pairs.Add((mark.Center, new(window.X + p.X + mark.W / 2, window.Y + p.Y + mark.H / 2)));
        }
        double rad = 0;
        if (pairs.Count == 2)
        {
            var u = pairs[1].a - pairs[0].a; var v = pairs[1].b - pairs[0].b;
            if (u == default || v == default) return new(false, 0, 0, 0, score);
            rad = Math.Atan2(v.Y, v.X) - Math.Atan2(u.Y, u.X);
            rad = Math.IEEERemainder(rad, 2 * Math.PI);
        }
        return new(true, pairs.Average(p => p.b.X - Math.Cos(rad) * p.a.X + Math.Sin(rad) * p.a.Y),
            pairs.Average(p => p.b.Y - Math.Sin(rad) * p.a.X - Math.Cos(rad) * p.a.Y), rad * 180 / Math.PI, score);
    }
    public static Run Inspect(Mat raw, string imageId, Recipe recipe, Roi? only = null)
    {
        var timer = Stopwatch.StartNew();
        using var overlay = raw.Clone();
        Fixture fixture;
        try { fixture = Locate(raw, recipe.Marks); } catch { fixture = new(false, 0, 0, 0, 0); }
        foreach (var mark in recipe.Marks)
        {
            Cv2.Polylines(overlay, new[] { fixture.Outline(mark) }, true, Amber, 2);
            Cv2.DrawMarker(overlay, fixture.Map(mark.Center), Amber, MarkerTypes.Cross, 20, 2);
            Cv2.PutText(overlay, mark.MarkId, fixture.Map(new(mark.X, mark.Y)), HersheyFonts.HersheySimplex, .5, Amber);
        }
        List<RoiResult> rows = []; Dictionary<string, string> processed = [];
        foreach (var roi in recipe.Rois.Where(r => only == null || r == only))
        {
            var clock = Stopwatch.StartNew();
            var pose = roi.UseMarkFixture ? fixture : Fixture.Identity;
            List<AlgorithmResult> entries = [];
            void Error(Op? op, string msg) => entries.Add(new(op?.Id ?? "", op?.UiName ?? "检测框", false, msg, new(), []) { Error = true });
            Op? active = null;
            try
            {
                using var crop = pose.Crop(raw, roi);
                foreach (var op in roi.Preprocess) { active = op; op.Validate(true); Pixels.Process(crop, op); }
                active = null;
                processed[roi.RoiId] = Pixels.Png(crop);
                using var gray = Pixels.Gray(crop);
                if (roi.DetectAlgorithms.Count == 0) Error(null, "未配置检测算子");
                foreach (var op in roi.DetectAlgorithms)
                {
                    try { op.Validate(false); entries.Add(Pixels.Run(crop, gray, roi, op)); }
                    catch (Exception e) { Error(op, e.Message); }
                }
            }
            catch (Exception e) { Error(active, e.Message); }
            bool ok = fixture.Matched && !entries.Any(a => a.Error) && (roi.CombineLogic == "AND" ? entries.All(a => a.IsOk) : entries.Any(a => a.IsOk));
            rows.Add(new(roi.RoiId, ok, clock.Elapsed.TotalMilliseconds, entries));
            foreach (var a in entries)
                foreach (var path in a.Paths)
                {
                    var points = path.Select(p => pose.Map(new(p.X + roi.X, p.Y + roi.Y))).ToArray();
                    Cv2.Polylines(overlay, new[] { points }, true, a.IsOk ? Green : Red, 2);
                }
            var color = ok ? Green : Red;
            Cv2.Polylines(overlay, new[] { pose.Outline(roi) }, true, color, 2);
            Cv2.PutText(overlay, roi.RoiId + (ok ? " OK" : " NG"), pose.Map(new(roi.X, roi.Y + 16)), HersheyFonts.HersheySimplex, .5, color, 1);
        }
        bool pass = fixture.Matched && rows.Count > 0 && rows.All(r => r.IsOk);
        Cv2.PutText(overlay, pass ? "OK" : "NG", new(8, 24), HersheyFonts.HersheySimplex, .8, pass ? Green : Red, 2);
        return new(new(imageId, pass, timer.Elapsed.TotalMilliseconds, fixture, rows), Pixels.Png(overlay), processed);
    }
}
