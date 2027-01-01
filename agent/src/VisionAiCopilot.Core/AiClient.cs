using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace VisionAiCopilot.Core;

public sealed record ChatTurn(string Role, string Text);

public sealed partial class AiClient
{
    private readonly HttpClient client;
    public AiClient(HttpClient client)
    {
        this.client = client;
        client.Timeout = TimeSpan.FromSeconds(240);
    }

    public static Uri Endpoint(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Model)) throw new InvalidOperationException("请填写模型名称。");
        if (settings.Provider == Protocol.Gemini)
        {
            if (!Protocol.GeminiModels.Contains(settings.Model)) throw new InvalidOperationException("请从 Gemini 列表选择模型。");
            if (!Protocol.Levels.Contains(settings.Thinking)) throw new InvalidOperationException("请选择思考等级。");
            if (settings.EffectiveKey.Length == 0) throw new InvalidOperationException("请设置 Gemini Express 密钥。");
            return new Uri($"https://aiplatform.googleapis.com/v1/publishers/google/models/{settings.Model}:generateContent");
        }
        string path = settings.Provider switch
        {
            Protocol.Chat => "/chat/completions",
            Protocol.Responses => "/responses",
            Protocol.Ollama => "/api/chat",
            _ => throw new InvalidOperationException("未知模型协议。")
        };
        var root = settings.BaseUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(root, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
            url.Query.Length != 0 || url.Fragment.Length != 0 || url.UserInfo.Length != 0)
            throw new InvalidOperationException("请检查模型服务地址。");
        if (url.IsLoopback && url.Port == settings.Port) throw new InvalidOperationException("模型不能占用 CCD 端口。");
        if (url.Host == "aiplatform.googleapis.com") throw new InvalidOperationException("请选择 Gemini Express 协议。");
        if (settings.Provider == Protocol.Ollama && root.EndsWith("/api", StringComparison.OrdinalIgnoreCase)) root = root[..^4];
        return root.EndsWith(path, StringComparison.OrdinalIgnoreCase) ? url : new Uri(root + path);
    }

    public async Task<ModelReply> LightingAsync(AppSettings settings, SnapshotResponse snapshot, RoiAnalysis? analysis, CancellationToken ct = default)
    {
        var processor = new RoiImageProcessor();
        var metrics = analysis?.Metrics;
        if (metrics == null)
        {
            using var image = processor.DecodePng(snapshot.RawImageBase64);
            using var gray = new OpenCvSharp.Mat();
            OpenCvSharp.Cv2.CvtColor(image, gray, OpenCvSharp.ColorConversionCodes.BGR2GRAY);
            metrics = processor.CalculateMetrics(gray);
        }
        const string prompt = """
        你是工业相机光照诊断工程师。仅诊断成像，不输出检测参数。参考原始画面和实测灰度数据。区分暗色器件与欠曝、白色丝印与饱和、局部焊点反光与全局过曝。对局部炫光优先建议改变入射角、漫射或交叉偏振；对全局异常给出具体、可逆的曝光、增益、照明调整顺序和复拍验证方法。不要猜测相机绝对数值，不将离线图当成现场测量。正常时允许保持原状。仅返回 JSON：
        {"imaging_status":"Good 或 Warning 或 Blocked","assistant_message":"简短结论","hardware_advice":[{"item":"调整项","action":"方向","reason":"依据"}]}
        """;
        using var response = await SendAsync(settings, prompt, new { work_mode = snapshot.WorkMode, camera_params = snapshot.CameraParams, metrics, roi = analysis?.Crop.OriginalRoi.RoiId },
            [], [(analysis == null ? "整板原图" : "ROI 局部原图", analysis?.Crop.Base64Png ?? snapshot.RawImageBase64)], ct);
        return ParseReply(response);
    }

    public async Task<bool> TestConnectionAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        using var reply = await SendAsync(settings, "Return a JSON object with ok=true.", new { request = "Reply with JSON only." }, [], [], cancellationToken);
        using var json = JsonDocument.Parse(Content(reply));
        return json.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
    }

    public async Task<ModelReply> RequestGlobalAsync(AppSettings settings, SnapshotResponse snapshot,
        CancellationToken cancellationToken = default, IReadOnlyList<ChatTurn>? history = null)
    {
        var payload = new
        {
            work_mode = snapshot.WorkMode,
            image_width = snapshot.ImageWidth,
            image_height = snapshot.ImageHeight,
            rois = snapshot.Rois,
            marks = snapshot.Marks
        };
        using var response = await SendAsync(settings, PromptCatalog.GlobalPrompt, payload, history ?? [], [("当前全图", snapshot.RawImageBase64)], cancellationToken);
        return ParseReply(response);
    }

    public async Task<ModelReply> RequestRoiAsync(AppSettings settings, SnapshotResponse snapshot, RoiDefinition roi,
        RoiAnalysis analysis, bool autoTuneMode, IReadOnlyList<SampleEvaluation> evaluations, CancellationToken cancellationToken = default,
        string? validationError = null, IReadOnlyList<ChatTurn>? history = null, RoiConfig? config = null,
        IReadOnlyList<SampleExpectation>? expectations = null)
    {
        var prompt = PromptCatalog.RoiPrompt.Replace("{{roi_id}}", roi.RoiId, StringComparison.Ordinal);
        using var manual = JsonDocument.Parse(PromptCatalog.ManualJson);
        var payload = new
        {
            work_mode = snapshot.WorkMode,
            auto_tune_mode = autoTuneMode,
            roi_id = roi.RoiId,
            metrics = analysis.Metrics,
            camera_params = snapshot.CameraParams,
            validation_error = validationError,
            current_roi = roi,
            attempted_config = config,
            expected_samples = expectations,
            samples = evaluations.Select(e => new
            {
                image_id = e.Expectation.ImageId,
                expected = e.Expectation.ExpectedIsOk ? "OK" : "NG",
                actual = e.ActualIsOk ? "OK" : "NG",
                mark_matched = e.MarkMatched,
                algorithm_results = e.RoiResult?.Algorithms
            }),
            operator_manual = manual.RootElement
        };
        var images = new List<(string, string)> { ("当前 ROI 原图（含 10% 上下文）", analysis.Crop.Base64Png) };
        foreach (var e in evaluations)
        {
            if (!string.IsNullOrWhiteSpace(e.ResultOverlayBase64)) images.Add((e.Expectation.ImageId + " 局部叠加图", e.ResultOverlayBase64));
            if (!string.IsNullOrWhiteSpace(e.RoiPreprocBase64)) images.Add((e.Expectation.ImageId + " 预处理图", e.RoiPreprocBase64));
        }
        if (evaluations.Count == 0)
        {
            if (snapshot.ResultOverlayBase64 is { Length: > 0 } overlay)
            {
                var processor = new RoiImageProcessor();
                using var full = processor.DecodePng(overlay);
                using var crop = processor.CropWithContext(full, roi, snapshot.LastResult?.MarkResult);
                images.Add(("当前局部叠加图", crop.Base64Png));
            }
            if (snapshot.SelectedRoiId == roi.RoiId && snapshot.SelectedRoiPreprocBase64 is { Length: > 0 } processed)
                images.Add(("当前预处理图", processed));
        }
        using var response = await SendAsync(settings, prompt, payload, history ?? [], images, cancellationToken);
        return ParseReply(response);
    }

    private async Task<JsonDocument> SendAsync(AppSettings settings, string prompt, object payload,
        IReadOnlyList<ChatTurn> history, IReadOnlyList<(string Name, string Png)> images, CancellationToken ct)
    {
        var endpoint = Endpoint(settings);
        var body = BuildBody(settings, prompt, payload, history, images);
        var key = settings.EffectiveKey;
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            if (settings.Provider == Protocol.Gemini) request.Headers.Add("x-goog-api-key", key);
            else if (key.Length != 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode) return JsonDocument.Parse(text);
            if ((int)response.StatusCode is 400 or 422)
            {
                if (text.Contains("response_format", StringComparison.OrdinalIgnoreCase) && body.Remove("response_format")) continue;
                if (text.Contains("temperature", StringComparison.OrdinalIgnoreCase) && body.Remove("temperature")) continue;
            }
            if (key.Length > 0) text = text.Replace(key, "***");
            var message = (int)response.StatusCode switch
            {
                403 => "请核对协议、密钥及访问权限。",
                404 => "请检查模型名和服务地址。",
                429 => "配额受限，约一分钟后再试。",
                _ => text[..Math.Min(300, text.Length)]
            };
            throw new HttpRequestException($"模型 HTTP {(int)response.StatusCode}：{message}", null, response.StatusCode);
        }
    }

    private static string Content(JsonDocument response)
    {
        var text = ExtractText(response.RootElement).Trim();
        if (text.Length == 0) throw new InvalidDataException("模型未返回文本，请检查协议、输出限制和安全过滤。");
        if (text.StartsWith("```") && text.EndsWith("```") && text.IndexOf('\n') is int i && i >= 0 && i < text.Length - 4)
            text = text[(i + 1)..^3].Trim();
        return text;
    }
    private static ModelReply ParseReply(JsonDocument response)
    {
        var reply = JsonSerializer.Deserialize<ModelReply>(Content(response), JsonDefaults.Options)
            ?? throw new InvalidDataException("模型返回空 JSON。");
        reply.QuickReplies ??= [];
        reply.HardwareAdvice ??= [];
        if (string.IsNullOrWhiteSpace(reply.AssistantMessage) && reply.RoiConfig == null && !reply.AutoTuneConverged)
            throw new InvalidDataException("模型响应缺少 assistant_message 和 roi_config。");
        if (reply.RoiConfig is { } config)
        {
            config.Preprocess ??= [];
            if (config.DetectAlgorithms is not { Count: > 0 }) throw new InvalidDataException("模型未提供有效检测算子。");
        }
        return reply;
    }
}
