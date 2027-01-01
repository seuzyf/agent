using System.IO;
using System.Net.Http;
using System.Diagnostics;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using VisionAiCopilot.Core;

namespace VisionAiCopilot;

public partial class MainWindow : System.Windows.Window
{
    private readonly HttpClient httpClient = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly SettingsStore settingsStore = new();
    private readonly RoiImageProcessor imageProcessor = new();
    private readonly HttpClient ccdHttp = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
    private bool busy;
    private string diagnostics = "尚未读取画面。";
    private void CopyDiagnostics_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(diagnostics);
            StatusMessage.Text = "CCD 诊断已复制。";
        }
        catch (System.Runtime.InteropServices.COMException) { StatusMessage.Text = "剪贴板被占用，请稍后重试。"; }
    }

    private readonly Dictionary<string, Dictionary<string, bool>> labels = new();
    private Dictionary<string, bool> expectedLabels => labels[activeRoi!.RoiId];
    private readonly HashSet<string> locked = new();
    private ChatTurn[] History(string id) => conversations.TryGetValue(id, out var history)
        ? history.Select(m => new ChatTurn(m.Role, m.Text)).ToArray() : [];
    private readonly ConfigStore configStore = new();
    private readonly AiClient aiClient;
    private readonly VisionHttpClient visionClient;
    private readonly Dictionary<string, List<(string Role, string Text)>> conversations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModelReply?> modelReplies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RoiConfig> roiConfigs = new(StringComparer.OrdinalIgnoreCase);

    private AppSettings settings = new();
    private SnapshotResponse? snapshot;
    private RoiDefinition? activeRoi;
    private RoiAnalysis? activeAnalysis;
    private CancellationTokenSource? autoTuneCancellation;
    // XAML 加载期间 TabControl 会先触发 SelectionChanged，此时后面的命名控件还没建好，
    // 必须从一开始就处于初始化状态，InitializeComponent 完成后再放开。
    private bool isInitializing = true;

    public MainWindow()
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 16);
        isInitializing = false;
        aiClient = new AiClient(httpClient);
        visionClient = new VisionHttpClient(ccdHttp, () => settings.VisionUrl);
        Loaded += async (_, _) => await RunAsync(InitializeAsync);
        Closed += (_, _) =>
        {
            Docking.Stop(this);
            autoTuneCancellation?.Cancel();
            activeAnalysis?.Crop.Dispose();
            ccdHttp.Dispose();
            httpClient.Dispose();
        };
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (busy) return;
        busy = true;
        void Enable(bool enabled)
        {
            LightButton.IsEnabled = RoiTabs.IsEnabled = SettingsButton.IsEnabled = ReconnectButton.IsEnabled = ReadSnapshotButton.IsEnabled =
                SamplePanel.IsEnabled = ConfigPanel.IsEnabled = ApplyButton.IsEnabled = SendButton.IsEnabled =
                AutoTuneButton.IsEnabled = ConversationPanel.IsEnabled = RoundsBox.IsEnabled = enabled;
        }
        Enable(false);
        try { await work(); }
        catch (OperationCanceledException) { StatusMessage.Text = "操作取消或请求超时，请检查服务。"; }
        catch (Exception e)
        {
            StatusMessage.Text = e.GetBaseException().Message;
            AddConversation(activeRoi?.RoiId ?? "全局画框", "system", StatusMessage.Text);
        }
        finally { busy = false; Enable(true); }
    }

    private async Task InitializeAsync()
    {
        try { settings = await settingsStore.LoadAsync(); }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException)
        {
            settings = new();
            AddConversation("全局画框", "system", "旧设置不可读，使用默认 CCD 端口。请重新保存模型配置。");
        }
        if (settings.Profiles.TryGetValue(settings.Provider, out var profile))
            settings.ApiKey = SettingsWindow.Unlock(profile);
        Docking.Start(this, settings);
        await ReconnectAsync();
    }

    private async Task ReconnectAsync()
    {
        var connected = false;
        diagnostics = $"VisionAiCopilot v5.1 | {DateTimeOffset.Now:O} | {settings.VisionUrl}";
        var step = "GET /api/health";
        var mode = "离线编程";
        try
        {
            StatusMessage.Text = "正在读取 CCD 静态画面…";
            using var healthTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var health = await visionClient.GetHealthAsync(healthTimeout.Token);
            if (!health.Ok || health.App != "CcdVisionStudio") throw new InvalidDataException("该端口不是 CcdVisionStudio 服务。");
            connected = true;
            mode = DisplayMode(health.WorkMode);
            diagnostics += $"\n{step} OK | CcdVisionStudio {health.Version} | {mode}";
            step = "GET /api/snapshot";
            var fresh = await visionClient.GetSnapshotAsync();
            diagnostics += $"\n{step} OK | {fresh.ImageWidth}×{fresh.ImageHeight} | ROI {fresh.Rois.Count} | Mark {fresh.Marks.Count}";
            step = "静态画面解析";
            foreach (var old in snapshot?.Rois ?? [])
            {
                if (fresh.Rois.Any(r => r.RoiId == old.RoiId && (r.X, r.Y, r.Width, r.Height) == (old.X, old.Y, old.Width, old.Height))) continue;
                conversations.Remove(old.RoiId); labels.Remove(old.RoiId); modelReplies.Remove(old.RoiId);
                locked.Remove(old.RoiId); roiConfigs.Remove(old.RoiId);
            }
            snapshot = fresh;
            mode = DisplayMode(fresh.WorkMode);
            StatusMessage.Text = $"已读取 {fresh.ImageName} | {fresh.ImageWidth}×{fresh.ImageHeight} | {fresh.Rois.Count} 个 ROI" + (fresh.Rois.Count == 0 ? "。可先在主程序添加检测框再读取。" : "");
            LoadTabs(fresh.SelectedRoiId);
        }
        catch (Exception e)
        {
            diagnostics += $"\n{step} FAILED | {e.GetType().Name} | {e.Message}";
            snapshot = null;
            LoadTabs(null);
            StatusMessage.Text = connected ? $"CCD 已连接，画面读取失败：{e.Message}" : $"请确认 CCD 已启用本机 HTTP，端口 {settings.Port}。{e.Message}";
        }
        finally { UpdateConnectionText(settings.VisionUrl, mode, connected); }
    }

    private void LoadTabs(string? selected)
    {
        isInitializing = true;
        try
        {
            while (RoiTabs.Items.Count > 1) RoiTabs.Items.RemoveAt(1);
            foreach (var roi in snapshot?.Rois ?? [])
            {
                roi.IsLocked = locked.Contains(roi.RoiId);
                RoiTabs.Items.Add(new TabItem { Tag = roi.RoiId, Header = BuildRoiHeader(roi) });
            }
            activeRoi = snapshot?.Rois.FirstOrDefault(r => r.RoiId == selected) ?? snapshot?.Rois.FirstOrDefault();
            if (activeRoi != null) SelectRoiTab(activeRoi.RoiId);
            else RoiTabs.SelectedIndex = 0;
        }
        finally { isInitializing = false; }
        RefreshActiveRoi();
    }

    private static FrameworkElement BuildRoiHeader(RoiDefinition roi)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (roi.IsLocked)
        {
            panel.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = new SolidColorBrush(Color.FromRgb(0x59, 0xD4, 0x99)), Margin = new Thickness(0, 0, 5, 0) });
        }

        panel.Children.Add(new TextBlock { Text = roi.RoiId, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0x9C, 0x9D)) });
        return panel;
    }

    private void SelectRoiTab(string roiId)
    {
        var tab = RoiTabs.Items.OfType<TabItem>().FirstOrDefault(item => string.Equals(item.Tag as string, roiId, StringComparison.OrdinalIgnoreCase));
        if (tab is not null)
        {
            RoiTabs.SelectedItem = tab;
        }
    }

    private void RoiTabs_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isInitializing || e.Source != RoiTabs)
        {
            return;
        }

        var tab = RoiTabs.SelectedItem as TabItem;
        activeRoi = snapshot?.Rois.FirstOrDefault(roi => string.Equals(roi.RoiId, tab?.Tag as string, StringComparison.OrdinalIgnoreCase));
        RefreshActiveRoi();
    }

    private void RefreshActiveRoi()
    {
        if (RoiImage is null || OverlayImage is null || MetricsText is null
            || SamplePanel is null || ConfigPanel is null || ConversationPanel is null)
        {
            return;
        }

        activeAnalysis?.Crop.Dispose();
        activeAnalysis = null;
        Preview.Visibility = snapshot == null ? Visibility.Collapsed : Visibility.Visible;
        RegionInfo.Visibility = Actions.Visibility = activeRoi == null ? Visibility.Collapsed : Visibility.Visible;
        OverlayColumn.Width = new GridLength(0);
        ExposureLine.Text = "";
        ExposureWarning.Visibility = Visibility.Collapsed;
        OverlayImage.Source = RoiImage.Source = null;
        MetricsText.Text = "暂无数据";
        SamplePanel.Children.Clear(); ConfigPanel.Children.Clear();
        if (snapshot is null || activeRoi is null)
        {
            RoiImage.Source = snapshot == null ? null : ToBitmap(snapshot.RawImageBase64);
            if (snapshot != null)
            {
                using var frame = imageProcessor.DecodePng(snapshot.RawImageBase64);
                using var gray = new Mat();
                Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
                RegionInfo.Visibility = Visibility.Visible;
                RenderMetrics(imageProcessor.CalculateMetrics(gray));
            }
            OverlayImage.Source = null;
            RenderConversation("全局画框");
            return;
        }

        try
        {
            using var fullImage = imageProcessor.DecodePng(snapshot.RawImageBase64);
            activeAnalysis = imageProcessor.Analyze(fullImage, activeRoi, snapshot.LastResult);
            RoiImage.Source = ToBitmap(activeAnalysis.Crop.Base64Png);
            if (snapshot.ResultOverlayBase64 != null)
            {
                OverlayColumn.Width = new GridLength(1, GridUnitType.Star);
                OverlayImage.Source = ToBitmap(GetOverlayCropBase64(activeRoi, activeAnalysis.Crop.Base64Png));
            }
            diagnostics += $"\nROI {activeRoi.Width}×{activeRoi.Height} | pixels {activeAnalysis.Metrics.PixelCount}";
            RenderMetrics(activeAnalysis.Metrics);
            RenderSamples();
            RenderConfigActions();
            RenderConversation(activeRoi.RoiId);
        }
        catch (Exception exception)
        {
            activeAnalysis?.Crop.Dispose(); activeAnalysis = null;
            RenderConversation(activeRoi.RoiId);
            StatusMessage.Text = $"ROI 图像不可用：{exception.Message}";
            diagnostics += $"\nROI FAILED | {exception.GetType().Name} | {exception.Message}";
        }
    }

    private void RenderConversation(string key)
    {
        if (ConversationPanel is null)
        {
            return;
        }

        ConversationPanel.Children.Clear();
        if (!conversations.TryGetValue(key, out var messages) || messages.Count == 0)
        {
            AddConversationVisual("assistant", key == "全局画框" ? (snapshot == null ? "请先在左侧软件取图，再读取画面。" : "已同步整板，输入要检查的部位。") : "这个区域要检查什么？");
            return;
        }

        foreach (var message in messages)
        {
            AddConversationVisual(message.Role, message.Text);
        }
        if (modelReplies.GetValueOrDefault(key) is { } reply) RenderQuickReplies(reply, key);
    }

    private void AddConversation(string key, string role, string text)
    {
        if (!conversations.TryGetValue(key, out var messages))
        {
            messages = [];
            conversations[key] = messages;
        }

        messages.Add((role, text));
        if (string.Equals(key, activeRoi?.RoiId, StringComparison.OrdinalIgnoreCase) || (activeRoi is null && key == "全局画框"))
        {
            RenderConversation(key);
        }
    }

    private void AddConversationVisual(string role, string text)
    {
        var block = new Border
        {
            Background = role == "user" ? new SolidColorBrush(Color.FromRgb(0x11, 0x12, 0x14)) : new SolidColorBrush(Color.FromRgb(0x07, 0x08, 0x0A)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x30, 0x31)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Padding = role == "user" ? new Thickness(12, 8, 12, 8) : new Thickness(0, 4, 0, 4),
            Margin = new Thickness(0, 0, 0, 7)
        };
        block.Child = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            LineHeight = 21,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0x9C, 0x9D))
        };
        ConversationPanel.Children.Add(block);
    }

    private void RenderMetrics(RoiMetrics metrics)
    {
        ExposureLine.Text = $"过曝 {metrics.OverexposedRatio:P1}   |   暗部 {metrics.UnderexposedRatio:P1}   |   Otsu {metrics.OtsuThreshold:0}";
        var warning = metrics.UnderexposedRatio > .5 && metrics.P50 <= 15 ? "暗部细节可能丢失，复核光照后再判定。" :
            metrics.OverexposedRatio > .4 ? "高光覆盖过大，检查反光和入射角。" :
            metrics.OverexposedRatio > .1 ? "部分高光已饱和，请复核焊点细节。" : "";
        ExposureWarning.Text = warning;
        ExposureWarning.Visibility = warning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var targets = string.Join("\n", metrics.Targets.Select((t, i) => $"#{i + 1}   {t.AreaPx:0.##} px²   {t.X},{t.Y}   {t.Width}×{t.Height}   {t.Score:0.###}"));
        MetricsText.Text = $"均值 {metrics.Mean:F1}   σ {metrics.StandardDeviation:F1}   锐度 {metrics.LaplacianVariance:F1}   噪声 {metrics.HighFrequencyNoiseEstimate:F1}\n" +
            $"P5 {metrics.P5}   P50 {metrics.P50}   P95 {metrics.P95}\n" + targets;
    }

    private void RenderSamples()
    {
        SamplePanel.Children.Clear();
        if (snapshot is null)
        {
            return;
        }

        labels.TryAdd(activeRoi!.RoiId, new());
        var samples = new List<SampleImage> { new() { ImageId = snapshot.ImageId, ImageName = string.IsNullOrWhiteSpace(snapshot.ImageName) ? "当前图" : snapshot.ImageName } };
        samples.AddRange(snapshot.SampleLibrary);
        foreach (var sample in samples.GroupBy(item => item.ImageId, StringComparer.OrdinalIgnoreCase).Select(group => group.First()))
        {
            var row = new DockPanel { Width = Math.Max(292, MainScroll.ActualWidth - 64), Margin = new Thickness(0, 0, 0, 8) };
            foreach (var ok in new[] { false, true })
            {
                var chosen = expectedLabels.TryGetValue(sample.ImageId, out var current) && current == ok;
                var button = new Button { Content = ok ? "OK" : "NG", Style = (Style)FindResource("QuietButton"), Width = 54, Height = 28, Margin = new Thickness(8, 0, 0, 0) };
                if (chosen) button.Foreground = button.BorderBrush = (Brush)FindResource(ok ? "SuccessGreen" : "CoralPulse");
                button.Click += (_, _) => { if (chosen) expectedLabels.Remove(sample.ImageId); else expectedLabels[sample.ImageId] = ok; RenderSamples(); };
                DockPanel.SetDock(button, Dock.Right); row.Children.Add(button);
            }
            row.Children.Add(new TextBlock { Text = sample.ImageName, ToolTip = sample.ImageName, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)FindResource("Ash") });
            SamplePanel.Children.Add(row);
        }
    }

    private void RenderConfigActions()
    {
        ConfigPanel.Children.Clear();
        if (activeRoi is null)
        {
            return;
        }

        foreach (var path in configStore.ListVersions(activeRoi.RoiId))
        {
            var version = Path.GetFileNameWithoutExtension(path);
            var button = new Button
            {
                Style = (Style)FindResource("QuietButton"),
                Content = $"回退 {version}",
                Height = 28,
                Margin = new Thickness(0, 0, 6, 6)
            };
            button.Click += async (_, _) => await RunAsync(() => RollbackAsync(version));
            ConfigPanel.Children.Add(button);
        }

        var openButton = new Button { Style = (Style)FindResource("QuietButton"), Content = "打开目录", Height = 28, Margin = new Thickness(0, 0, 6, 6) };
        openButton.Click += (_, _) => OpenConfigDirectory();
        ConfigPanel.Children.Add(openButton);
        var copyButton = new Button { Style = (Style)FindResource("QuietButton"), Content = "复制到同类 ROI", Height = 28, Margin = new Thickness(0, 0, 6, 6) };
        copyButton.Click += async (_, _) => await RunAsync(CopyToNextRoiAsync);
        ConfigPanel.Children.Add(copyButton);
    }

    private async Task RollbackAsync(string version)
    {
        if (activeRoi is null)
        {
            return;
        }

        var config = await configStore.LoadAsync(activeRoi.RoiId, version);
        if (config.RoiId != activeRoi.RoiId) throw new InvalidDataException("历史版本与当前 ROI 不匹配。");
        await ApplyAndRetryAsync(config, rollback: true);
    }

    private void OpenConfigDirectory()
    {
        if (activeRoi is null)
        {
            return;
        }

        var directory = configStore.DirectoryFor(activeRoi.RoiId);
        Directory.CreateDirectory(directory);
        Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
    }

    private async Task CopyToNextRoiAsync()
    {
        if (snapshot is null || activeRoi is null)
        {
            return;
        }

        var target = snapshot.Rois.FirstOrDefault(roi =>
            !string.Equals(roi.RoiId, activeRoi.RoiId, StringComparison.OrdinalIgnoreCase) &&
            roi.Width == activeRoi.Width && roi.Height == activeRoi.Height);
        if (target is null)
        {
            StatusMessage.Text = "暂无可复制的同类 ROI";
            return;
        }

        var source = roiConfigs.GetValueOrDefault(activeRoi.RoiId) ?? modelReplies.GetValueOrDefault(activeRoi.RoiId)?.RoiConfig;
        if (source is null)
        {
            StatusMessage.Text = "当前 ROI 暂无可复制版本";
            return;
        }

        var copied = CloneConfig(source);
        copied.RoiId = target.RoiId;
        copied.ConfigVersion = ConfigStore.NextVersion(configStore.ListVersions(target.RoiId));
        await configStore.SaveAsync(copied);
        roiConfigs[target.RoiId] = copied;
        StatusMessage.Text = $"已复制到 {target.RoiId} 的 {copied.ConfigVersion}，未自动下发";
    }

    private async Task RequestGlobalAdviceAsync()
    {
        if (snapshot is null)
        {
            return;
        }

        try
        {
            var reply = await aiClient.RequestGlobalAsync(settings, snapshot, history: History("全局画框"));
            modelReplies["全局画框"] = reply;
            AddConversation("全局画框", "assistant", reply.AssistantMessage);

        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException or InvalidOperationException)
        {
            AddConversation("全局画框", "system", $"模型调用失败：{exception.Message}");
        }
    }

    private void RenderQuickReplies(ModelReply reply, string key)
    {
        if (!string.Equals(key, activeRoi?.RoiId, StringComparison.OrdinalIgnoreCase) && !(activeRoi is null && key == "全局画框"))
        {
            return;
        }

        var panel = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var quickReply in reply.QuickReplies.Take(4))
        {
            var button = new Button
            {
                Style = (Style)FindResource("QuietButton"),
                Content = quickReply.Label,
                Margin = new Thickness(0, 0, 6, 6),
                Height = 28
            };
            button.Click += async (_, _) => await RunAsync(() => HandleQuickReplyAsync(quickReply, key));
            panel.Children.Add(button);
        }

        ConversationPanel.Children.Add(panel);
    }

    private async Task HandleQuickReplyAsync(QuickReply reply, string key)
    {
        switch (reply.ActionType)
        {
            case "sync_snapshot":
                await ReconnectAsync();
                break;
            case "apply_config":
                await ApplyAsync();
                break;
            case "start_auto_tune":
                await AutoTuneAsync();
                break;
            case "lock_roi":
                if (activeRoi != null)
                {
                    if (!locked.Add(key)) locked.Remove(key);
                    activeRoi.IsLocked = locked.Contains(key);
                    if (RoiTabs.SelectedItem is TabItem tab) tab.Header = BuildRoiHeader(activeRoi);
                    AddConversation(key, "system", activeRoi.IsLocked ? "已在助手中标记完成。" : "已取消标记。");
                }
                break;
            default:
                InputBox.Text = string.IsNullOrWhiteSpace(reply.Payload) ? reply.Label : reply.Payload;
                InputBox.Focus();
                break;
        }
    }

    private async Task ApplyAsync()
    {
        if (activeRoi is null || snapshot is null)
        {
            StatusMessage.Text = "先同步左侧画面并选择 ROI";
            return;
        }

        if (IsOnlineImagingBlocked())
        {
            await RequestHardwareAdviceAsync();
            return;
        }

        var reply = modelReplies.GetValueOrDefault(activeRoi.RoiId);
        if (reply?.RoiConfig is null)
        {
            StatusMessage.Text = "模型尚未返回可应用的 roi_config";
            return;
        }

        var config = CloneConfig(reply.RoiConfig);
        config.RoiId = activeRoi.RoiId;
        config.ConfigVersion = ConfigStore.NextVersion(configStore.ListVersions(activeRoi.RoiId));
        await ApplyAndRetryAsync(config);
    }

    private async Task RefreshAfterTrialAsync(string roiId)
    {
        var updated = await visionClient.GetSnapshotAsync();
        if (updated.ImageId != snapshot?.ImageId) throw new InvalidOperationException("画面已变化，请重新读取。");
        snapshot = updated;
        LoadTabs(roiId);
    }

    private async Task ApplyAndRetryAsync(RoiConfig config, bool rollback = false)
    {
        if (snapshot == null || activeRoi == null || activeAnalysis == null || config.RoiId != activeRoi.RoiId)
            throw new InvalidDataException("当前检测框没有有效画面。");
        var key = config.RoiId;
        var trial = new CcdTrials(visionClient);
        var sample = new SampleExpectation { ImageId = snapshot.ImageId, ImageName = snapshot.ImageName, ExpectedIsOk = true };
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!rollback) await configStore.SaveAsync(config);
            RenderConfigActions();
            try
            {
                var result = (await trial.ExecuteAsync(snapshot, config, [sample])).Single();
                roiConfigs[key] = CloneConfig(config);
                modelReplies[key] = new ModelReply { RoiConfig = CloneConfig(config) };
                await RefreshAfterTrialAsync(key);
                StatusMessage.Text = $"{key} | {config.ConfigVersion} | {(result.ActualIsOk ? "OK" : "NG")}";
                AddConversation(key, "assistant", StatusMessage.Text + "  " + string.Join("；", result.RoiResult!.Algorithms.Select(a => a.Summary)));
                return;
            }
            catch (HttpRequestException ex) when (!rollback && attempt == 0 && ex.StatusCode == System.Net.HttpStatusCode.BadRequest && settings.Model.Length > 0)
            {
                AddConversation(key, "system", ex.Message + "，请求模型修正一次。");
                var correction = await aiClient.RequestRoiAsync(settings, snapshot, activeRoi, activeAnalysis, false, [],
                    validationError: ex.Message, history: History(key), config: config);
                config = correction.RoiConfig ?? throw new InvalidDataException("模型没有给出修正方案。");
                config.RoiId = key;
                config.ConfigVersion = ConfigStore.NextVersion(configStore.ListVersions(key));
                modelReplies[key] = correction;
            }
        }
    }

    private async Task AutoTuneAsync()
    {
        if (activeRoi == null || snapshot == null || activeAnalysis == null) throw new InvalidOperationException("请先同步并选择有效 ROI。");
        if (IsOnlineImagingBlocked()) { await RequestHardwareAdviceAsync(); return; }
        if (!int.TryParse(RoundsBox.Text, out var rounds) || rounds is < 1 or > 50) throw new ArgumentException("最大轮次为 1~50。");
        AiClient.Endpoint(settings);
        var key = activeRoi.RoiId;
        var samples = snapshot.SampleLibrary.Prepend(new SampleImage { ImageId = snapshot.ImageId, ImageName = snapshot.ImageName })
            .DistinctBy(x => x.ImageId).Where(x => expectedLabels.ContainsKey(x.ImageId))
            .Select(x => new SampleExpectation { ImageId = x.ImageId, ImageName = x.ImageName, ExpectedIsOk = expectedLabels[x.ImageId] }).ToList();
        if (samples.Count == 0) throw new InvalidOperationException("请至少标记一张样本的预期 OK 或 NG。");
        autoTuneCancellation = new CancellationTokenSource();
        var ct = autoTuneCancellation.Token;
        BatchSection.IsExpanded = true;
        AutoTuneButton.IsEnabled = true;
        AutoTuneButton.Content = "停止调试";
        AutoTuneButton.BringIntoView();
        AutoTuneButton.Style = (Style)FindResource("DangerButton");
        try
        {
            var initial = modelReplies.GetValueOrDefault(key)?.RoiConfig ?? roiConfigs.GetValueOrDefault(key);
            if (initial == null)
            {
                var reply = await aiClient.RequestRoiAsync(settings, snapshot, activeRoi, activeAnalysis, true, [], ct,
                    history: History(key), expectations: samples);
                AddConversation(key, "assistant", reply.AssistantMessage);
                initial = reply.RoiConfig ?? throw new InvalidDataException("请在当前 ROI 会话明确检测目标，再启动调试。");
            }
            var seed = CloneConfig(initial);
            seed.RoiId = key;
            seed.ConfigVersion = ConfigStore.NextVersion(configStore.ListVersions(key));
            var trials = new CcdTrials(visionClient);
            var result = await new AutoTuneCoordinator().RunAsync(seed, samples, rounds,
                (config, selected, token) => trials.ExecuteAsync(snapshot, config, selected, token),
                async (config, results, round, token) =>
                {
                    var reply = await aiClient.RequestRoiAsync(settings, snapshot, activeRoi, activeAnalysis, true, results, token,
                        history: History(key), config: config, expectations: samples);
                    AddConversation(key, "assistant", $"第 {round} 轮：{reply.AssistantMessage}");
                    return new ModelTuneDecision { NextConfig = reply.RoiConfig, AutoTuneConverged = reply.AutoTuneConverged };
                },
                row => AddConversation(key, "assistant", $"{row.ConfigVersion} | NG {row.NgCount - row.NgMisses}/{row.NgCount} | OK {row.Evaluations.Count(e => e.Expectation.ExpectedIsOk && e.ActualIsOk)}/{row.Evaluations.Count - row.NgCount}"),
                ct, async config => { await configStore.SaveAsync(config, ct); RenderConfigActions(); });
            var best = CloneConfig(result.BestRound!.Config);
            roiConfigs[key] = best;
            modelReplies[key] = new ModelReply { RoiConfig = best };
            await RefreshAfterTrialAsync(key);
            StatusMessage.Text = result.Converged ? "闭环收敛，请人工复核。" : result.Summary;
            AddConversation(key, "system", StatusMessage.Text);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            StatusMessage.Text = "调试已停止。已发出的检测可能仍在执行，请重新读取画面。";
        }
        finally
        {
            autoTuneCancellation.Dispose();
            autoTuneCancellation = null;
            AutoTuneButton.Content = "开始自动调试";
            AutoTuneButton.Style = (Style)FindResource("QuietButton");
        }
    }

    private bool IsOnlineImagingBlocked()
    {
        if (snapshot?.WorkMode != "online_camera" || activeAnalysis is null)
        {
            return false;
        }

        var metrics = activeAnalysis.Metrics;
        return metrics.OverexposedRatio > 0.15 || metrics.UnderexposedRatio > 0.15 ||
            metrics.HighFrequencyNoiseEstimate > 10 || metrics.LaplacianVariance < 5;
    }

    private async void LightingClick(object sender, RoutedEventArgs e) => await RunAsync(RequestHardwareAdviceAsync);

    private Task RequestHardwareAdviceAsync()
    {
        var dialog = new LightingWindow(visionClient, aiClient, settings, activeRoi?.RoiId) { Owner = this };
        dialog.ShowDialog();
        return Task.CompletedTask;
    }

    private static RoiConfig CloneConfig(RoiConfig source)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(source, JsonDefaults.Options);
        return System.Text.Json.JsonSerializer.Deserialize<RoiConfig>(json, JsonDefaults.Options) ?? throw new InvalidDataException("配置复制失败");
    }

    private async void Reconnect_OnClick(object sender, RoutedEventArgs e) => await RunAsync(ReconnectAsync);

    private async void Apply_OnClick(object sender, RoutedEventArgs e) => await RunAsync(ApplyAsync);

    private async void AutoTune_OnClick(object sender, RoutedEventArgs e)
    {
        if (autoTuneCancellation is not null)
        {
            autoTuneCancellation.Cancel();
            return;
        }

        await RunAsync(AutoTuneAsync);
    }

    private async void Send_OnClick(object sender, RoutedEventArgs e) => await RunAsync(SendAsync);
    private async Task SendAsync()
    {
        var text = InputBox.Text.Trim();
        if (text.Length == 0) return;
        if (snapshot == null) throw new InvalidOperationException("请先读取左侧画面。");
        AiClient.Endpoint(settings);
        if (activeRoi == null && MessageBox.Show(this, "全局画框将把当前整张原图发送到模型服务。继续吗？", "全局画框", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        var key = activeRoi?.RoiId ?? "全局画框";
        InputBox.Clear();
        AddConversation(key, "user", text);
        StatusMessage.Text = "正在请求模型…";
        if (activeRoi == null) await RequestGlobalAdviceAsync();
        else
        {
            if (activeAnalysis == null) throw new InvalidOperationException("ROI 无有效图像，请重新同步。");
            if (IsOnlineImagingBlocked()) { await RequestHardwareAdviceAsync(); return; }
            var reply = await aiClient.RequestRoiAsync(settings, snapshot, activeRoi, activeAnalysis, false, [],
                history: History(key), config: roiConfigs.GetValueOrDefault(key));
            modelReplies[key] = reply;
            AddConversation(key, "assistant", reply.AssistantMessage);
            if (!string.IsNullOrWhiteSpace(reply.OfflineHardwareNote)) AddConversation(key, "assistant", reply.OfflineHardwareNote);
        }
        StatusMessage.Text = modelReplies.GetValueOrDefault(key)?.RoiConfig != null ? "方案已生成，可应用并试跑。" : "请查看会话。";
        MainScroll.ScrollToTop();
    }

    private async void Input_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            Send_OnClick(sender, new RoutedEventArgs());
            await Task.CompletedTask;
        }
    }

    private void Manual_OnClick(object sender, RoutedEventArgs e) => new ManualWindow(PromptCatalog.ManualJson) { Owner = this }.ShowDialog();

    private async void Settings_OnClick(object sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(settings, settingsStore, aiClient) { Owner = this };
        if (window.ShowDialog() == true)
        {
            bool reconnect = window.Settings.Port != settings.Port || snapshot == null;
            settings = window.Settings;
            Docking.Start(this, settings);
            if (reconnect) await RunAsync(ReconnectAsync);
            else StatusMessage.Text = string.IsNullOrWhiteSpace(settings.Model) ? "设置已保存" : $"当前模型  {settings.Model}";
        }
    }

    private void TitleBar_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Minimize_OnClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_OnClick(object sender, RoutedEventArgs e) => Close();

    private void UpdateConnectionText(string baseUrl, string mode, bool connected)
    {
        var uri = Uri.TryCreate(baseUrl, UriKind.Absolute, out var parsed) ? parsed : null;
        var host = uri?.Host ?? "127.0.0.1";
        var port = uri?.Port ?? settings.Port;
        ConnectionText.Text = $"{host}:{port} | {mode}";
        ConnectionDot.Fill = new SolidColorBrush(connected ? Color.FromRgb(0x59, 0xD4, 0x99) : Color.FromRgb(0x6A, 0x6B, 0x6C));
    }

    private static string DisplayMode(string mode) => mode == "online_camera" ? "在线实拍" : "离线编程";

    internal static BitmapImage ToBitmap(string base64)
    {
        var image = new BitmapImage();
        using var stream = new MemoryStream(Convert.FromBase64String(base64));
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private string GetOverlayCropBase64(RoiDefinition roi, string fallback)
    {
        if (string.IsNullOrWhiteSpace(snapshot?.ResultOverlayBase64))
        {
            return snapshot?.SelectedRoiId == roi.RoiId ? snapshot.SelectedRoiPreprocBase64 ?? fallback : fallback;
        }

        try
        {
            using var overlay = imageProcessor.DecodePng(snapshot.ResultOverlayBase64);
            using var crop = imageProcessor.CropWithContext(overlay, roi, snapshot.LastResult?.MarkResult);
            return crop.Base64Png;
        }
        catch (Exception exception) when (exception is FormatException or InvalidDataException or OpenCvSharpException)
        {
            return fallback;
        }
    }
}
