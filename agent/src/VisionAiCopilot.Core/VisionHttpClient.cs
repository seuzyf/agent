using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace VisionAiCopilot.Core;

public sealed class VisionHttpClient
{
    private readonly HttpClient client;
    private readonly Func<string> baseUrl;

    public VisionHttpClient(HttpClient client, Func<string> baseUrl)
    {
        this.client = client;
        this.baseUrl = baseUrl;
        client.Timeout = TimeSpan.FromMinutes(2);
    }

    public async Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync(BuildUri("/api/health"), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await DeserializeAsync<HealthResponse>(response, cancellationToken);
    }

    public async Task<SnapshotResponse> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync(BuildUri("/api/snapshot"), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var snapshot = await DeserializeAsync<SnapshotResponse>(response, cancellationToken);
        if (snapshot.Ok == false || string.IsNullOrWhiteSpace(snapshot.RawImageBase64))
            throw new InvalidDataException(snapshot.Error ?? "CCD 未返回原图，请先在主程序导入图片或拍照取图。");
        return snapshot;
    }

    public async Task<LightingFrame> GetLightingAsync(bool camera, CancellationToken ct = default)
    {
        if (!camera)
        {
            var snapshot = await GetSnapshotAsync(ct);
            return new LightingFrame(snapshot);
        }

        var health = await GetHealthAsync(ct);
        if (!health.Ok || health.App != "CcdVisionStudio" || !Version.TryParse(health.Version, out var version) ||
            version < new Version(1, 1))
            throw new InvalidOperationException("相机抓拍需要 CCD 1.1 或更高版本。也可先在 CCD 拍照，再读取固定画面。");
        using var response = await client.PostAsJsonAsync(BuildUri("/api/lighting-frame"), new { }, ct);
        await EnsureSuccessAsync(response, ct);
        var result = await DeserializeAsync<SnapshotResponse>(response, ct);
        if (result is not { Ok: true, WorkMode: "online_camera", CameraParams: not null } ||
            string.IsNullOrWhiteSpace(result.RawImageBase64))
            throw new InvalidDataException("CCD 未返回有效的相机帧。");
        return new LightingFrame(result);
    }

    public async Task<ApplyConfigResponse> ApplyConfigAsync(RoiConfig config, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync(BuildUri("/api/apply-config"), config, JsonDefaults.Options, cancellationToken);
        return await ReadApplyResponseAsync(response, cancellationToken);
    }

    public async Task<BatchResponse> RunBatchAsync(BatchRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync(BuildUri("/api/run-batch"), request, JsonDefaults.Options, cancellationToken);
        var result = await ReadResponseAsync<BatchResponse>(response, cancellationToken);
        result.StatusCode = (int)response.StatusCode;
        return result;
    }

    private async Task<ApplyConfigResponse> ReadApplyResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var result = await ReadResponseAsync<ApplyConfigResponse>(response, cancellationToken);
        result.StatusCode = (int)response.StatusCode;
        return result;
    }

    private static async Task<T> ReadResponseAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
        where T : new()
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(body))
        {
            return new T();
        }

        try
        {
            return JsonSerializer.Deserialize<T>(body, JsonDefaults.Options) ?? new T();
        }
        catch (JsonException) when (response.StatusCode == HttpStatusCode.BadRequest)
        {
            return new T();
        }
    }

    private static async Task<T> DeserializeAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var value = await response.Content.ReadFromJsonAsync<T>(JsonDefaults.Options, cancellationToken);
        return value ?? throw new InvalidDataException($"HTTP response did not contain {typeof(T).Name}.");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        string? detail = null;
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String) detail = error.GetString();
        }
        catch (JsonException) { }
        if (detail == "请先取图") detail = "请先在 CcdVisionStudio 导入离线图片或拍照取图，然后再读取。";
        throw new HttpRequestException($"{response.RequestMessage?.RequestUri?.AbsolutePath} HTTP {(int)response.StatusCode}：{detail ?? response.ReasonPhrase}", null, response.StatusCode);
    }

    private Uri BuildUri(string path)
    {
        var root = baseUrl().TrimEnd('/');
        var uri = new Uri($"{root}{path}", UriKind.Absolute);
        if (uri.Scheme != "http" || uri.Host != "127.0.0.1" || uri.AbsolutePath != path)
            throw new InvalidOperationException("CCD 服务仅支持本机 127.0.0.1。");
        return uri;
    }
}
