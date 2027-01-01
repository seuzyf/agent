namespace VisionAiCopilot.Core;

public sealed record LightingFrame(SnapshotResponse Snapshot)
{
    public Fixture? MarkResult => Snapshot.FrameMark ?? Snapshot.LastResult?.MarkResult;

    public RoiAnalysis Analyze(string roiId)
    {
        var roi = Snapshot.Rois.SingleOrDefault(r => r.RoiId == roiId)
            ?? throw new InvalidDataException("该框已不存在，请重新读取 CCD 画面。");
        if (roi.UseMarkFixture && Snapshot.Marks.Count > 0 && MarkResult?.Matched != true)
            throw new InvalidDataException("Mark 失配，请选择整图检查光照。");
        var processor = new RoiImageProcessor();
        using var raw = processor.DecodePng(Snapshot.RawImageBase64);
        return processor.Analyze(raw, roi, new LastResult { MarkResult = MarkResult });
    }
}
