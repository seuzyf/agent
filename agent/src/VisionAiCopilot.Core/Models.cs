using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;

namespace VisionAiCopilot.Core;

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };
}

public static class Protocol
{
    public const string Chat = "openai";
    public const string Responses = "responses";
    public const string Gemini = "gemini-express";
    public const string Ollama = "ollama";
    public static readonly string[] GeminiModels = ["gemini-3-flash-preview", "gemini-3.1-pro-preview", "gemini-4-neon", "gemini-4-carbon", "gemini-4-argon"];
    public static readonly string[] Levels = ["minimal", "low", "medium", "high"];
}
public sealed record ModelProfile(string BaseUrl, string Model, double Temperature, string Thinking, string ProtectedKey);

public sealed class AppSettings
{
    public string BaseUrl { get; set; } = string.Empty;
    [JsonIgnore] public string VisionUrl => $"http://127.0.0.1:{Port}";
    [JsonIgnore] public string ApiKey { get; set; } = string.Empty;
    public string Provider { get; set; } = Protocol.Chat;
    public string Thinking { get; set; } = "minimal";
    public Dictionary<string, ModelProfile> Profiles { get; set; } = new();
    [JsonIgnore]
    public string EffectiveKey => !string.IsNullOrWhiteSpace(ApiKey) ? ApiKey.Trim() :
        Provider == Protocol.Gemini ? Environment.GetEnvironmentVariable("GEMINI_EXPRESS_API_KEY")?.Trim() ?? "" : "";
    public string Model { get; set; } = string.Empty;
    public double Temperature { get; set; } = 0.2;
    public int Port { get; set; } = 18080;
    public bool DockToTarget { get; set; }
    public string TargetWindowKeyword { get; set; } = "CcdVisionStudio";
}

public sealed class HealthResponse
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("app")] public string App { get; set; } = string.Empty;
    [JsonPropertyName("version")] public string Version { get; set; } = string.Empty;
    [JsonPropertyName("work_mode")] public string WorkMode { get; set; } = string.Empty;
}

public sealed class SnapshotResponse
{
    [JsonPropertyName("ok")] public bool? Ok { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("work_mode")] public string WorkMode { get; set; } = "offline_programming";
    [JsonPropertyName("fov_id")] public string FovId { get; set; } = string.Empty;
    [JsonPropertyName("image_id")] public string ImageId { get; set; } = string.Empty;
    [JsonPropertyName("image_name")] public string ImageName { get; set; } = string.Empty;
    [JsonPropertyName("image_width")] public int ImageWidth { get; set; }
    [JsonPropertyName("image_height")] public int ImageHeight { get; set; }
    [JsonPropertyName("raw_image_base64")] public string RawImageBase64 { get; set; } = string.Empty;
    [JsonPropertyName("result_overlay_base64")] public string? ResultOverlayBase64 { get; set; }
    [JsonPropertyName("selected_roi_preproc_base64")] public string? SelectedRoiPreprocBase64 { get; set; }
    [JsonPropertyName("camera_params")] public JsonElement? CameraParams { get; set; }
    [JsonPropertyName("selected_roi_id")] public string? SelectedRoiId { get; set; }
    [JsonPropertyName("marks")] public List<Mark> Marks { get; set; } = [];
    [JsonPropertyName("rois")] public List<RoiDefinition> Rois { get; set; } = [];
    [JsonPropertyName("sample_library")] public List<SampleImage> SampleLibrary { get; set; } = [];
    [JsonPropertyName("mark_result")] public Fixture? FrameMark { get; set; }
    [JsonPropertyName("last_result")] public LastResult? LastResult { get; set; }
}

public sealed class Mark
{
    [JsonPropertyName("mark_id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("x")] public double X { get; set; }
    [JsonPropertyName("y")] public double Y { get; set; }
    [JsonPropertyName("w")] public int Width { get; set; }
    [JsonPropertyName("h")] public int Height { get; set; }
    [JsonPropertyName("has_template")] public bool HasTemplate { get; set; }
    [JsonPropertyName("min_score")] public double MinScore { get; set; }
    [JsonPropertyName("search_margin")] public int SearchMargin { get; set; }
}

public sealed class RoiDefinition
{
    [JsonPropertyName("roi_id")] public string RoiId { get; set; } = string.Empty;
    [JsonPropertyName("x")] public int X { get; set; }
    [JsonPropertyName("y")] public int Y { get; set; }
    [JsonPropertyName("w")] public int Width { get; set; }
    [JsonPropertyName("h")] public int Height { get; set; }
    [JsonPropertyName("use_mark_fixture")] public bool UseMarkFixture { get; set; } = true;
    [JsonPropertyName("combine_logic")] public string CombineLogic { get; set; } = "AND";
    [JsonPropertyName("preprocess")] public List<OperatorConfig> Preprocess { get; set; } = [];
    [JsonPropertyName("detect_algorithms")] public List<OperatorConfig> DetectAlgorithms { get; set; } = [];
    [JsonPropertyName("is_locked")] public bool IsLocked { get; set; }
}

public sealed class SampleImage
{
    [JsonPropertyName("image_id")] public string ImageId { get; set; } = string.Empty;
    [JsonPropertyName("image_name")] public string ImageName { get; set; } = string.Empty;
    [JsonPropertyName("fov_id")] public string FovId { get; set; } = "";
}

public sealed class LastResult
{
    [JsonPropertyName("image_id")] public string ImageId { get; set; } = "";
    [JsonPropertyName("overall_ok")] public bool IsOk { get; set; }
    [JsonPropertyName("total_ms")] public double TotalMs { get; set; }
    [JsonPropertyName("mark_result")] public Fixture? MarkResult { get; set; }
    [JsonPropertyName("roi_results")] public List<RoiResult> RoiResults { get; set; } = [];
}

public sealed record Fixture(bool Matched, double Dx, double Dy,
    [property: JsonPropertyName("angle_deg")] double AngleDeg, double Score);

public sealed class RoiResult
{
    [JsonPropertyName("roi_id")] public string RoiId { get; set; } = "";
    [JsonPropertyName("is_ok"), JsonRequired] public bool IsOk { get; set; }
    [JsonPropertyName("elapsed_ms")] public double ElapsedMs { get; set; }
    [JsonPropertyName("algorithm_results")] public List<AlgorithmResult> Algorithms { get; set; } = [];
    [JsonIgnore] public List<DetectionTarget> Targets => Algorithms.SelectMany(a => a.Detections).ToList();
}

public sealed class AlgorithmResult : IJsonOnDeserialized
{
    public string Id { get; set; } = "";
    [JsonPropertyName("is_ok")] public bool IsOk { get; set; }
    public string Summary { get; set; } = "";
    public Dictionary<string, double> Metrics { get; set; } = [];
    public List<DetectionTarget> Detections { get; set; } = [];
    public void OnDeserialized() { foreach (var target in Detections) target.AlgorithmId = Id; }
}

public sealed class DetectionTarget
{
    [JsonPropertyName("mean_gray")] public double MeanGray { get; set; }
    [JsonPropertyName("area")] public double AreaPx { get; set; }
    [JsonPropertyName("aspect_ratio")] public double AspectRatio { get; set; }
    [JsonPropertyName("x")] public double X { get; set; }
    [JsonPropertyName("y")] public double Y { get; set; }
    [JsonPropertyName("w")] public double Width { get; set; }
    [JsonPropertyName("h")] public double Height { get; set; }
    [JsonPropertyName("score")] public double Score { get; set; }
    [JsonPropertyName("algorithm_id")] public string? AlgorithmId { get; set; }
}

public sealed class RoiConfig
{
    [JsonPropertyName("schema_version")] public string SchemaVersion { get; set; } = "1.0";
    [JsonPropertyName("roi_id")] public string RoiId { get; set; } = string.Empty;
    [JsonPropertyName("config_version")] public string ConfigVersion { get; set; } = "v1";
    [JsonPropertyName("use_mark_fixture")] public bool UseMarkFixture { get; set; } = true;
    [JsonPropertyName("combine_logic")] public string CombineLogic { get; set; } = "AND";
    [JsonPropertyName("preprocess")] public List<OperatorConfig> Preprocess { get; set; } = [];
    [JsonPropertyName("detect_algorithms")] public List<OperatorConfig> DetectAlgorithms { get; set; } = [];
}

public sealed class OperatorConfig
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("ui_name")] public string UiName { get; set; } = string.Empty;
    [JsonPropertyName("params")] public Dictionary<string, object?> Params { get; set; } = [];
}

public sealed class ApplyConfigResponse
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("roi_id")] public string? RoiId { get; set; }
    [JsonPropertyName("roi_result")] public RoiResult? RoiResult { get; set; }
    [JsonPropertyName("last_result")] public LastResult? LastResult { get; set; }
    [JsonPropertyName("result_overlay_base64")] public string? ResultOverlayBase64 { get; set; }
    [JsonPropertyName("roi_preproc_base64")] public string? RoiPreprocBase64 { get; set; }
    [JsonIgnore] public int StatusCode { get; set; }
}

public sealed class BatchRequest
{
    [JsonPropertyName("roi_config")] public RoiConfig RoiConfig { get; set; } = new();
    [JsonPropertyName("image_ids")] public List<string> ImageIds { get; set; } = [];
}

public sealed class BatchResponse
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("roi_id")] public string? RoiId { get; set; }
    [JsonPropertyName("batch_results")] public List<BatchResult> BatchResults { get; set; } = [];
    [JsonIgnore] public int StatusCode { get; set; }
}

public sealed class BatchResult
{
    [JsonPropertyName("image_id")] public string ImageId { get; set; } = string.Empty;
    [JsonPropertyName("image_name")] public string ImageName { get; set; } = string.Empty;
    [JsonPropertyName("is_ok")] public bool IsOk { get; set; }
    [JsonPropertyName("mark_matched")] public bool MarkMatched { get; set; }
    [JsonPropertyName("roi_result")] public RoiResult? RoiResult { get; set; }
    [JsonPropertyName("result_overlay_base64")] public string? ResultOverlayBase64 { get; set; }
    [JsonPropertyName("roi_preproc_base64")] public string? RoiPreprocBase64 { get; set; }
}

public sealed record RoiCrop(Mat Image, Mat Gray, RoiDefinition Bounds, string Base64Png, RoiDefinition OriginalRoi) : IDisposable
{
    public Mat CloneOriginalImage()
    {
        var x = Math.Clamp(OriginalRoi.X - Bounds.X, 0, Image.Width - 1);
        var y = Math.Clamp(OriginalRoi.Y - Bounds.Y, 0, Image.Height - 1);
        var width = Math.Max(1, Math.Min(OriginalRoi.Width, Image.Width - x));
        var height = Math.Max(1, Math.Min(OriginalRoi.Height, Image.Height - y));
        using var view = new Mat(Image, new Rect(x, y, width, height));
        return view.Clone();
    }

    public void Dispose()
    {
        Image.Dispose();
        Gray.Dispose();
    }
}

public sealed class RoiMetrics
{
    public double Mean { get; init; }
    public double StandardDeviation { get; init; }
    public double P5 { get; init; }
    public double P50 { get; init; }
    public double P95 { get; init; }
    public double OtsuThreshold { get; init; }
    public double OverexposedRatio { get; init; }
    public double UnderexposedRatio { get; init; }
    public double LaplacianVariance { get; init; }
    public double HighFrequencyNoiseEstimate { get; init; }
    public int PixelCount { get; init; }
    public IReadOnlyList<DetectionTarget> Targets { get; init; } = [];
}

public sealed class RoiAnalysis
{
    public required RoiCrop Crop { get; init; }
    public required RoiMetrics Metrics { get; init; }
}

public sealed class ModelReply
{
    [JsonPropertyName("stage")] public string Stage { get; set; } = string.Empty;
    [JsonPropertyName("imaging_status")] public string ImagingStatus { get; set; } = string.Empty;
    [JsonPropertyName("auto_tune_converged")] public bool AutoTuneConverged { get; set; }
    [JsonPropertyName("assistant_message")] public string AssistantMessage { get; set; } = string.Empty;
    [JsonPropertyName("hardware_advice")] public List<HardwareAdvice> HardwareAdvice { get; set; } = [];
    [JsonPropertyName("offline_hardware_note")] public string? OfflineHardwareNote { get; set; }
    [JsonPropertyName("quick_replies")] public List<QuickReply> QuickReplies { get; set; } = [];
    [JsonPropertyName("roi_config")] public RoiConfig? RoiConfig { get; set; }
}

public sealed class HardwareAdvice
{
    [JsonPropertyName("item")] public string Item { get; set; } = string.Empty;
    [JsonPropertyName("action")] public string Action { get; set; } = string.Empty;
    [JsonPropertyName("reason")] public string Reason { get; set; } = string.Empty;
}

public sealed class QuickReply
{
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    [JsonPropertyName("action_type")] public string ActionType { get; set; } = "reply";
    [JsonPropertyName("payload")] public string Payload { get; set; } = string.Empty;
}

public sealed class SampleExpectation
{
    public required string ImageId { get; init; }
    public required string ImageName { get; init; }
    public required bool ExpectedIsOk { get; init; }
}

public sealed class SampleEvaluation
{
    public required SampleExpectation Expectation { get; init; }
    public required bool ActualIsOk { get; init; }
    public required bool MarkMatched { get; init; }
    public RoiResult? RoiResult { get; init; }
    public string? ResultOverlayBase64 { get; init; }
    public string? RoiPreprocBase64 { get; init; }
    public bool Matches => MarkMatched && Expectation.ExpectedIsOk == ActualIsOk;
}

public sealed class TuneRound
{
    public required int Round { get; init; }
    public required string ConfigVersion { get; init; }
    public required RoiConfig Config { get; init; }
    public required IReadOnlyList<SampleEvaluation> Evaluations { get; init; }
    public required bool ModelConverged { get; init; }
    public bool HardPassed => Evaluations.Count > 0 && Evaluations.All(e => e.Matches);
    public int OkFalsePositives => Evaluations.Count(e => e.Expectation.ExpectedIsOk && !e.ActualIsOk);
    public int NgMisses => Evaluations.Count(e => !e.Expectation.ExpectedIsOk && e.ActualIsOk);
    public int NgCount => Evaluations.Count(e => !e.Expectation.ExpectedIsOk);
    public double NgDetectionRate => NgCount == 0 ? 1 : (double)(NgCount - NgMisses) / NgCount;
}

public sealed class AutoTuneResult
{
    public required bool Converged { get; init; }
    public required TuneRound? BestRound { get; init; }
    public required IReadOnlyList<TuneRound> Rounds { get; init; }
    public required string Summary { get; init; }
}
