namespace VisionAiCopilot.Core;

// Only CcdVisionStudio knows the Mark templates, reference images and exact OK/NG semantics.
public sealed class CcdTrials(VisionHttpClient client)
{
    public async Task<IReadOnlyList<SampleEvaluation>> ExecuteAsync(
        SnapshotResponse snapshot, RoiConfig config, IReadOnlyList<SampleExpectation> samples, CancellationToken ct = default)
    {
        var roi = snapshot.Rois.Single(x => x.RoiId == config.RoiId);
        var live = await client.GetSnapshotAsync(ct);
        var current = live.Rois.SingleOrDefault(x => x.RoiId == roi.RoiId);
        if (live.ImageId != snapshot.ImageId || current == null ||
            (current.X, current.Y, current.Width, current.Height) != (roi.X, roi.Y, roi.Width, roi.Height))
            throw new InvalidOperationException("CCD 画面或检测框已变化，请重新读取后再调试。");
        var gallery = live.SampleLibrary.Select(x => x.ImageId).ToHashSet();
        if (samples.Count == 0 || samples.Any(s => s.ImageId != live.ImageId && !gallery.Contains(s.ImageId)))
            throw new InvalidDataException("缺少有效样本，请重新读取画面。");
        var rows = new Dictionary<string, SampleEvaluation>();
        // A live capture has no gallery entry until saved. Never send that ID to run-batch.
        var single = samples.SingleOrDefault(s => s.ImageId == live.ImageId && (samples.Count == 1 || !gallery.Contains(s.ImageId)));
        if (single != null)
        {
            var result = await client.ApplyConfigAsync(config, ct);
            RequireOk(result.Ok, result.StatusCode, result.Error);
            if (result.LastResult?.ImageId != single.ImageId) throw new InvalidDataException("CCD 返回了不同的图像，请重新同步。");
            var pose = result.LastResult.MarkResult;
            rows.Add(single.ImageId, Evaluate(single, roi, config, result.RoiResult, pose?.Matched == true,
                result.ResultOverlayBase64, result.RoiPreprocBase64, pose));
        }
        var grouped = samples.Where(s => s != single).ToList();
        if (grouped.Count != 0)
        {
            var batch = await client.RunBatchAsync(new BatchRequest { RoiConfig = config, ImageIds = grouped.Select(s => s.ImageId).ToList() }, ct);
            RequireOk(batch.Ok, batch.StatusCode, batch.Error);
            foreach (var sample in grouped)
            {
                var item = batch.BatchResults.SingleOrDefault(r => r.ImageId == sample.ImageId)
                    ?? throw new InvalidDataException("批测缺少结果 " + sample.ImageName);
                rows.Add(sample.ImageId, Evaluate(sample, roi, config, item.RoiResult, item.MarkMatched,
                    item.ResultOverlayBase64, item.RoiPreprocBase64, null));
            }
        }
        return samples.Select(s => rows[s.ImageId]).ToArray();
    }

    private static void RequireOk(bool ok, int status, string? error)
    {
        if (!ok || status is < 200 or >= 300)
            throw new HttpRequestException($"CCD HTTP {status}：{error ?? "无有效结果"}", null, (System.Net.HttpStatusCode)status);
    }

    private static SampleEvaluation Evaluate(SampleExpectation sample, RoiDefinition roi, RoiConfig config, RoiResult? row,
        bool matched, string? overlay, string? preproc, Fixture? pose)
    {
        if (!matched) throw new InvalidDataException($"{sample.ImageName} Mark 失配，不能作为缺陷命中，请检查定位或取消该样本。");
        if (row == null || row.RoiId != roi.RoiId || row.Algorithms.Count == 0 || string.IsNullOrEmpty(preproc) || string.IsNullOrEmpty(overlay))
            throw new InvalidDataException($"{sample.ImageName} 结果不完整，请检查框位置和预处理。");
        // In Studio 1.0 an operator exception has empty metrics, unlike a measured negative.
        var failure = row.Algorithms.FirstOrDefault(a => a.Metrics.Count == 0);
        if (failure != null) throw new InvalidDataException($"{sample.ImageName} {failure.Id}：{failure.Summary}");
        var processor = new RoiImageProcessor();
        using var image = processor.DecodePng(overlay);
        using var crop = processor.CropWithContext(image, roi, config.UseMarkFixture ? pose : null);
        return new SampleEvaluation
        {
            Expectation = sample,
            ActualIsOk = row.IsOk,
            MarkMatched = matched,
            RoiResult = row,
            ResultOverlayBase64 = crop.Base64Png,
            RoiPreprocBase64 = preproc
        };
    }
}
