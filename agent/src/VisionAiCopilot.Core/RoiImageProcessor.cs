using OpenCvSharp;
using System.Text.Json;

namespace VisionAiCopilot.Core;

public sealed class RoiImageProcessor
{
    public Mat DecodePng(string base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            throw new ArgumentException("PNG Base64 is empty.", nameof(base64));
        }

        var bytes = Convert.FromBase64String(base64);
        var image = Cv2.ImDecode(bytes, ImreadModes.Color);
        if (image.Empty())
        {
            image.Dispose();
            throw new InvalidDataException("The snapshot image could not be decoded as PNG/JPEG bytes.");
        }

        return image;
    }

    public RoiAnalysis Analyze(Mat source, RoiDefinition roi, LastResult? lastResult = null)
    {
        var crop = CropWithContext(source, roi, lastResult?.MarkResult);
        var innerX = Math.Clamp(roi.X - crop.Bounds.X, 0, crop.Gray.Width - 1);
        var innerY = Math.Clamp(roi.Y - crop.Bounds.Y, 0, crop.Gray.Height - 1);
        var innerWidth = Math.Max(1, Math.Min(roi.Width, crop.Gray.Width - innerX));
        var innerHeight = Math.Max(1, Math.Min(roi.Height, crop.Gray.Height - innerY));
        using var roiView = new Mat(crop.Gray, new Rect(innerX, innerY, innerWidth, innerHeight));
        using var roiGray = roiView.Clone();
        var metrics = CalculateMetrics(roiGray, lastResult, roi.RoiId);
        return new RoiAnalysis { Crop = crop, Metrics = metrics };
    }

    public RoiCrop CropWithContext(Mat source, RoiDefinition roi, Fixture? pose = null)
    {
        if (source.Empty())
        {
            throw new ArgumentException("Source image is empty.", nameof(source));
        }

        if (roi.Width <= 0 || roi.Height <= 0 || roi.X < 0 || roi.Y < 0 ||
            (long)roi.X + roi.Width > source.Width || (long)roi.Y + roi.Height > source.Height)
            throw new InvalidDataException($"无效 ROI {roi.RoiId}，请检查坐标、w/h 和画面分辨率。");
        var x = roi.X;
        var y = Math.Clamp(roi.Y, 0, source.Height - 1);
        var width = Math.Max(1, Math.Min(roi.Width, source.Width - x));
        var height = Math.Max(1, Math.Min(roi.Height, source.Height - y));
        var contextX = (int)Math.Round(width * 0.1);
        var contextY = (int)Math.Round(height * 0.1);
        var left = Math.Max(0, x - contextX);
        var top = Math.Max(0, y - contextY);
        var right = Math.Min(source.Width, x + width + contextX);
        var bottom = Math.Min(source.Height, y + height + contextY);
        var bounds = new Rect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
        using var sourceView = new Mat(source, bounds);
        var image = new Mat();
        if (roi.UseMarkFixture && pose is { Matched: true } && (pose.Dx != 0 || pose.Dy != 0 || pose.AngleDeg != 0))
        {
            // CCD maps reference pixels to the captured frame. Keep the same inverse sampling convention.
            double angle = pose.AngleDeg * Math.PI / 180, c = Math.Cos(angle), s = Math.Sin(angle);
            using var map = Mat.FromArray(new double[,] { { c, -s, c * left - s * top + pose.Dx }, { s, c, s * left + c * top + pose.Dy } });
            Cv2.WarpAffine(source, image, map, new Size(bounds.Width, bounds.Height),
                InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap, BorderTypes.Replicate);
        }
        else sourceView.CopyTo(image);
        var gray = new Mat();
        if (image.Channels() == 1)
        {
            image.CopyTo(gray);
        }
        else
        {
            Cv2.CvtColor(image, gray, ColorConversionCodes.BGR2GRAY);
        }

        Cv2.ImEncode(".png", image, out var encoded);
        var cropBounds = new RoiDefinition
        {
            RoiId = roi.RoiId,
            X = bounds.X,
            Y = bounds.Y,
            Width = bounds.Width,
            Height = bounds.Height
        };
        return new RoiCrop(image, gray, cropBounds, Convert.ToBase64String(encoded), roi);
    }

    public RoiMetrics CalculateMetrics(Mat gray, LastResult? lastResult = null, string? roiId = null)
    {
        if (gray.Empty() || gray.Type() != MatType.CV_8UC1)
        {
            throw new ArgumentException("Metrics require a non-empty 8-bit grayscale Mat.", nameof(gray));
        }

        Cv2.MeanStdDev(gray, out var mean, out var standardDeviation);
        gray.GetArray(out byte[] values);
        Array.Sort(values);
        var otsuImage = new Mat();
        var otsu = Cv2.Threshold(gray, otsuImage, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        var laplacian = new Mat();
        Cv2.Laplacian(gray, laplacian, MatType.CV_64F);
        Cv2.MeanStdDev(laplacian, out _, out var laplacianStd);
        var blurred = new Mat();
        Cv2.GaussianBlur(gray, blurred, new Size(3, 3), 0);
        var highFrequency = new Mat();
        Cv2.Absdiff(gray, blurred, highFrequency);
        var noise = Cv2.Mean(highFrequency).Val0;
        var total = values.Length;
        var targets = lastResult?.RoiResults.FirstOrDefault(item => string.Equals(item.RoiId, roiId, StringComparison.OrdinalIgnoreCase))?.Targets ?? [];

        otsuImage.Dispose();
        laplacian.Dispose();
        blurred.Dispose();
        highFrequency.Dispose();

        return new RoiMetrics
        {
            Mean = mean.Val0,
            StandardDeviation = standardDeviation.Val0,
            P5 = Percentile(values, 0.05),
            P50 = Percentile(values, 0.50),
            P95 = Percentile(values, 0.95),
            OtsuThreshold = otsu,
            OverexposedRatio = values.Count(value => value >= 250) / (double)total,
            UnderexposedRatio = values.Count(value => value <= 15) / (double)total,
            LaplacianVariance = laplacianStd.Val0 * laplacianStd.Val0,
            HighFrequencyNoiseEstimate = noise,
            PixelCount = total,
            Targets = targets
        };
    }

    private static double Percentile(byte[] sorted, double percentile)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        var position = (sorted.Length - 1) * percentile;
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);
        if (lower == upper)
        {
            return sorted[lower];
        }

        return sorted[lower] + (sorted[upper] - sorted[lower]) * (position - lower);
    }
}

public sealed class OperatorEngine
{
    public Mat ApplyPreprocess(Mat input, IEnumerable<OperatorConfig> operators)
    {
        var current = input.Clone();
        foreach (var operatorConfig in operators)
        {
            var next = ApplyOne(current, operatorConfig);
            current.Dispose();
            current = next;
        }

        return current;
    }

    public List<DetectionTarget> Detect(Mat input, IEnumerable<OperatorConfig> algorithms)
    {
        var targets = new List<DetectionTarget>();
        foreach (var algorithm in algorithms)
        {
            using var gray = ToGray(input);
            using var mask = new Mat();
            switch (algorithm.Id)
            {
                case "bw_threshold_blob":
                    DetectThresholdBlobs(gray, mask, algorithm, targets);
                    break;
                case "bridge_span_detect":
                    DetectBridgeSpan(gray, mask, algorithm, targets);
                    break;
                case "local_dyn_threshold":
                    DetectLocalThreshold(gray, mask, algorithm, targets);
                    break;
                case "gray_stats_presence":
                    DetectPresence(gray, algorithm, targets);
                    break;
                case "hsv_color_extract":
                    DetectHsv(input, mask, algorithm, targets);
                    break;
                case "ncc_template_match":
                    DetectTemplate(gray, algorithm, targets, edgeMode: false);
                    break;
                case "shape_edge_match":
                    DetectTemplate(gray, algorithm, targets, edgeMode: true);
                    break;
                case "edge_caliper_1d":
                    DetectCaliper(gray, algorithm, targets);
                    break;
                case "line_pair_width":
                    DetectLinePair(gray, algorithm, targets);
                    break;
                case "circle_arc_fit":
                    DetectCircles(gray, algorithm, targets);
                    break;
                case "texture_gradient_energy":
                    DetectTexture(gray, algorithm, targets);
                    break;
                case "projection_profile":
                    DetectProjection(gray, algorithm, targets);
                    break;
                case "golden_absdiff":
                    DetectGoldenDiff(gray, algorithm, targets);
                    break;
                default:
                    throw new NotSupportedException($"Offline operator '{algorithm.Id}' is not supported by the local engine.");
            }
        }

        return targets;
    }

    private static Mat ApplyOne(Mat input, OperatorConfig config)
    {
        var gray = ToGray(input);
        return config.Id switch
        {
            "gaussian_blur" => Blur(gray, GetInt(config, "kernel_size", 3), median: false),
            "median_blur" => Blur(gray, GetInt(config, "kernel_size", 3), median: true),
            "morph_tophat_blackhat" => Morph(gray, config),
            "clahe_enhance" => Clahe(gray, config),
            "gamma_contrast" => Gamma(gray, config),
            _ => gray
        };
    }

    private static Mat Blur(Mat input, int kernel, bool median)
    {
        kernel = NormalizeOdd(kernel, 3, 15);
        var output = new Mat();
        if (median)
        {
            Cv2.MedianBlur(input, output, kernel);
        }
        else
        {
            Cv2.GaussianBlur(input, output, new Size(kernel, kernel), 0);
        }

        input.Dispose();
        return output;
    }

    private static Mat Morph(Mat input, OperatorConfig config)
    {
        var kernelSize = NormalizeOdd(GetInt(config, "kernel_size", 5), 5, 51);
        var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(kernelSize, kernelSize));
        var output = new Mat();
        var mode = GetString(config, "mode", "tophat");
        Cv2.MorphologyEx(input, output, mode == "blackhat" ? MorphTypes.BlackHat : MorphTypes.TopHat, kernel);
        kernel.Dispose();
        input.Dispose();
        return output;
    }

    private static Mat Clahe(Mat input, OperatorConfig config)
    {
        var output = new Mat();
        using var clahe = Cv2.CreateCLAHE(GetDouble(config, "clip_limit", 2.0), new Size(GetInt(config, "tile_size", 8), GetInt(config, "tile_size", 8)));
        clahe.Apply(input, output);
        input.Dispose();
        return output;
    }

    private static Mat Gamma(Mat input, OperatorConfig config)
    {
        var gamma = Math.Clamp(GetDouble(config, "gamma", 1.0), 0.3, 3.0);
        var gain = GetDouble(config, "gain", 1.0);
        using var lut = new Mat(1, 256, MatType.CV_8UC1);
        var values = Enumerable.Range(0, 256).Select(value => (byte)Math.Clamp(Math.Round(gain * 255 * Math.Pow(value / 255.0, gamma)), 0, 255)).ToArray();
        lut.SetArray<byte>(values);
        var output = new Mat();
        Cv2.LUT(input, lut, output);
        input.Dispose();
        return output;
    }

    private static void DetectThresholdBlobs(Mat gray, Mat mask, OperatorConfig config, List<DetectionTarget> targets)
    {
        var min = GetDouble(config, "thresh_min", 0);
        var max = GetDouble(config, "thresh_max", 255);
        var polarity = GetString(config, "polarity", "white_obj");
        using var thresholded = new Mat();
        Cv2.InRange(gray, new Scalar(min), new Scalar(max), thresholded);
        var openSize = GetInt(config, "morph_open_size", 0);
        if (openSize > 0)
        {
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(NormalizeOdd(openSize, 3, 15), NormalizeOdd(openSize, 3, 15)));
            Cv2.MorphologyEx(thresholded, mask, MorphTypes.Open, kernel);
        }
        else
        {
            thresholded.CopyTo(mask);
        }

        FindBlobs(mask, config, targets);
        if (polarity == "black_obj")
        {
            using var inverted = new Mat();
            Cv2.BitwiseNot(mask, inverted);
            FindBlobs(inverted, config, targets);
        }
    }

    private static void DetectBridgeSpan(Mat gray, Mat mask, OperatorConfig config, List<DetectionTarget> targets)
    {
        Cv2.InRange(gray, new Scalar(GetDouble(config, "bright_thresh", 180)), new Scalar(255), mask);
        Cv2.FindContours(mask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var horizontal = GetString(config, "scan_axis", "horizontal") == "horizontal";
        var minWidth = GetDouble(config, "min_bridge_width", 1);
        var minRatio = GetDouble(config, "min_bridge_ratio", 0.1);
        var fullSpan = horizontal ? gray.Width : gray.Height;
        foreach (var contour in contours)
        {
            var bounds = Cv2.BoundingRect(contour);
            var span = horizontal ? bounds.Width : bounds.Height;
            if (span >= minWidth && span / (double)Math.Max(1, fullSpan) >= minRatio)
            {
                targets.Add(new DetectionTarget { AreaPx = Cv2.ContourArea(contour), AspectRatio = bounds.Width / (double)Math.Max(1, bounds.Height), X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height, Score = span / (double)fullSpan });
            }
        }
    }

    private static void DetectHsv(Mat input, Mat mask, OperatorConfig config, List<DetectionTarget> targets)
    {
        using var bgr = input.Channels() == 1 ? ToBgr(input) : input.Clone();
        using var hsv = new Mat();
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
        Cv2.InRange(hsv,
            new Scalar(GetDouble(config, "h_min", 0), GetDouble(config, "s_min", 0), GetDouble(config, "v_min", 0)),
            new Scalar(GetDouble(config, "h_max", 180), 255, 255), mask);
        var minArea = GetDouble(config, "min_area_ratio", 0) * input.Rows * input.Cols;
        FindBlobs(mask, new OperatorConfig { Params = new Dictionary<string, object?> { ["min_area"] = minArea, ["max_area"] = input.Rows * input.Cols, ["min_aspect_ratio"] = 1.0 } }, targets);
    }

    private static void DetectTemplate(Mat gray, OperatorConfig config, List<DetectionTarget> targets, bool edgeMode)
    {
        var templateBase64 = GetString(config, "template_base64", string.Empty);
        if (string.IsNullOrWhiteSpace(templateBase64))
        {
            throw new InvalidOperationException($"{config.Id} requires template_base64 for local offline execution.");
        }

        using var templateImage = DecodeParameterImage(templateBase64);
        using var template = ToGray(templateImage);
        using var source = edgeMode ? EdgeMap(gray, GetDouble(config, "contrast_thresh", 20)) : gray.Clone();
        using var templateEdges = edgeMode ? EdgeMap(template, GetDouble(config, "contrast_thresh", 20)) : template.Clone();
        if (templateEdges.Width > source.Width || templateEdges.Height > source.Height)
        {
            return;
        }

        using var result = new Mat();
        Cv2.MatchTemplate(source, templateEdges, result, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(result, out _, out var maxScore, out _, out var maxLocation);
        var minScore = GetDouble(config, "min_score", 0.8);
        var maxOffset = GetDouble(config, "max_offset_px", Math.Max(source.Width, source.Height));
        if (maxScore >= minScore && maxLocation.X <= maxOffset && maxLocation.Y <= maxOffset)
        {
            targets.Add(new DetectionTarget { AreaPx = template.Width * template.Height, AspectRatio = template.Width / (double)Math.Max(1, template.Height), X = maxLocation.X, Y = maxLocation.Y, Width = template.Width, Height = template.Height, Score = maxScore });
        }
    }

    private static void DetectCaliper(Mat gray, OperatorConfig config, List<DetectionTarget> targets)
    {
        var direction = GetString(config, "direction", "left_to_right");
        var dx = direction is "left_to_right" or "right_to_left" ? 1 : 0;
        var dy = dx == 1 ? 0 : 1;
        using var gradient = new Mat();
        Cv2.Sobel(gray, gradient, MatType.CV_64F, dx, dy);
        Cv2.MinMaxLoc(gradient, out var minValue, out var maxValue, out var minLocation, out var maxLocation);
        var polarity = GetString(config, "polarity", "any");
        var score = polarity switch
        {
            "dark_to_bright" => maxValue,
            "bright_to_dark" => -minValue,
            _ => Math.Max(maxValue, -minValue)
        };
        var location = polarity == "bright_to_dark" ? minLocation : maxLocation;
        if (score >= GetDouble(config, "contrast_thresh", 20))
        {
            targets.Add(new DetectionTarget { AreaPx = 1, AspectRatio = 1, X = location.X, Y = location.Y, Score = score });
        }
    }

    private static void DetectLinePair(Mat gray, OperatorConfig config, List<DetectionTarget> targets)
    {
        var horizontal = GetString(config, "direction", "horizontal") == "horizontal";
        using var edges = new Mat();
        var threshold = GetDouble(config, "contrast_thresh", 20);
        Cv2.Canny(gray, edges, threshold, threshold * 2);
        var length = horizontal ? gray.Width : gray.Height;
        var positions = new List<int>();
        for (var index = 0; index < length; index++)
        {
            var rect = horizontal ? new Rect(index, 0, 1, gray.Height) : new Rect(0, index, gray.Width, 1);
            using var strip = new Mat(edges, rect);
            if (Cv2.CountNonZero(strip) > 0)
            {
                positions.Add(index);
            }
        }

        var clusters = ClusterPositions(positions);
        var minWidth = GetDouble(config, "min_width_px", 1);
        var maxWidth = GetDouble(config, "max_width_px", 2000);
        foreach (var pair in clusters.Zip(clusters.Skip(1)))
        {
            var width = pair.Second - pair.First;
            if (width >= minWidth && width <= maxWidth)
            {
                targets.Add(new DetectionTarget { AreaPx = width, AspectRatio = horizontal ? width / (double)Math.Max(1, gray.Height) : gray.Width / (double)Math.Max(1, width), Score = 1 });
            }
        }
    }

    private static void DetectCircles(Mat gray, OperatorConfig config, List<DetectionTarget> targets)
    {
        var minRadius = GetInt(config, "min_radius", 3);
        var maxRadius = GetInt(config, "max_radius", 1000);
        var edgeThreshold = GetDouble(config, "edge_thresh", 50);
        var circles = Cv2.HoughCircles(gray, HoughModes.Gradient, 1, Math.Max(1, minRadius * 2), edgeThreshold, edgeThreshold, minRadius, maxRadius);
        foreach (var circle in circles)
        {
            var circularity = 1.0;
            if (circularity >= GetDouble(config, "min_circularity", 0.3))
            {
                targets.Add(new DetectionTarget { AreaPx = Math.PI * circle.Radius * circle.Radius, AspectRatio = 1, X = circle.Center.X - circle.Radius, Y = circle.Center.Y - circle.Radius, Width = circle.Radius * 2, Height = circle.Radius * 2, Score = circularity });
            }
        }
    }

    private static void DetectGoldenDiff(Mat gray, OperatorConfig config, List<DetectionTarget> targets)
    {
        var goldenBase64 = GetString(config, "golden_image_base64", string.Empty);
        if (string.IsNullOrWhiteSpace(goldenBase64))
        {
            throw new InvalidOperationException("golden_absdiff requires golden_image_base64 for local offline execution.");
        }

        using var goldenImage = DecodeParameterImage(goldenBase64);
        using var golden = ToGray(goldenImage);
        using var resized = new Mat();
        if (golden.Width != gray.Width || golden.Height != gray.Height)
        {
            Cv2.Resize(golden, resized, gray.Size());
        }

        var reference = resized.Empty() ? golden : resized;
        using var difference = new Mat();
        Cv2.Absdiff(gray, reference, difference);
        using var mask = new Mat();
        Cv2.Threshold(difference, mask, GetDouble(config, "diff_thresh", 20), 255, ThresholdTypes.Binary);
        var blobConfig = new OperatorConfig
        {
            Params = new Dictionary<string, object?>
            {
                ["min_area"] = GetDouble(config, "min_diff_area", 1),
                ["max_area"] = gray.Rows * gray.Cols,
                ["min_aspect_ratio"] = 1.0
            }
        };
        FindBlobs(mask, blobConfig, targets);
    }

    private static Mat ToBgr(Mat input)
    {
        if (input.Channels() == 3)
        {
            return input.Clone();
        }

        var bgr = new Mat();
        Cv2.CvtColor(input, bgr, ColorConversionCodes.GRAY2BGR);
        return bgr;
    }

    private static Mat DecodeParameterImage(string base64)
    {
        var bytes = Convert.FromBase64String(base64);
        var image = Cv2.ImDecode(bytes, ImreadModes.Color);
        if (image.Empty())
        {
            image.Dispose();
            throw new InvalidDataException("Operator template image could not be decoded.");
        }

        return image;
    }

    private static Mat EdgeMap(Mat input, double threshold)
    {
        var edges = new Mat();
        Cv2.Canny(input, edges, threshold, threshold * 2);
        return edges;
    }

    private static List<int> ClusterPositions(IReadOnlyList<int> positions)
    {
        var clusters = new List<int>();
        if (positions.Count == 0)
        {
            return clusters;
        }

        var start = positions[0];
        var previous = start;
        foreach (var position in positions.Skip(1))
        {
            if (position > previous + 1)
            {
                clusters.Add((start + previous) / 2);
                start = position;
            }

            previous = position;
        }

        clusters.Add((start + previous) / 2);
        return clusters;
    }

    private static void DetectLocalThreshold(Mat gray, Mat mask, OperatorConfig config, List<DetectionTarget> targets)
    {
        var kernel = NormalizeOdd(GetInt(config, "mean_kernel", 11), 5, 51);
        var offset = GetDouble(config, "offset", 0);
        Cv2.AdaptiveThreshold(gray, mask, 255, AdaptiveThresholdTypes.GaussianC, ThresholdTypes.Binary, kernel, offset);
        FindBlobs(mask, config, targets);
    }

    private static void DetectPresence(Mat gray, OperatorConfig config, List<DetectionTarget> targets)
    {
        var lower = GetDouble(config, "target_min_gray", 0);
        var upper = GetDouble(config, "target_max_gray", 255);
        using var mask = new Mat();
        Cv2.InRange(gray, new Scalar(lower), new Scalar(upper), mask);
        var ratio = Cv2.CountNonZero(mask) / (double)(gray.Rows * gray.Cols);
        if (ratio >= GetDouble(config, "min_pixel_ratio", 0) && ratio <= GetDouble(config, "max_pixel_ratio", 1))
        {
            targets.Add(new DetectionTarget { AreaPx = ratio * gray.Rows * gray.Cols, AspectRatio = gray.Cols / (double)Math.Max(1, gray.Rows), Score = ratio });
        }
    }

    private static void DetectTexture(Mat gray, OperatorConfig config, List<DetectionTarget> targets)
    {
        using var gradient = new Mat();
        Cv2.Laplacian(gray, gradient, MatType.CV_64F);
        Cv2.MeanStdDev(gradient, out _, out var std);
        var energy = std.Val0 * std.Val0;
        if (energy >= GetDouble(config, "min_energy", 0) && energy <= GetDouble(config, "max_energy", 1000))
        {
            targets.Add(new DetectionTarget { AreaPx = gray.Rows * gray.Cols, AspectRatio = gray.Cols / (double)Math.Max(1, gray.Rows), Score = energy });
        }
    }

    private static void DetectProjection(Mat gray, OperatorConfig config, List<DetectionTarget> targets)
    {
        var axis = GetString(config, "axis", "x_axis");
        var projection = new Mat();
        Cv2.Reduce(gray, projection, axis == "x_axis" ? ReduceDimension.Row : ReduceDimension.Column, ReduceTypes.Avg, MatType.CV_64F);
        var expected = GetInt(config, "expected_peaks", 1);
        var contrast = GetDouble(config, "valley_contrast", 5);
        Cv2.MeanStdDev(projection, out _, out var std);
        if (std.Val0 >= contrast)
        {
            targets.Add(new DetectionTarget { AreaPx = projection.Rows * projection.Cols, AspectRatio = expected, Score = std.Val0 });
        }

        projection.Dispose();
    }

    private static void FindBlobs(Mat mask, OperatorConfig config, List<DetectionTarget> targets)
    {
        Cv2.FindContours(mask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var minArea = GetDouble(config, "min_area", 1);
        var maxArea = GetDouble(config, "max_area", 500000);
        var minAspect = GetDouble(config, "min_aspect_ratio", 1);
        foreach (var contour in contours)
        {
            var area = Cv2.ContourArea(contour);
            var bounds = Cv2.BoundingRect(contour);
            var aspect = bounds.Height == 0 ? 0 : Math.Max(bounds.Width, bounds.Height) / (double)Math.Min(bounds.Width, bounds.Height);
            if (area >= minArea && area <= maxArea && aspect >= minAspect)
            {
                targets.Add(new DetectionTarget
                {
                    AreaPx = area,
                    AspectRatio = aspect,
                    X = bounds.X,
                    Y = bounds.Y,
                    Width = bounds.Width,
                    Height = bounds.Height,
                    Score = 1
                });
            }
        }
    }

    private static Mat ToGray(Mat input)
    {
        if (input.Channels() == 1)
        {
            return input.Clone();
        }

        var gray = new Mat();
        Cv2.CvtColor(input, gray, ColorConversionCodes.BGR2GRAY);
        return gray;
    }

    private static int NormalizeOdd(int value, int min, int max)
    {
        var normalized = Math.Clamp(value, min, max);
        return normalized % 2 == 0 ? normalized + (normalized == max ? -1 : 1) : normalized;
    }

    private static int GetInt(OperatorConfig config, string key, int fallback) => Convert.ToInt32(GetValue(config, key, fallback));
    private static double GetDouble(OperatorConfig config, string key, double fallback) => Convert.ToDouble(GetValue(config, key, fallback), System.Globalization.CultureInfo.InvariantCulture);
    private static string GetString(OperatorConfig config, string key, string fallback) => Convert.ToString(GetValue(config, key, fallback), System.Globalization.CultureInfo.InvariantCulture) ?? fallback;
    private static object GetValue(OperatorConfig config, string key, object fallback)
    {
        if (!config.Params.TryGetValue(key, out var value) || value is null)
        {
            return fallback;
        }

        if (value is JsonElement element)
        {
            return element.ValueKind switch
            {
                JsonValueKind.Number when element.TryGetInt32(out var integer) => integer,
                JsonValueKind.Number when element.TryGetDouble(out var number) => number,
                JsonValueKind.String => element.GetString() ?? fallback,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => fallback
            };
        }

        return value;
    }
}
