using OpenCvSharp;
namespace Studio;

public record Detection(double Area, int X, int Y, int W, int H, double AspectRatio, double MeanGray, double Score);
public record AlgorithmResult(string Id, string UiName, bool IsOk, string Summary, Dictionary<string, double> Metrics, List<Detection> Detections)
{
    [System.Text.Json.Serialization.JsonIgnore] public List<Point[]> Paths { get; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public bool Error { get; init; }
}
public static class Pixels
{
    public static string Png(Mat m) => Convert.ToBase64String(m.ImEncode(".png"));
    public static Mat Decode(string png) => Cv2.ImDecode(Convert.FromBase64String(png), ImreadModes.Color);
    public static Mat Gray(Mat src)
    {
        var g = new Mat(); Cv2.CvtColor(src, g, ColorConversionCodes.BGR2GRAY); return g;
    }
    public static void Process(Mat src, Op op)
    {
        var k = op.Params.ContainsKey("kernel_size") ? op.I("kernel_size") : 0;
        switch (op.Id)
        {
            case "gaussian_blur": Cv2.GaussianBlur(src, src, new(k, k), 0); break;
            case "median_blur": Cv2.MedianBlur(src, src, k); break;
            case "morph_tophat_blackhat":
                using (var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new(k, k)))
                    Cv2.MorphologyEx(src, src, op.S("mode") == "tophat" ? MorphTypes.TopHat : MorphTypes.BlackHat, kernel);
                break;
            case "clahe_enhance":
                int tile = op.I("tile_size");
                using (var lab = new Mat())
                using (var l = new Mat())
                using (var clahe = Cv2.CreateCLAHE(op.D("clip_limit"), new(tile, tile)))
                {
                    Cv2.CvtColor(src, lab, ColorConversionCodes.BGR2Lab);
                    Cv2.ExtractChannel(lab, l, 0); clahe.Apply(l, l); Cv2.InsertChannel(l, lab, 0);
                    Cv2.CvtColor(lab, src, ColorConversionCodes.Lab2BGR);
                }
                break;
            case "gamma_contrast":
                using (var lut = new Mat(1, 256, MatType.CV_8UC1))
                {
                    double gamma = op.D("gamma"), gain = op.D("gain");
                    for (int i = 0; i < 256; i++) lut.Set(0, i, (byte)Math.Clamp(Math.Round(255 * gain * Math.Pow(i / 255d, gamma)), 0, 255));
                    Cv2.LUT(src, lut, src);
                }
                break;
            default: throw new ArgumentException(op.Id);
        }
    }
    public static Point[] Corners(Rect r) => [new(r.Left, r.Top), new(r.Right - 1, r.Top), new(r.Right - 1, r.Bottom - 1), new(r.Left, r.Bottom - 1)];
    static double[] Profile(Mat g, bool vertical)
    {
        using var reduced = new Mat();
        Cv2.Reduce(g, reduced, vertical ? ReduceDimension.Column : ReduceDimension.Row, ReduceTypes.Avg, MatType.CV_64F);
        reduced.GetArray(out double[] data); return data;
    }
    public static AlgorithmResult Run(Mat src, Mat g, Roi roi, Op op)
    {
        var result = new AlgorithmResult(op.Id, op.Spec.Name, false, "", new(), []);
        var metrics = result.Metrics;
        int w = g.Width, h = g.Height;
        int I(string key) => op.I(key);
        double D(string key) => op.D(key);
        string S(string key) => op.S(key);
        using var mask = new Mat();
        using var tmp = new Mat();
        void Add(Rect r, double score = 1, Point[]? path = null, double? area = null, double? mean = null)
        {
            r = r.Intersect(new Rect(0, 0, w, h));
            if (r.Width <= 0 || r.Height <= 0) return;
            using var patch = new Mat(g, r);
            result.Detections.Add(new(area ?? r.Width * (double)r.Height, r.X, r.Y, r.Width, r.Height, Math.Max(r.Width, r.Height) / (double)Math.Min(r.Width, r.Height), mean ?? Cv2.Mean(patch).Val0, score));
            result.Paths.Add(path ?? Corners(r));
        }
        AlgorithmResult Finish(bool pass, string msg)
        {
            metrics["count"] = result.Detections.Count;
            return result with { IsOk = pass, Summary = msg };
        }
        AlgorithmResult Blobs(Func<Rect, int, bool> accept)
        {
            using var labels = new Mat(); using var stats = new Mat(); using var centers = new Mat();
            int n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centers);
            using var component = new Mat();
            for (int j = 1; j < n; j++)
            {
                int Stat(int i) => stats.At<int>(j, i);
                var r = new Rect(Stat(0), Stat(1), Stat(2), Stat(3));
                if (!accept(r, Stat(4))) continue;
                using var region = new Mat(labels, r);
                Cv2.InRange(region, new Scalar(j), new Scalar(j), component);
                using var pixels = new Mat(g, r);
                var mean = Cv2.Mean(pixels, component).Val0;
                Cv2.FindContours(component, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple, new Point(r.X, r.Y));
                Add(r, 1, contours.FirstOrDefault(), Stat(4), mean);
            }
            return Finish(result.Detections.Count == 0, $"检出 {result.Detections.Count} 个连通域");
        }
        switch (op.Id)
        {
            case "bw_threshold_blob":
                {
                    Cv2.InRange(g, new Scalar(I("thresh_min")), new Scalar(I("thresh_max")), mask);
                    if (S("polarity") == "black_obj") Cv2.BitwiseNot(mask, mask);
                    int k = I("morph_open_size");
                    if (k > 0) { using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new(k, k)); Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel); }
                    return Blobs((r, a) => a >= I("min_area") && a <= I("max_area") && Math.Max(r.Width, r.Height) >= D("min_aspect_ratio") * Math.Min(r.Width, r.Height));
                }
            case "bridge_span_detect":
                {
                    Cv2.InRange(g, new Scalar(I("bright_thresh")), new Scalar(255), mask);
                    bool hor = S("scan_axis") == "horizontal";
                    return Blobs((r, a) =>
                    {
                        int span = hor ? r.Width : r.Height;
                        return span >= D("min_bridge_ratio") * (hor ? w : h) && a >= I("min_bridge_width") * span;
                    });
                }
            case "gray_stats_presence":
            case "hsv_color_extract":
                {
                    bool gray = op.Id == "gray_stats_presence";
                    if (gray) Cv2.InRange(g, new Scalar(I("target_min_gray")), new Scalar(I("target_max_gray")), mask);
                    else
                    {
                        Cv2.CvtColor(src, tmp, ColorConversionCodes.BGR2HSV);
                        Cv2.InRange(tmp, new Scalar(I("h_min"), I("s_min"), I("v_min")), new Scalar(I("h_max"), 255, 255), mask);
                    }
                    var ratio = metrics["ratio"] = Cv2.CountNonZero(mask) / (double)g.Total();
                    metrics["mean_gray"] = Cv2.Mean(g).Val0;
                    bool ok = gray ? ratio >= D("min_pixel_ratio") && ratio <= D("max_pixel_ratio") : ratio >= D("min_area_ratio");
                    if (!ok) Add(new(0, 0, w, h), ratio);
                    return Finish(ok, $"占比 {ratio:P2}");
                }
            case "shape_edge_match":
            case "golden_absdiff":
            case "ncc_template_match":
                {
                    if (!roi.References.TryGetValue(op.Id, out var png)) throw new ArgumentException("请先设定模板或金板");
                    using var reference = Decode(png);
                    if (reference.Size() != src.Size()) throw new ArgumentException("请重新设定模板尺寸");
                    foreach (var filter in roi.Preprocess) Process(reference, filter);
                    using var target = Gray(reference);
                    if (op.Id == "golden_absdiff")
                    {
                        Cv2.Absdiff(src, reference, tmp);
                        using var channel = new Mat();
                        Cv2.ExtractChannel(tmp, mask, 0);
                        for (int i = 1; i < 3; i++) { Cv2.ExtractChannel(tmp, channel, i); Cv2.Max(mask, channel, mask); }
                        Cv2.Threshold(mask, mask, I("diff_thresh"), 255, ThresholdTypes.Binary);
                        return Blobs((_, a) => a >= I("min_diff_area"));
                    }
                    bool edge = op.Id == "shape_edge_match";
                    int pad = edge ? 0 : I("max_offset_px"), range = I("angle_range");
                    if (edge)
                    {
                        int t = I("contrast_thresh"); Cv2.Canny(g, tmp, t, t * 2); Cv2.Canny(target, target, t, t * 2);
                    }
                    else g.CopyTo(tmp);
                    Cv2.MeanStdDev(target, out _, out Scalar sd);
                    if (sd.Val0 < .001) throw new ArgumentException("模板缺少纹理");
                    Cv2.CopyMakeBorder(tmp, mask, pad, pad, pad, pad, BorderTypes.Reflect101);
                    using var rotated = new Mat(); using var scores = new Mat();
                    double best = -2; int angle = 0; Point offset = default;
                    for (int a = -range; a <= range; a++)
                    {
                        using var m = Cv2.GetRotationMatrix2D(new((w - 1) / 2f, (h - 1) / 2f), a, 1);
                        Cv2.WarpAffine(target, rotated, m, g.Size(), borderMode: BorderTypes.Reflect101);
                        Cv2.MatchTemplate(mask, rotated, scores, TemplateMatchModes.CCoeffNormed);
                        Cv2.MinMaxLoc(scores, out _, out double max, out _, out Point p);
                        if (max > best) { best = max; angle = a; offset = new(p.X - pad, p.Y - pad); }
                    }
                    metrics["score"] = best; metrics["angle_deg"] = angle; metrics["dx"] = offset.X; metrics["dy"] = offset.Y;
                    Add(new(offset.X, offset.Y, w, h), best);
                    return Finish(best >= D("min_score"), $"匹配 {best:F3} / {angle}°");
                }
            case "edge_caliper_1d":
            case "line_pair_width":
                {
                    var dir = S("direction"); bool pair = op.Id == "line_pair_width";
                    bool vertical = dir is "vertical" or "top_to_bottom" or "bottom_to_top";
                    var data = Profile(g, vertical);
                    bool reverse = dir is "bottom_to_top" or "right_to_left";
                    if (reverse) Array.Reverse(data);
                    int first = -1, sign = 0;
                    string polarity = pair ? "any" : S("polarity");
                    for (int i = 1; i < data.Length; i++)
                    {
                        double d = data[i] - data[i - 1];
                        if (Math.Abs(d) < I("contrast_thresh") || polarity == "dark_to_bright" && d < 0 || polarity == "bright_to_dark" && d > 0) continue;
                        int pos = reverse ? data.Length - i : i;
                        if (first < 0)
                        {
                            first = pos; sign = Math.Sign(d); metrics["edge_px"] = pos;
                            if (pair) continue;
                            Add(vertical ? new(0, pos, w, 1) : new(pos, 0, 1, h));
                            return Finish(true, $"边缘 {pos} px");
                        }
                        if (Math.Sign(d) == sign) continue;
                        var width = pos - first; metrics["width_px"] = width;
                        Add(vertical ? new(0, first, w, width) : new(first, 0, width, h));
                        return Finish(width >= I("min_width_px") && width <= I("max_width_px"), $"间距 {width} px");
                    }
                    return Finish(false, "缺少有效边缘");
                }
            case "circle_arc_fit":
                {
                    int t = I("edge_thresh");
                    Cv2.Canny(g, mask, t * .5, t);
                    Cv2.FindContours(mask, out Point[][] curves, out _, RetrievalModes.List, ContourApproximationModes.ApproxNone);
                    foreach (var curve in curves.OrderByDescending(c => c.Length))
                    {
                        if (curve.Length < 6) continue;
                        var fit = Cv2.FitEllipse(curve);
                        double radius = (fit.Size.Width + fit.Size.Height) / 4;
                        if (radius < I("min_radius") || radius > I("max_radius")) continue;
                        double round = Math.Min(fit.Size.Width, fit.Size.Height) / Math.Max(fit.Size.Width, fit.Size.Height);
                        double residual = curve.Average(p => Math.Abs(Math.Sqrt(Math.Pow(p.X - fit.Center.X, 2) + Math.Pow(p.Y - fit.Center.Y, 2)) - radius));
                        double score = round * Math.Max(0, 1 - 4 * residual / radius);
                        if (score < D("min_circularity")) continue;
                        metrics["radius"] = radius; metrics["circularity"] = score;
                        Add(Cv2.BoundingRect(curve), score, curve, Math.PI * radius * radius);
                        return Finish(true, $"半径 {radius:F2} px");
                    }
                    return Finish(false, "未拟合到圆弧");
                }
            case "projection_profile":
                {
                    var data = Profile(g, S("axis") == "y_axis");
                    int peaks = 0, t = I("valley_contrast"); double extreme = data[0]; bool rising = false;
                    foreach (var v in data)
                    {
                        if (!rising) { extreme = Math.Min(extreme, v); if (v - extreme >= t) { rising = true; extreme = v; } }
                        else { extreme = Math.Max(extreme, v); if (extreme - v >= t) { peaks++; rising = false; extreme = v; } }
                    }
                    metrics["peaks"] = peaks; return Finish(peaks == I("expected_peaks"), $"峰数 {peaks}");
                }
            case "local_dyn_threshold":
                {
                    int k = I("mean_kernel"), off = I("offset");
                    Cv2.Blur(g, tmp, new(k, k));
                    Cv2.Subtract(g, tmp, mask, dtype: MatType.CV_16S);
                    Cv2.InRange(mask, new Scalar(off < 0 ? -255 : off + 1), new Scalar(off < 0 ? off - 1 : 255), mask);
                    return Blobs((_, a) => a >= I("min_area"));
                }
            case "texture_gradient_energy":
                {
                    Cv2.Sobel(g, tmp, MatType.CV_32F, 1, 0); Cv2.Sobel(g, mask, MatType.CV_32F, 0, 1);
                    using var mag = new Mat(); Cv2.Magnitude(tmp, mask, mag);
                    double e = metrics["energy"] = Cv2.Mean(mag).Val0;
                    return Finish(e >= D("min_energy") && e <= D("max_energy"), $"能量 {e:F2}");
                }
            default: throw new ArgumentException(op.Id);
        }
    }
}
