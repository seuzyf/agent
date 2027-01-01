using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VisionAiCopilot.Core;

namespace VisionAiCopilot;

public partial class LightingWindow : Window
{
    readonly VisionHttpClient vision;
    readonly AiClient ai;
    readonly AppSettings settings;
    readonly CancellationTokenSource lifetime = new();
    LightingFrame? frame;
    RoiAnalysis? analysis;
    string? region;
    bool fromCamera;

    public LightingWindow(VisionHttpClient vision, AiClient ai, AppSettings settings, string? region)
    {
        InitializeComponent();
        this.vision = vision;
        this.ai = ai;
        this.settings = settings;
        this.region = region;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 24);
        Loaded += async (_, _) => await FetchAsync(false);
        Closed += (_, _) => { lifetime.Cancel(); analysis?.Crop.Dispose(); };
    }

    void Busy(bool busy)
    {
        Sources.IsEnabled = Regions.IsEnabled = !busy;
        Diagnose.IsEnabled = !busy && Preview.Source != null;
    }

    void ResetImage()
    {
        analysis?.Crop.Dispose();
        analysis = null;
        Preview.Source = null;
        Stats.Text = Report.Text = FrameLabel.Text = Hint.Text = "";
        Diagnose.IsEnabled = false;
    }

    async void ReadStill(object sender, RoutedEventArgs e) => await FetchAsync(false);
    async void ReadCamera(object sender, RoutedEventArgs e) => await FetchAsync(true);

    async Task FetchAsync(bool camera)
    {
        Busy(true);
        ResetImage();
        Regions.Children.Clear();
        frame = null;
        Hint.Text = camera ? "正在从 CCD 相机抓拍…" : "正在读取 CCD 当前画面…";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var fresh = await vision.GetLightingAsync(camera, timeout.Token);
            if (lifetime.IsCancellationRequested) return;
            frame = fresh;
            fromCamera = camera;
            AddRegion(null);
            foreach (var roi in fresh.Snapshot.Rois) AddRegion(roi.RoiId);
            SelectRegion(region);
        }
        catch (OperationCanceledException) { Hint.Text = "CCD 取图超时，请检查相机和本机服务。"; }
        catch (Exception ex) { Hint.Text = ex.Message; }
        finally { Busy(false); }
    }

    void AddRegion(string? id)
    {
        var button = new Button
        {
            Content = id ?? "整图", Tag = id, Style = (Style)FindResource("QuietButton"),
            Height = 28, Margin = new Thickness(0, 0, 8, 8)
        };
        button.Click += (_, _) => SelectRegion(id);
        Regions.Children.Add(button);
    }

    void SelectRegion(string? id)
    {
        if (frame == null) return;
        ResetImage();
        region = id;
        foreach (Button b in Regions.Children)
            b.BorderBrush = (Brush)FindResource(Equals(b.Tag, id) ? "Ash" : "Slate");
        try
        {
            var image = frame.Snapshot;
            RoiMetrics metrics;
            if (id == null)
            {
                var processor = new RoiImageProcessor();
                using var raw = processor.DecodePng(image.RawImageBase64);
                using var gray = new OpenCvSharp.Mat();
                OpenCvSharp.Cv2.CvtColor(raw, gray, OpenCvSharp.ColorConversionCodes.BGR2GRAY);
                metrics = processor.CalculateMetrics(gray);
            }
            else
            {
                analysis = frame.Analyze(id);
                metrics = analysis.Metrics;
            }
            Preview.Source = MainWindow.ToBitmap(analysis?.Crop.Base64Png ?? image.RawImageBase64);
            FrameLabel.Text = $"{(fromCamera ? "CCD 抓拍" : "固定画面")}  |  {image.ImageName}  |  {image.ImageWidth}×{image.ImageHeight}";
            Stats.Text = $"均值 {metrics.Mean:F1}   |   暗部 {metrics.UnderexposedRatio:P1}   |   过曝 {metrics.OverexposedRatio:P1}";
            Report.Foreground = (Brush)FindResource("Ash");
            Report.Text = metrics.OverexposedRatio > .1 ? "高光饱和，请检查反光或曝光。"
                : metrics.UnderexposedRatio > .5 && metrics.P50 <= 15 ? "暗部细节可能丢失，请检查照明。" : "";
            Diagnose.Content = $"发送{region ?? "整图"}并分析光照";
            Diagnose.IsEnabled = true;
        }
        catch (Exception ex) { Hint.Text = ex.Message; }
    }

    async void Send(object sender, RoutedEventArgs e)
    {
        if (frame == null || Preview.Source == null || (region != null && analysis == null)) return;
        if (region == null && MessageBox.Show(this, $"将预览中的整张原图发送给 {settings.Model}？",
            "光照诊断", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        Busy(true);
        Report.Foreground = (Brush)FindResource("Ash");
        Report.Text = "正在分析光照…";
        try
        {
            var reply = await ai.LightingAsync(settings, frame.Snapshot, analysis, lifetime.Token);
            Report.Foreground = (Brush)FindResource("Mist");
            Report.Text = string.Join("\n\n", reply.HardwareAdvice
                .Select(a => $"{a.Item}  ·  {a.Action}\n{a.Reason}").Prepend(reply.AssistantMessage));
        }
        catch (Exception ex)
        {
            Report.Foreground = (Brush)FindResource("CoralPulse");
            Report.Text = ex.Message;
        }
        finally { Scroll.ScrollToTop(); Busy(false); }
    }
}
