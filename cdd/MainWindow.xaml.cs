using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Text.Json;
using Microsoft.Win32;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;
using Point = System.Windows.Point;
using Window = System.Windows.Window;
using Rect = OpenCvSharp.Rect;
using Image = System.Windows.Controls.Image;
using Panel = System.Windows.Controls.Panel;
using Button = System.Windows.Controls.Button;
using Path = System.IO.Path;
using Orientation = System.Windows.Controls.Orientation;
namespace Studio;

public partial class MainWindow : Window
{
    readonly Station state = new();
    readonly ICameraSource camera = new OpenCvUvcCameraSource();
    readonly List<(Frame frame, LastResult result)> summary = [];
    readonly string samples = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CcdVisionStudio", "Samples");
    LocalApi? api;
    int device, port = 18080;
    bool preview, batchView;
    readonly DispatcherTimer toast = new() { Interval = TimeSpan.FromSeconds(4) };
    static Brush ColorOf(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    static readonly Brush White = Brushes.White, Muted = ColorOf("#6a6b6c"), Ash = ColorOf("#9c9c9d"), Green = ColorOf("#59d499"), Red = ColorOf("#ff6363"), Slate = ColorOf("#2f3031"), Blue = ColorOf("#56c2ff"), Amber = ColorOf("#E59400");
    const string Plus = "M7,1 V13 M1,7 H13", Cross = "M2,2 L12,12 M12,2 L2,12", Play = "M3,1 L12,7 3,13 Z", Down = "M1,4 L7,10 13,4", Up = "M1,10 L7,4 13,10", Save = "M1,1 H10 L13,4 V13 H1 Z M4,13 V8 H10 V13 M4,1 V5 H9 V1", Open = "M1,12 V2 H6 L8,4 H13 V6 M1,12 L4,6 H14 L11,12 Z", Tune = "M0,3 H4 M7,3 H14 M0,11 H8 M11,11 H14 M4,1 H7 V5 H4 Z M8,9 H11 V13 H8 Z";
    static StackPanel Row() => new() { Orientation = Orientation.Horizontal };
    static TextBlock Label(string text, Brush? color = null, bool mono = false) => new() { Text = text, Foreground = color ?? Ash, VerticalAlignment = VerticalAlignment.Center, FontFamily = mono ? (FontFamily)Application.Current.FindResource("Mono") : new("Inter, Segoe UI, Microsoft YaHei UI") };
    void Guard(Action action) { try { action(); } catch (Exception ex) { Tell(ex.GetBaseException().Message, true); } }
    void Tell(string message, bool error = false)
    {
        Notice.Text = message; Notice.Foreground = error ? Red : White; Notice.Visibility = Visibility.Visible; toast.Stop(); toast.Start();
    }
    Button Btn(Panel parent, string title, Action click, string? icon = null, bool selected = false)
    {
        var b = new Button();
        var row = Row();
        if (icon != null)
        {
            var path = new System.Windows.Shapes.Path { Data = Geometry.Parse(icon), StrokeThickness = 1.25, StrokeLineJoin = PenLineJoin.Round, Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, title.Length > 0 ? 6 : 0, 0) };
            path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { Source = b });
            row.Children.Add(path);
        }
        if (title.Length > 0) row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        b.Content = row;
        if (selected) { b.Background = ColorOf("#1b1c1e"); b.Foreground = White; b.BorderBrush = ColorOf("#454647"); }
        b.Click += (_, _) => { Keyboard.ClearFocus(); Guard(click); };
        parent.Children.Add(b); return b;
    }
    public MainWindow()
    {
        InitializeComponent();
        toast.Tick += (_, _) => { toast.Stop(); Notice.Visibility = Visibility.Collapsed; };
        Closed += (_, _) => { api?.Dispose(); camera.Dispose(); };
        state.Updated = () => { summary.Clear(); AfterRun(); };
        Btn(WindowButtons, "", () => WindowState = WindowState.Minimized, "M2,7 H12");
        Btn(WindowButtons, "", () => WindowState = WindowState == WindowState.Normal ? WindowState.Maximized : WindowState.Normal, "M2,2 H12 V12 H2 Z");
        Btn(WindowButtons, "", Close, Cross);
        void Divide() => Toolbar.Children.Add(new Border { Background = Slate, Width = 1, Margin = new(8, 4, 16, 4) });
        Btn(Toolbar, "拍照取图", () => Snap(false), "M1,4 H4 L5,2 H9 L10,4 H13 V12 H1 Z M10,8 A3,3 0 1 1 4,8 A3,3 0 1 1 10,8");
        Btn(Toolbar, "相机调参", CameraPanel, Tune);
        Btn(Toolbar, "导入离线图片", Import, Open);
        Btn(Toolbar, "存为样本", SaveSample, Save); Divide();
        Btn(Toolbar, "添加 Mark", () => Draw("mark"), "M7,0 V14 M0,7 H14 M2,2 H12 V12 H2 Z");
        Btn(Toolbar, "添加检测框", () => Draw("roi"), "M1,2 H13 V12 H1 Z M4,7 H10 M7,4 V10");
        Btn(Toolbar, "导入 Config", LoadConfig, Open);
        Btn(Toolbar, "保存程序", SaveRecipe, Save); Divide();
        var trigger = Btn(Toolbar, "触发检测", () => Snap(true), Play);
        trigger.Tag = "Primary"; trigger.Background = ColorOf("#e6e6e6"); trigger.Foreground = ColorOf("#454647"); trigger.ToolTip = "F5";
        Btn(Toolbar, "测试选中框", () => Test(state.Selected ?? throw new ArgumentException("请先选择检测框")), "M1,5 V1 H5 M9,1 H13 V5 M13,9 V13 H9 M5,13 H1 V9 M4,7 L6,9 10,5");
        Btn(Toolbar, "测试当前 FOV", () => Test(), "M1,2 H13 V12 H1 Z M4,7 L6,9 10,5");
        Btn(Toolbar, "测试所有 FOV", BatchTest, "M1,1 H10 V10 H1 Z M4,13 H13 V4"); Divide();
        Btn(Toolbar, "设置", Settings, Tune);
        Loaded += (_, _) => Guard(() =>
        {
            Directory.CreateDirectory(samples);
            foreach (var file in Directory.GetFiles(samples, "*.png").OrderBy(s => s)) Guard(() => AddFile(file));
            if (state.Gallery.Count > 0) Switch(state.Gallery[0]); else Refresh();
        });
    }
    void AddFile(string file)
    {
        using var m = Cv2.ImDecode(File.ReadAllBytes(file), ImreadModes.Color);
        state.Gallery.Add(Frame.From(m, Path.GetFileName(file), $"FOV {state.Gallery.Count + 1}"));
    }
    void Import()
    {
        var d = new OpenFileDialog { Multiselect = true, Filter = "图像|*.png;*.bmp;*.jpg;*.jpeg" };
        if (d.ShowDialog(this) != true) return;
        int start = state.Gallery.Count;
        foreach (var file in d.FileNames) Guard(() => AddFile(file));
        if (state.Gallery.Count > start) { summary.Clear(); Switch(state.Gallery[start]); }
    }
    void SaveSample()
    {
        var f = state.Require(); Directory.CreateDirectory(samples);
        string name = $"{DateTime.Now:yyyyMMdd_HHmmss_fff}_{(state.Last == null ? "sample" : state.Last.Result.OverallOk ? "OK" : "NG")}.png";
        var path = Path.Combine(samples, name);
        File.WriteAllBytes(path, Convert.FromBase64String(f.Png)); AddFile(path); summary.Clear(); Footer(); Tell("已保存 " + name);
    }
    void Switch(Frame f) { state.Show(f); preview = false; batchView = false; tool = ""; Refresh(true); }
    void Snap(bool run)
    {
        try
        {
            camera.Connect(device);
            using var m = camera.Capture();
            var frame = Frame.From(m, $"CAM {device} · {DateTime.Now:HH:mm:ss}", state.Current?.FovId ?? "FOV 1", camera.Parameters(m));
            state.Show(frame);
        }
        catch
        {
            Changed();
            Verdict.Text = " 取图失败 ";
            Verdict.Foreground = Red;
            throw;
        }
        preview = false;
        batchView = false;
        tool = "";
        if (run) Test(); else Refresh(true);
    }
    void Test(Roi? only = null)
    {
        state.Last = null;
        try { state.Last = state.Inspect(state.Require(), only); }
        finally { AfterRun(); }
    }
    void AfterRun() { preview = false; batchView = false; tool = ""; Bottom.Visibility = Visibility.Visible; Refresh(); }
    void BatchTest()
    {
        if (state.Gallery.Count == 0) throw new ArgumentException("请先导入图片或保存样本");
        summary.Clear();
        foreach (var f in state.Gallery)
        {
            var run = state.Inspect(f); summary.Add((f, run.Result));
            if (state.Current == f) state.Last = run;
        }
        if (!state.Gallery.Contains(state.Require())) state.Last = state.Inspect(state.Require());
        batchView = true; preview = false; Bottom.Visibility = Visibility.Visible; Refresh();
    }
    void LoadConfig()
    {
        var d = new OpenFileDialog { Filter = "Config / 程序|*.json" };
        if (d.ShowDialog(this) != true) return;
        string json = File.ReadAllText(d.FileName);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("roi_id", out _)) { state.Handle("POST /api/apply-config", json); return; }
        var recipe = JsonSerializer.Deserialize<Recipe>(json, Recipe.Json)!; recipe.Validate();
        state.Recipe = recipe; state.Selection = recipe.Rois.FirstOrDefault(); Changed(); Refresh();
    }
    void SaveRecipe()
    {
        state.Recipe.Validate();
        var d = new SaveFileDialog { Filter = "检测程序|*.json", FileName = "program.json" };
        if (d.ShowDialog(this) == true) File.WriteAllText(d.FileName, JsonSerializer.Serialize(state.Recipe, new JsonSerializerOptions(Recipe.Json) { WriteIndented = true }));
    }
    void Changed()
    {
        state.Last = null; summary.Clear(); preview = false; batchView = false; Render(); Footer();
    }
    void Refresh(bool fit = false) { BuildSide(); Footer(); Render(fit); }
    void KeyAction(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5) { e.Handled = true; Keyboard.ClearFocus(); Guard(() => Snap(true)); return; }
        if (Keyboard.FocusedElement is TextBox) return;
        if (e.Key == Key.Escape) { tool = ""; drag = ""; ghost = null; Stage.ReleaseMouseCapture(); Render(); return; }
        if (e.Key == Key.Delete) { Remove(); return; }
        if (state.Selection is not Box b || state.Current == null || preview) return;
        int dx = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0, dy = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
        if (dx + dy != 0) { e.Handled = true; Guard(() => Place(b, new(b.X + dx, b.Y + dy, b.W, b.H))); }
    }
    readonly Dictionary<string, BitmapImage> thumbnails = new();
    void Footer()
    {
        Mode.Text = state.Mode == "online_camera" ? "在线取图" : "离线";
        if (api != null) Mode.Text += $"    |    HTTP  {api.Port}";
        if (state.CaptureForLighting != null) Mode.Text += "    |    允许抓拍";
        var f = state.Current; var r = state.Last?.Result; var m = r?.MarkResult;
        Meta.Text = f == null ? "" : $"{f.FovId}  |  {f.Width}×{f.Height}  |  {f.Name}";
        if (r != null)
        {
            if (state.Recipe.Marks.Count > 0) Meta.Text += m!.Matched ? $"  |  MARK OK ({m.Dx:+0.0;-0.0;0},{m.Dy:+0.0;-0.0;0}) {m.AngleDeg:F2}°  {m.Score:F3}" : "  |  MARK NG";
            Meta.Text += $"  |  {r.TotalMs:F1}ms";
        }
        Verdict.Text = r == null ? "" : (r.OverallOk ? " OK " : " NG ") + (r.RoiResults.Count < state.Recipe.Rois.Count ? "选中框 " : "") + (m!.Matched ? "" : "Mark 失配 ") + (r.RoiResults.Count == 0 ? "未设置检测框 " : "");
        Verdict.Foreground = r?.OverallOk == true ? Green : Red;
        Tabs.Children.Clear();
        Btn(Tabs, "FOV / 样本图库", () => Bottom.Visibility = Bottom.IsVisible ? Visibility.Collapsed : Visibility.Visible, Bottom.IsVisible ? Down : Up);
        Btn(Tabs, "检出明细", () => { Bottom.Visibility = Visibility.Visible; batchView = false; Footer(); }, selected: !batchView);
        if (summary.Count > 0) Btn(Tabs, "全 FOV 汇总", () => { Bottom.Visibility = Visibility.Visible; batchView = true; Footer(); }, selected: batchView);
        Gallery.Children.Clear();
        foreach (var item in state.Gallery)
        {
            var b = Btn(Gallery, "", () => Switch(item), selected: item == f);
            b.ToolTip = item.Name;
            if (item == f) b.BorderBrush = Red;
            var stack = new StackPanel();
            if (!thumbnails.TryGetValue(item.Id, out var thumb)) thumbnails[item.Id] = thumb = Bitmap(item.Png, 110);
            stack.Children.Add(new Image { Source = thumb, Width = 96, Height = 60, Stretch = Stretch.Uniform });
            stack.Children.Add(Label(item.FovId, White, true)); b.Content = stack;
        }
        Details.Children.Clear();
        if (batchView)
        {
            Details.Children.Add(Label("FOV / 图名            |  Mark  |  框数  |  OK  |  NG  |  耗时  |  异常 ROI", Ash, true));
            foreach (var (frame, result) in summary)
            {
                var rows = result.RoiResults; var failed = rows.Where(x => !x.IsOk).ToList();
                var text = $"{frame.FovId} / {frame.Name}  |  {(state.Recipe.Marks.Count == 0 ? "—" : result.MarkResult.Matched ? "OK" : "NG")}  |  {rows.Count}  |  {rows.Count - failed.Count}  |  {failed.Count}  |  {result.TotalMs:F1}ms  |  {string.Join(", ", failed.Select(x => x.RoiId))}";
                var line = Label(text, result.OverallOk ? Green : Red, true); line.Padding = new(0, 6, 0, 6); line.Cursor = Cursors.Hand;
                line.MouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount == 2) Guard(() =>
                    {
                        state.Show(frame); state.Selection = state.Recipe.Rois.FirstOrDefault(x => x.RoiId == failed.FirstOrDefault()?.RoiId); Test(); Fit();
                    });
                };
                Details.Children.Add(line);
            }
        }
        else if (r != null) foreach (var row in r.RoiResults)
            {
                var roi = state.Recipe.Rois.First(x => x.RoiId == row.RoiId);
                foreach (var a in row.AlgorithmResults)
                {
                    void Line(string text, int index)
                    {
                        var line = Label(text, a.IsOk ? Green : Red, true); line.Padding = new(0, 4, 0, 4); line.Cursor = Cursors.Hand;
                        line.MouseLeftButtonDown += (_, _) => Flash(roi, a, index);
                        Details.Children.Add(line);
                    }
                    Line($"{row.RoiId}  |  {(a.IsOk ? "OK" : "NG")}  |  {a.UiName}  |  {a.Summary}  |  {row.ElapsedMs:F1}ms", 0);
                    for (int i = 0; i < a.Detections.Count; i++)
                    {
                        var d = a.Detections[i]; Line($"    {i + 1,3}    {d.X},{d.Y}    {d.W}×{d.H}    {d.Area:F1}px²    灰度 {d.MeanGray:F1}    分数 {d.Score:F3}", i);
                    }
                }
            }
    }
}
