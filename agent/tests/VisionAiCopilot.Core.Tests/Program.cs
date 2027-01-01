using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using OpenCvSharp;
using VisionAiCopilot.Core;

#if STUDIO_INTEGRATION
if (args.Length > 1 && args[0] == "--lighting") { LightingKit.Verify(args[1], args.Contains("--live-gemini")).GetAwaiter().GetResult(); return 0; }
#endif
var tests = new (string Name, Action Run)[]
{
    ("Gemini Express native",()=>ProviderTests.Check(Protocol.Gemini)),
    ("OpenAI Chat Completions",()=>ProviderTests.Check(Protocol.Chat)),
    ("OpenAI Responses",()=>ProviderTests.Check(Protocol.Responses)),
    ("Ollama native",()=>ProviderTests.Check(Protocol.Ollama)),
    ("Model payload and CCD endpoints stay separate", Integration.ModelRequest),
#if STUDIO_INTEGRATION
    ("Studio real loopback HTTP: health, snapshot, trials", ()=>Integration.CcdAsync().GetAwaiter().GetResult()),
#endif
    ("operator manual has exactly 18 locked operators", TestOperatorManual),
    ("prompt catalog keeps both embedded prompts", TestPrompts),
    ("ROI metrics are computed from a synthetic image", TestMetrics),
    ("HTTP contract parses snake_case and preserves HTTP 400", TestHttpContract),
    ("auto tune requires hard pass and model convergence", TestAutoTuneDoubleStop),
    ("auto tune rolls back with OK false-positive priority", TestAutoTuneRollback)
};

var failures = 0;
foreach (var test in tests)
{
    try
    {
        test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception exception)
    {
        failures++;
        Console.WriteLine($"FAIL {test.Name}: {exception.Message}");
    }
}

Console.WriteLine($"RESULT {(tests.Length - failures)}/{tests.Length} passed");
return failures == 0 ? 0 : 1;

static void TestOperatorManual()
{
    var path = Path.Combine(AppContext.BaseDirectory, "operator_manual.json");
    using var document = JsonDocument.Parse(File.ReadAllText(path));
    var operators = document.RootElement.GetProperty("operators");
    Assert(operators.GetArrayLength() == 18, "operator count is not 18");
    var ids = operators.EnumerateArray().Select(item => item.GetProperty("id").GetString()).ToArray();
    var expected = new[]
    {
        "gaussian_blur", "median_blur", "morph_tophat_blackhat", "clahe_enhance", "gamma_contrast",
        "bw_threshold_blob", "bridge_span_detect", "gray_stats_presence", "hsv_color_extract", "ncc_template_match",
        "shape_edge_match", "edge_caliper_1d", "line_pair_width", "circle_arc_fit", "projection_profile",
        "local_dyn_threshold", "texture_gradient_energy", "golden_absdiff"
    };
    Assert(ids.SequenceEqual(expected), "operator IDs do not match the locked list");
    Assert(document.RootElement.GetProperty("business_defect_patterns").GetArrayLength() == 3, "business pattern table is incomplete");
}

static void TestPrompts()
{
    Assert(PromptCatalog.GlobalPrompt.Contains("全局画框规划顾问", StringComparison.Ordinal), "Prompt A missing");
    Assert(PromptCatalog.GlobalPrompt.Contains("禁止输出任何 Emoji", StringComparison.Ordinal), "Prompt A rule missing");
    Assert(PromptCatalog.RoiPrompt.Contains("{{roi_id}}", StringComparison.Ordinal), "ROI placeholder missing");
    Assert(PromptCatalog.RoiPrompt.Contains("auto_tune_converged", StringComparison.Ordinal), "Prompt B convergence rule missing");
}

static void TestMetrics()
{
    using var source = new Mat(100, 100, MatType.CV_8UC1, Scalar.All(100));
    Cv2.Rectangle(source, new Rect(30, 30, 16, 20), Scalar.All(255), -1);
    var processor = new RoiImageProcessor();
    var analysis = processor.Analyze(source, new RoiDefinition { RoiId = "ROI 1", X = 30, Y = 30, Width = 20, Height = 20 });
    Assert(analysis.Metrics.PixelCount > 0, "pixel count is empty");
    Assert(analysis.Metrics.Mean is > 100 and < 255, $"unexpected mean {analysis.Metrics.Mean}");
    Assert(analysis.Metrics.P95 == 255, $"unexpected P95 {analysis.Metrics.P95}");
    Assert(analysis.Metrics.P5 == 100, $"unexpected P5 {analysis.Metrics.P5}");
    Assert(analysis.Metrics.OverexposedRatio > 0.5, "overexposure ratio did not use ROI/context pixels");
    Assert(analysis.Metrics.OtsuThreshold > 0, "Otsu threshold was not calculated");
    analysis.Crop.Dispose();
}

static void TestHttpContract()
{
    var handler = new RoutingHandler(request =>
    {
        return request.RequestUri?.AbsolutePath switch
        {
            "/api/health" => Json(HttpStatusCode.OK, "{\"ok\":true,\"app\":\"mock\",\"version\":\"v1\",\"work_mode\":\"offline_programming\"}"),
            "/api/snapshot" => Json(HttpStatusCode.OK, "{\"work_mode\":\"online_camera\",\"fov_id\":\"FOV 1\",\"image_id\":\"img-1\",\"image_name\":\"sample.png\",\"image_width\":2,\"image_height\":2,\"raw_image_base64\":\"AQI=\",\"result_overlay_base64\":null,\"selected_roi_preproc_base64\":null,\"camera_params\":null,\"selected_roi_id\":\"ROI 1\",\"marks\":[],\"rois\":[{\"roi_id\":\"ROI 1\",\"x\":0,\"y\":0,\"w\":2,\"h\":2,\"is_locked\":true}],\"sample_library\":[],\"last_result\":null}"),
            "/api/apply-config" => Json(HttpStatusCode.BadRequest, "{\"ok\":false,\"error\":\"thresh_min out of range\",\"roi_id\":\"ROI 1\"}"),
            "/api/run-batch" => Json(HttpStatusCode.OK, "{\"ok\":true,\"error\":null,\"roi_id\":\"ROI 1\",\"batch_results\":[{\"image_id\":\"img-1\",\"image_name\":\"sample.png\",\"is_ok\":true,\"mark_matched\":true,\"roi_result\":null,\"result_overlay_base64\":null,\"roi_preproc_base64\":null}]}"),
            _ => Json(HttpStatusCode.NotFound, "{}")
        };
    });
    using var http = new HttpClient(handler);
    var client = new VisionHttpClient(http, () => "http://127.0.0.1:18080");
    Assert(client.GetHealthAsync().GetAwaiter().GetResult().WorkMode == "offline_programming", "health snake_case failed");
    var snapshot = client.GetSnapshotAsync().GetAwaiter().GetResult();
    Assert(snapshot.Rois[0].Width == 2 && snapshot.Rois[0].Height == 2 && snapshot.Rois[0].RoiId == "ROI 1" && snapshot.WorkMode == "online_camera", "snapshot contract failed");
    var bad = client.ApplyConfigAsync(new RoiConfig { RoiId = "ROI 1" }).GetAwaiter().GetResult();
    Assert(bad.StatusCode == 400 && bad.Error == "thresh_min out of range", "HTTP 400 error was not preserved");
    var batch = client.RunBatchAsync(new BatchRequest { RoiConfig = new RoiConfig { RoiId = "ROI 1" }, ImageIds = ["img-1"] }).GetAwaiter().GetResult();
    Assert(batch.BatchResults.Count == 1 && batch.BatchResults[0].MarkMatched, "batch contract failed");
}

static void TestAutoTuneDoubleStop()
{
    var executed = 0;
    var modelCalls = 0;
    var coordinator = new AutoTuneCoordinator();
    var sample = new SampleExpectation { ImageId = "img", ImageName = "img", ExpectedIsOk = false };
    var result = coordinator.RunAsync(
        new RoiConfig { RoiId = "ROI 1" }, [sample], 5,
        (_, samples, _) =>
        {
            executed++;
            return Task.FromResult<IReadOnlyList<SampleEvaluation>>([new SampleEvaluation { Expectation = samples[0], ActualIsOk = true, MarkMatched = true }]);
        },
        (_, _, _, _) =>
        {
            modelCalls++;
            return Task.FromResult(new ModelTuneDecision { AutoTuneConverged = modelCalls == 2, NextConfig = new RoiConfig { RoiId = "ROI 1" } });
        }).GetAwaiter().GetResult();
    Assert(!result.Converged && result.Rounds.Count == 5 && executed == 6, "hard pass must be required before model convergence; best version should be replayed");
}

static void TestAutoTuneRollback()
{
    var executions = new List<string>();
    var coordinator = new AutoTuneCoordinator();
    var ok = new SampleExpectation { ImageId = "ok", ImageName = "ok", ExpectedIsOk = true };
    var ng = new SampleExpectation { ImageId = "ng", ImageName = "ng", ExpectedIsOk = false };
    var result = coordinator.RunAsync(
        new RoiConfig { RoiId = "ROI 1" }, [ok, ng], 3,
        (config, samples, _) =>
        {
            executions.Add(config.ConfigVersion);
            var first = config.ConfigVersion == "v1";
            IReadOnlyList<SampleEvaluation> evaluations = first
                ? [new SampleEvaluation { Expectation = samples[0], ActualIsOk = true, MarkMatched = true }, new SampleEvaluation { Expectation = samples[1], ActualIsOk = true, MarkMatched = true }]
                : [new SampleEvaluation { Expectation = samples[0], ActualIsOk = false, MarkMatched = true }, new SampleEvaluation { Expectation = samples[1], ActualIsOk = false, MarkMatched = true }];
            return Task.FromResult(evaluations);
        },
        (config, _, _, _) => Task.FromResult(new ModelTuneDecision { NextConfig = new RoiConfig { RoiId = config.RoiId }, AutoTuneConverged = false })).GetAwaiter().GetResult();
    Assert(!result.Converged && result.BestRound?.ConfigVersion == "v1", "rollback did not prioritize OK false positives");
    Assert(executions.Last() == "v1", "best version was not re-applied");
}

static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

sealed class RoutingHandler(Func<HttpRequestMessage, HttpResponseMessage> route) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(route(request));
}
