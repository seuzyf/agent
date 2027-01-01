using System.Net;
using System.Text.Json;
using VisionAiCopilot.Core;
using OpenCvSharp;

static class ProviderTests
{
    static void Expect(bool ok, string name) { if (!ok) throw new Exception(name); }
    public static void Check(string protocol)
    {
        var secret = Guid.NewGuid().ToString("N");
        var profile = new AppSettings
        {
            ApiKey = secret,
            Provider = protocol,
            BaseUrl = protocol == Protocol.Ollama ? "http://127.0.0.1:11434" : "https://example.invalid/v1",
            Model = Protocol.GeminiModels[0]
        };
        Expect(!JsonSerializer.Serialize(profile).Contains(secret), "Key leaked to settings");
        using var mat = new Mat(60, 80, MatType.CV_8UC3, new Scalar(20, 46, 83));
        var snap = new SnapshotResponse { RawImageBase64 = Convert.ToBase64String(mat.ImEncode(".png")) };
        var roi = new RoiDefinition { RoiId = "ROI 1", X = 10, Y = 15, Width = 30, Height = 20 };
        var analysis = new RoiImageProcessor().Analyze(mat, roi);
        using var crop = analysis.Crop;
        int calls = 0;
        using var handler = new RoutingHandler(req =>
        {
            var url = req.RequestUri!;
            var body = req.Content!.ReadAsStringAsync().Result;
            using var json = JsonDocument.Parse(body);
            var data = json.RootElement;
            var response = calls == 0 ? "{\"ok\":true}" : "{\"imaging_status\":\"Warning\",\"assistant_message\":\"测试\"}";
            Expect(!body.Contains(secret) && !url.AbsoluteUri.Contains(secret), "Key in body or URL");
            Expect(!body.Contains(snap.RawImageBase64), "full image in ROI request");
            object result;
            if (protocol == Protocol.Gemini)
            {
                Expect(url.AbsoluteUri == "https://aiplatform.googleapis.com/v1/publishers/google/models/gemini-3-flash-preview:generateContent", "Vertex endpoint");
                Expect(req.Headers.Authorization == null && req.Headers.GetValues("x-goog-api-key").Single() == secret, "Google key header");
                Expect(!body.Contains("thinkingBudget") && data.GetProperty("generationConfig").GetProperty("thinkingConfig").GetProperty("thinkingLevel").GetString() == "minimal", "thinking");
                var turns = data.GetProperty("contents");
                Expect(data.GetProperty("systemInstruction").GetProperty("parts").GetArrayLength() > 0, "systemInstruction");
                if (calls == 2) Expect(turns[1].GetProperty("role").GetString() == "model", "assistant mapped to model");
                if (calls > 0)
                {
                    var img = turns.EnumerateArray().Last().GetProperty("parts")[2].GetProperty("inlineData");
                    Expect(img.GetProperty("data").GetString() == crop.Base64Png && img.GetProperty("mimeType").GetString() == "image/png", "inlineData");
                }
                result = new { candidates = new[] { new { content = new { parts = new object[] { new { thought = true, text = "ignore" }, new { text = response[..4] }, new { text = response[4..] } } } } } };
            }
            else
            {
                Expect(req.Headers.Authorization?.Parameter == secret && !req.Headers.Contains("x-goog-api-key"), "wrong header");
                if (protocol == Protocol.Ollama)
                {
                    Expect(url.AbsolutePath == "/api/chat" && !data.GetProperty("stream").GetBoolean(), "Ollama path");
                    if (calls > 0) Expect(data.GetProperty("messages").EnumerateArray().Last().GetProperty("images")[0].GetString() == crop.Base64Png, "Ollama image");
                    result = new { message = new { content = response } };
                }
                else if (protocol == Protocol.Responses)
                {
                    Expect(url.AbsolutePath == "/v1/responses" && data.TryGetProperty("input", out _), "Responses endpoint");
                    if (calls > 0) Expect(body.Contains("input_image"), "Responses image");
                    result = new { output = new[] { new { type = "message", content = new[] { new { text = response } } } } };
                }
                else
                {
                    Expect(url.AbsolutePath == "/v1/chat/completions", "Chat path");
                    if (calls > 0) Expect(body.Contains("image_url"), "OpenAI image");
                    result = new { choices = new[] { new { message = new { content = response } } } };
                }
            }
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(result)) };
        });
        using var http = new HttpClient(handler);
        var client = new AiClient(http);
        Expect(client.TestConnectionAsync(profile).GetAwaiter().GetResult(), "Connectivity");
        Expect(client.LightingAsync(profile, snap, analysis).GetAwaiter().GetResult().ImagingStatus == "Warning", "lighting");
        Expect(client.RequestRoiAsync(profile, snap, roi, analysis, false, [], history: [new("user", "1"), new("assistant", "2"), new("user", "3")]).GetAwaiter().GetResult().AssistantMessage == "测试", "ROI");
        Expect(calls == 3, "extra request");
    }
}
