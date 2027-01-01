using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Rect = OpenCvSharp.Rect;
using P = OpenCvSharp.Point;
namespace Studio;

public partial class MainWindow
{
    static BitmapImage Bitmap(string png, int width = 0)
    {
        using var stream = new MemoryStream(Convert.FromBase64String(png));
        var img = new BitmapImage(); img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = stream; img.DecodePixelWidth = width; img.EndInit(); img.Freeze(); return img;
    }
    string? source;
    BitmapImage? pixels;
    double scale = 1, ox, oy;
    string tool = "", drag = "";
    Point start;
    Rect original;
    Box? ghost;
    static string Id(Box b) => b is Roi roi ? roi.RoiId : ((Mark)b).MarkId;
    Fixture Pose(Box b) => b is Roi { UseMarkFixture: false } ? Fixture.Identity : state.Last?.Result.MarkResult ?? Fixture.Identity;
    Point Screen(P p) => new(p.X * scale + ox, p.Y * scale + oy);
    P Local(Point p) => new((int)Math.Round((p.X - ox) / scale), (int)Math.Round((p.Y - oy) / scale));
    void Render(bool fit = false)
    {
        Views.Children.Clear();
        var pp = state.Last?.Processed.GetValueOrDefault(state.Selected?.RoiId ?? "");
        if (pp == null) preview = false;
        Btn(Views, "原图与结果", () => { preview = false; Render(true); }, selected: !preview);
        Btn(Views, "选中框预处理图", () => { preview = true; Render(true); }, selected: preview).IsEnabled = pp != null;
        Btn(Views, "适应", Fit, "M1,5 V1 H5 M9,1 H13 V5 M13,9 V13 H9 M5,13 H1 V9");
        var image = preview ? pp : state.Last?.Overlay ?? state.Current?.Png;
        if (image != source)
        {
            source = image; var old = pixels;
            pixels = source == null ? null : Bitmap(source);
            fit |= old?.PixelWidth != pixels?.PixelWidth || old?.PixelHeight != pixels?.PixelHeight;
        }
        Empty.Visibility = pixels == null ? Visibility.Visible : Visibility.Collapsed;
        Stage.Cursor = tool != "" ? Cursors.Cross : Cursors.Arrow;
        if (fit) Fit(); else Paint();
    }
    void Resized(object sender, SizeChangedEventArgs e) => Fit();
    void Fit()
    {
        if (pixels != null)
        {
            scale = Math.Max(.001, Math.Min((Stage.ActualWidth - 48) / pixels.PixelWidth, (Stage.ActualHeight - 96) / pixels.PixelHeight));
            ox = (Stage.ActualWidth - pixels.PixelWidth * scale) / 2; oy = (Stage.ActualHeight - pixels.PixelHeight * scale) / 2 + 12;
        }
        Paint();
    }
    void Zoom(object sender, MouseWheelEventArgs e)
    {
        if (pixels == null || drag != "") return;
        var p = e.GetPosition(Stage);
        var next = Math.Clamp(scale * Math.Pow(1.18, e.Delta / 120d), .001, 100);
        ox = p.X - (p.X - ox) * next / scale; oy = p.Y - (p.Y - oy) * next / scale; scale = next; Paint();
    }
    void Put(UIElement element, double x, double y) { Canvas.SetLeft(element, x); Canvas.SetTop(element, y); Stage.Children.Add(element); }
    Polygon Outline(IEnumerable<P> points, Brush color, double thickness = 1.5)
    {
        var shape = new Polygon { Points = new PointCollection(points.Select(Screen)), Stroke = color, StrokeThickness = thickness };
        Stage.Children.Add(shape); return shape;
    }
    void Paint()
    {
        Stage.Children.Clear();
        if (pixels == null) return;
        Put(new Image { Source = pixels, Width = pixels.PixelWidth * scale, Height = pixels.PixelHeight * scale, Stretch = Stretch.Fill }, ox, oy);
        if (preview) return;
        var boxes = state.Recipe.Rois.Cast<Box>().Concat(state.Recipe.Marks);
        if (ghost != null) boxes = boxes.Append(ghost);
        foreach (var b in boxes)
        {
            var pose = Pose(b); var corners = pose.Outline(b);
            bool selected = b == state.Selection || b == ghost;
            var result = state.Last?.Result.RoiResults.FirstOrDefault(x => x.RoiId == Id(b));
            var color = b is Mark ? Amber : selected ? Blue : result == null ? White : result.IsOk ? Green : Red;
            Outline(corners, color, selected ? 2 : 1);
            var p = Screen(corners[0]); var end = Screen(corners[2]);
            var title = Label(Id(b) + (result == null ? "" : result.IsOk ? " OK" : " NG"), color, true);
            title.Background = ColorOf("#07080a"); title.Padding = new(4, 1, 4, 1);
            Put(title, p.X, p.Y - 19);
            if (selected) Put(new Rectangle { Width = 8, Height = 8, Fill = color }, end.X - 4, end.Y - 4);
            if (b is Mark)
            {
                Point c = Screen(pose.Map(b.Center));
                Put(new Line { X1 = 0, Y1 = 10, X2 = 20, Y2 = 10, Stroke = Amber }, c.X - 10, c.Y - 10);
                Put(new Line { X1 = 10, Y1 = 0, X2 = 10, Y2 = 20, Stroke = Amber }, c.X - 10, c.Y - 10);
            }
        }
    }
    void Flash(Roi roi, AlgorithmResult a, int index)
    {
        state.Selection = roi; preview = false; Refresh();
        var pose = Pose(roi);
        var path = index < a.Paths.Count ? a.Paths[index].Select(p => pose.Map(new(p.X + roi.X, p.Y + roi.Y))).ToArray() : pose.Outline(roi);
        if (path.Length < 3)
        {
            var p = path[0]; path = Pixels.Corners(new(p.X - 4, p.Y - 4, 9, 9));
        }
        var shape = Outline(path, a.IsOk ? Green : Red, 5);
        shape.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300)) { AutoReverse = false, RepeatBehavior = new RepeatBehavior(3), FillBehavior = FillBehavior.HoldEnd });
    }
    void Draw(string kind)
    {
        state.Require(); if (kind == "mark" && state.Recipe.Marks.Count >= 2) throw new ArgumentException("最多两个 Mark");
        state.Last = null; preview = false; tool = kind; Refresh(); Tell("在图像上拖拽框选，Esc 取消");
    }
    void Begin(object sender, MouseButtonEventArgs e)
    {
        if (pixels == null || drag != "") return;
        Keyboard.ClearFocus(); start = e.GetPosition(Stage); var p = Local(start); ghost = null;
        drag = "pan";
        if (e.ChangedButton == MouseButton.Left && !preview)
        {
            if (tool != "")
            {
                if (p.X < 0 || p.Y < 0 || p.X >= pixels.PixelWidth || p.Y >= pixels.PixelHeight) { drag = ""; return; }
                drag = "draw"; ghost = tool == "roi" ? new Roi() : new Mark();
            }
            else
            {
                var hit = state.Recipe.Rois.Cast<Box>().Concat(state.Recipe.Marks).Reverse().OrderByDescending(b => b == state.Selection).FirstOrDefault(b =>
                {
                    var f = Pose(b); var x = p.X - f.Dx; var y = p.Y - f.Dy;
                    return b.Bounds.Contains(new P((int)Math.Round(x * f.C + y * f.S), (int)Math.Round(y * f.C - x * f.S))) || (Screen(f.Outline(b)[2]) - start).Length < 8;
                });
                state.Selection = hit;
                if (hit != null)
                {
                    original = hit.Bounds;
                    drag = (Screen(Pose(hit).Outline(hit)[2]) - start).Length < 9 ? "resize" : "move";
                }
                BuildSide(); Render();
            }
        }
        Stage.CaptureMouse();
    }
    void MovePointer(object sender, MouseEventArgs e)
    {
        if (pixels == null) return;
        var pos = e.GetPosition(Stage); var p = Local(pos); var a = Local(start);
        Pointer.Text = $"{p.X},{p.Y}  |  {scale:P0}";
        if (drag == "") return;
        if (drag == "pan") { ox += pos.X - start.X; oy += pos.Y - start.Y; start = pos; }
        else if (drag == "draw" && ghost != null)
        {
            int x = Math.Clamp(p.X, 0, pixels.PixelWidth - 1), y = Math.Clamp(p.Y, 0, pixels.PixelHeight - 1);
            ghost.Bounds = new(Math.Min(x, a.X), Math.Min(y, a.Y), Math.Abs(x - a.X) + 1, Math.Abs(y - a.Y) + 1);
        }
        else if (state.Selection is Box b)
        {
            int dx = p.X - a.X, dy = p.Y - a.Y;
            if (dx == 0 && dy == 0 && ghost == null) return;
            var pose = Pose(b);
            (dx, dy) = ((int)Math.Round(dx * pose.C + dy * pose.S), (int)Math.Round(dy * pose.C - dx * pose.S));
            ghost ??= b is Roi r ? new Roi { RoiId = r.RoiId, UseMarkFixture = r.UseMarkFixture } : new Mark { MarkId = Id(b) };
            ghost.Bounds = drag == "move" ? new(original.X + dx, original.Y + dy, b.W, b.H) : new(b.X, b.Y, Math.Max(3, original.Width + dx), Math.Max(3, original.Height + dy));
        }
        Paint();
    }
    void End(object sender, MouseButtonEventArgs e)
    {
        if (drag == "") return;
        Stage.ReleaseMouseCapture(); var mode = drag; drag = "";
        var box = ghost; ghost = null;
        if (box == null || box.W < 3 || box.H < 3) { Paint(); return; }
        Guard(() =>
        {
            if (mode == "draw")
            {
                string Next(string prefix, IEnumerable<Box> list) => Enumerable.Range(1, list.Count() + 1).Select(n => prefix + " " + n).First(id => !list.Any(b => Id(b) == id));
                if (box is Roi r)
                {
                    r.RoiId = Next("ROI", state.Recipe.Rois);
                    r.DetectAlgorithms.Add(Spec.All[5].Create()); state.Recipe.Rois.Add(r);
                }
                else if (box is Mark m)
                {
                    m.MarkId = Next("MARK", state.Recipe.Marks); state.Recipe.Marks.Add(m);
                }
                state.Selection = box; tool = "";
            }
            if (state.Selection != null) Place(state.Selection, box.Bounds);
        });
        Paint();
    }
    void Place(Box b, Rect rect)
    {
        var f = state.Require();
        int w = Math.Clamp(rect.Width, 3, f.Width), h = Math.Clamp(rect.Height, 3, f.Height);
        var bounds = new Rect(Math.Clamp(rect.X, 0, f.Width - w), Math.Clamp(rect.Y, 0, f.Height - h), w, h);
        if (b is Roi r && (w != b.W || h != b.H)) r.References.Clear();
        b.Bounds = bounds;
        if (b is Mark m)
        {
            using var image = Pixels.Decode(f.Png); using var patch = new OpenCvSharp.Mat(image, bounds);
            m.Template = Pixels.Png(patch);
        }
        Changed(); BuildSide();
    }
}
