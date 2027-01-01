using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenCvSharp.WpfExtensions;
using Window = System.Windows.Window;
using Panel = System.Windows.Controls.Panel;
using Prop = OpenCvSharp.VideoCaptureProperties;
namespace Studio;

public partial class MainWindow
{
    static void Heading(Panel parent, string title)
    {
        var label = Label(title, White); label.Margin = new(0, 20, 0, 8); label.FontSize = 13; parent.Children.Add(label);
    }
    static TextBox Number(Panel parent, string title, double value, Action<double> changed, Field? field = null)
    {
        var row = Row(); row.Margin = new(0, 8, 0, 0); parent.Children.Add(row);
        var label = Label(title); label.Width = field == null ? 132 : 96; row.Children.Add(label);
        var box = new TextBox { Width = field == null ? 116 : 68, Text = value.ToString(CultureInfo.InvariantCulture) };
        if (field != null) box.ToolTip = $"{field.Min} – {field.Max}" + (field.Odd ? " · 奇数核" : "");
        Slider? slider = null;
        if (field != null)
        {
            slider = new Slider { Width = 76, Margin = new(0, 0, 8, 0), Minimum = field.Min, Maximum = field.Max, Value = value, IsMoveToPointEnabled = true, TickFrequency = field.Real ? .01 : 1, IsSnapToTickEnabled = true };
            slider.ValueChanged += (_, e) =>
            {
                var n = field.Fix(Math.Round(e.NewValue, 4));
                if (n == value) return;
                value = n;
                box.Text = n.ToString(CultureInfo.InvariantCulture);
                changed(n);
            };
            row.Children.Add(slider);
        }
        box.LostKeyboardFocus += (_, _) =>
        {
            if (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n))
            {
                n = field?.Fix(n) ?? n;
                if (value != n) { changed(n); value = n; if (slider != null) slider.Value = n; }
            }
            box.Text = value.ToString(CultureInfo.InvariantCulture);
        };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Keyboard.ClearFocus(); e.Handled = true; } };
        row.Children.Add(box); return box;
    }
    static CheckBox Toggle(Panel parent, string title, bool value, Action<bool> changed)
    {
        var toggle = new CheckBox { Content = title, IsChecked = value, Margin = new(0, 12, 0, 4) };
        toggle.Click += (_, _) => changed(toggle.IsChecked == true); parent.Children.Add(toggle); return toggle;
    }
    static string Caption(string v) => v switch
    {
        "horizontal" => "水平",
        "vertical" => "垂直",
        "x_axis" => "X",
        "y_axis" => "Y",
        "white_obj" => "白目标",
        "black_obj" => "黑目标",
        "tophat" => "顶帽",
        "blackhat" => "黑帽",
        "dark_to_bright" => "暗到亮",
        "bright_to_dark" => "亮到暗",
        "any" => "任意",
        "left_to_right" => "→",
        "right_to_left" => "←",
        "top_to_bottom" => "↓",
        "bottom_to_top" => "↑",
        _ => v
    };
    void Segments(Panel parent, string[] options, string value, Action<string> choose)
    {
        var row = Row(); row.Margin = new(0, 8, 0, 0); parent.Children.Add(row);
        foreach (var item in options)
        {
            var button = Btn(row, Caption(item), () => { choose(item); Changed(); BuildSide(); }, selected: item == value);
            button.Width = Math.Floor(252d / options.Length) - 8;
            if (item == value) button.BorderBrush = Red;
        }
    }
    void Remove()
    {
        if (state.Selection is Mark mark) state.Recipe.Marks.Remove(mark);
        else if (state.Selected != null) state.Recipe.Rois.Remove(state.Selected);
        else return;
        state.Selection = null; Changed(); BuildSide();
    }
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Op, object> folded = new();
    void BuildSide()
    {
        var side = Sidebar; side.Children.Clear();
        if (state.Selection is not Box box) { Heading(side, "选择检测框或 Mark"); return; }
        var top = Row(); top.Margin = new(0, 16, 0, 8); side.Children.Add(top);
        var items = state.Recipe.Rois.Cast<Box>().Concat(state.Recipe.Marks).ToArray();
        var name = Label(Id(box), White, true); name.Width = 90; name.FontSize = 15; top.Children.Add(name);
        void Cycle(int d)
        {
            state.Selection = items[(Array.IndexOf(items, box) + d + items.Length) % items.Length];
            preview = false; BuildSide(); Render();
        }
        Btn(top, "", () => Cycle(-1), "M10,1 L4,7 10,13");
        Btn(top, "", () => Cycle(1), "M4,1 L10,7 4,13");
        Btn(top, "删除", Remove, Cross);
        side.Children.Add(Label($"{box.X},{box.Y}    |    {box.W}×{box.H} px", Ash, true));
        if (box is Mark mark)
        {
            Number(side, "搜索外扩 px", mark.SearchMargin, v => { mark.SearchMargin = (int)v; Changed(); }, new("", "", 60, 0, 10000));
            Number(side, "最低匹配分", mark.MinScore, v => { mark.MinScore = v; Changed(); }, new("", "", .7, .1, 1, true)); return;
        }
        var roi = (Roi)box;
        Toggle(side, "跟随 Mark 定位", roi.UseMarkFixture, v => { roi.UseMarkFixture = v; Changed(); });
        void Chain(bool pre, List<Op> ops)
        {
            Heading(side, pre ? "预处理链" : "检测算子组合");
            if (!pre) Segments(side, ["AND", "OR"], roi.CombineLogic, v => roi.CombineLogic = v);
            foreach (var op in ops)
            {
                var row = Row(); row.Margin = new(0, 16, 0, 0); side.Children.Add(row);
                var title = Label(op.Spec.Name, White); title.Width = 137; title.ToolTip = op.Id; title.TextTrimming = TextTrimming.CharacterEllipsis; row.Children.Add(title);
                title.Cursor = Cursors.Hand;
                bool collapsed = folded.TryGetValue(op, out _);
                title.Text = (collapsed ? "▸  " : "▾  ") + op.Spec.Name;
                title.MouseLeftButtonDown += (_, _) =>
                {
                    if (collapsed) folded.Remove(op); else folded.Add(op, new());
                    BuildSide();
                };
                void Move(int d)
                {
                    int i = ops.IndexOf(op); ops.RemoveAt(i); if (d != 0) ops.Insert(i + d, op);
                    Changed(); BuildSide();
                }
                Btn(row, "", () => Move(-1), Up).IsEnabled = op != ops.First();
                Btn(row, "", () => Move(1), Down).IsEnabled = op != ops.Last();
                Btn(row, "", () => Move(0), Cross);
                if (collapsed) continue;
                foreach (var f in op.Spec.Fields)
                {
                    if (f.Choices != null) Segments(side, f.Choices, op.S(f.Key), v => op.Params[f.Key] = v);
                    else Number(side, f.Label, op.D(f.Key), v => { op.Params[f.Key] = v; Changed(); }, f);
                }
                if (op.Id is "ncc_template_match" or "golden_absdiff" or "shape_edge_match")
                {
                    var button = Btn(side, op.Id == "golden_absdiff" ? "设为金板" : "设为模板", () =>
                    {
                        using var raw = Pixels.Decode(state.Require().Png);
                        var pose = roi.UseMarkFixture ? Engine.Locate(raw, state.Recipe.Marks) : Fixture.Identity;
                        using var crop = pose.Crop(raw, roi);
                        roi.References[op.Id] = Pixels.Png(crop); Changed(); Tell("已更新参考图");
                    }, Save); button.Margin = new(0, 8, 8, 0);
                }
            }
            var add = Btn(side, pre ? "添加预处理" : "添加检测算子", () =>
            {
                var (win, body) = Dialog(pre ? "预处理链" : "检测算子", 360, 550);
                foreach (var spec in pre ? Spec.All.Take(5) : Spec.All.Skip(5))
                {
                    var b = Btn(body, spec.Name, () => { ops.Add(spec.Create()); win.Close(); Changed(); BuildSide(); }, Plus);
                    b.ToolTip = spec.Id; b.Margin = new(0, 0, 0, 8);
                }
                win.ShowDialog();
            }, Plus); add.Margin = new(0, 16, 8, 0);
        }
        Chain(true, roi.Preprocess); Chain(false, roi.DetectAlgorithms);
    }
    (Window win, StackPanel body) Dialog(string title, int width, int height)
    {
        var win = new Window { Style = (Style)FindResource("Shell"), Owner = this, Title = title, Width = width, Height = height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var dock = new DockPanel(); var top = new DockPanel { Height = 36, Margin = new(16, 0, 0, 0) };
        DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top);
        var close = Btn(top, "", win.Close, Cross); close.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        DockPanel.SetDock(close, Dock.Right); top.Children.Add(Label(title, White));
        var body = new StackPanel { Margin = new(16, 8, 16, 16) };
        dock.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        win.Content = dock; return (win, body);
    }
    bool previewOpen;

    Frame CaptureForLighting()
    {
        camera.Connect(device);
        using var image = camera.Capture(flush: !previewOpen);
        return Frame.From(image, $"CAM {device} · {DateTime.Now:HH:mm:ss.fff}",
            state.Current?.FovId ?? "FOV 1", camera.Parameters(image));
    }

    void Settings()
    {
        var (win, body) = Dialog("设置", 360, 368);
        int nextDevice = device, nextPort = port; bool listen = api != null;
        Number(body, "相机设备编号", device, v => nextDevice = (int)v, new("", "", 0, 0, 255));
        bool allowCapture = state.CaptureForLighting != null;
        CheckBox? capture = null;
        Toggle(body, "启用本机 HTTP 对接", listen, v =>
        {
            listen = v;
            capture!.IsEnabled = v;
            if (!v) { capture.IsChecked = false; allowCapture = false; }
        });
        capture = Toggle(body, "允许本机助手抓拍", allowCapture, v => allowCapture = v);
        capture.IsEnabled = listen;
        capture.ToolTip = "启用后本机程序可通过 HTTP 请求相机单帧。";
        Number(body, "127.0.0.1 端口", port, v => nextPort = (int)v, new("", "", 18080, 1, 65535));
        var error = Label("", Red); error.TextWrapping = TextWrapping.Wrap; body.Children.Add(error);
        Btn(body, "应用", () =>
        {
            try
            {
                if (!listen || api?.Port != nextPort)
                {
                    var next = listen ? new LocalApi(nextPort, (route, json) => Dispatcher.Invoke(() =>
                    {
                        bool readOnly = route is "GET /api/health" or "GET /api/snapshot" or "POST /api/lighting-frame";
                        if ((!IsEnabled && !(previewOpen && readOnly)) || Stage.IsMouseCaptured)
                            throw new InvalidOperationException("请先结束 CCD 当前编辑操作。");
                        return state.Handle(route, json);
                    })) : null;
                    api?.Dispose(); api = next;
                }
                if (nextDevice != device) camera.Dispose();
                state.CaptureForLighting = listen && allowCapture ? CaptureForLighting : null;
                port = nextPort; device = nextDevice; win.Close(); Footer();
            }
            catch (Exception e) { error.Text = e.Message; }
        }, Save).Margin = new(0, 24, 0, 0);
        win.ShowDialog();
    }
    void CameraPanel()
    {
        camera.Connect(device);
        var (win, body) = Dialog("相机调参", 760, Math.Min(780, (int)SystemParameters.WorkArea.Height - 24));
        var image = new Image { Height = 350, Stretch = Stretch.Uniform }; body.Children.Add(image);
        string[] labels = ["自动曝光", "曝光", "增益", "Gamma", "亮度", "焦距"];
        foreach (var key in OpenCvUvcCameraSource.Keys)
        {
            var value = camera.Get(key); var name = labels[Array.IndexOf(OpenCvUvcCameraSource.Keys, key)];
            if (key == Prop.AutoExposure)
            {
                CheckBox? box = null;
                box = Toggle(body, name, value >= .5, v => { if (!camera.Set(key, v ? 1 : 0)) box!.IsEnabled = false; });
                box.IsEnabled = value != null;
            }
            else
            {
                TextBox? field = null;
                field = Number(body, name, value ?? 0, v => { if (!camera.Set(key, v)) field!.IsEnabled = false; });
                field.IsEnabled = value != null; if (value == null) field.Text = "—";
            }
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        timer.Tick += (_, _) =>
        {
            try { using var m = camera.Capture(false); image.Source = m.ToBitmapSource(); }
            catch (Exception e) { timer.Stop(); win.Close(); Tell(e.Message, true); }
        };
        Btn(body, "拍照并载入编程", () => { timer.Stop(); win.Close(); Snap(false); }, Play).Margin = new(0, 16, 0, 0);
        previewOpen = true;
        try { timer.Start(); win.ShowDialog(); }
        finally { timer.Stop(); previewOpen = false; }
    }
}
