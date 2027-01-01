using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenCvSharp;

namespace Studio;

public record Field(string Key, string Label, double Default = 0, double Min = 0, double Max = 0, bool Real = false, bool Odd = false, string[]? Choices = null)
{
    public double Fix(double value)
    {
        value = Math.Clamp(value, Min, Max);
        if (Real) return value;
        int v = (int)Math.Round(value);
        if (Odd && v != 0) v = Math.Max(3, v | 1);
        return v;
    }
}
public record Spec(string Id, string Name, params Field[] Fields)
{
    static Field Choice(string k, string l, params string[] list) => new(k, l, Choices: list);
    static Field Kernel(int min = 3, int max = 15, int d = 3, string key = "kernel_size") => new(key, "核尺寸", d, min, max, Odd: true);
    static Field Ratio(string k, string l, double d, double min = 0) => new(k, l, d, min, 1, true);
    static Field Contrast => new("contrast_thresh", "对比阈值", 30, 5, 150);
    static Field Angle => new("angle_range", "角度范围 °", 0, 0, 180);
    static Field Score => Ratio("min_score", "最低匹配分", .7, .1);
    static Field Area => new("min_area", "最小面积", 20, 1, 100000);
    public static readonly Spec[] All = [
        new("gaussian_blur","高斯滤波",Kernel()),
        new("median_blur","中值滤波",Kernel()),
        new("morph_tophat_blackhat","顶帽/黑帽",Choice("mode","模式","tophat","blackhat"),Kernel(5,51,15)),
        new("clahe_enhance","局部对比度增强 CLAHE",new("clip_limit","裁剪上限",2,1,8,true),new("tile_size","网格",8,4,16)),
        new("gamma_contrast","Gamma与对比度校正",new("gamma","Gamma",1,.3,3,true),new("gain","增益",1,.5,2.5,true)),
        new("bw_threshold_blob","黑白阈值连通域",Choice("polarity","极性","white_obj","black_obj"),new("thresh_min","阈值下限",180,0,255),new("thresh_max","阈值上限",255,0,255),Kernel(0,15,3,"morph_open_size"),new("min_area","最小面积",50,1,200000),new("max_area","最大面积",50000,10,500000),new("min_aspect_ratio","最小长宽比",1,1,30,true)),
        new("bridge_span_detect","跨距桥接连通检测",Choice("scan_axis","扫描轴","horizontal","vertical"),new("bright_thresh","亮度阈值",180,0,255),new("min_bridge_width","最小桥宽",6,1,200),Ratio("min_bridge_ratio","最小跨距比",.6,.1)),
        new("gray_stats_presence","区域灰度统计与占比",new("target_min_gray","最低灰度",128,0,255),new("target_max_gray","最高灰度",255,0,255),Ratio("min_pixel_ratio","最小占比",.2),Ratio("max_pixel_ratio","最大占比",1)),
        new("hsv_color_extract","HSV颜色提取",new("h_min","H 下限",0,0,180),new("h_max","H 上限",20,0,180),new("s_min","S 下限",80,0,255),new("v_min","V 下限",80,0,255),Ratio("min_area_ratio","最小占比",.1)),
        new("ncc_template_match","灰度互相关模板匹配",Score,Angle,new("max_offset_px","最大偏移 px",10,1,200)),
        new("shape_edge_match","几何轮廓形状匹配",Contrast,Score,Angle),
        new("edge_caliper_1d","1D边缘找边卡尺",Choice("direction","方向","left_to_right","right_to_left","top_to_bottom","bottom_to_top"),Choice("polarity","极性","dark_to_bright","bright_to_dark","any"),Contrast),
        new("line_pair_width","双边卡尺间距测量",Choice("direction","方向","horizontal","vertical"),Contrast,new("min_width_px","最小宽度",1,1,1000),new("max_width_px","最大宽度",100,2,2000)),
        new("circle_arc_fit","圆/圆弧拟合",new("min_radius","最小半径",3,3,500),new("max_radius","最大半径",100,5,1000),new("edge_thresh","边缘阈值",60,10,200),Ratio("min_circularity","最小圆度",.7,.3)),
        new("projection_profile","1D灰度投影峰谷分析",Choice("axis","投影轴","x_axis","y_axis"),new("expected_peaks","预期峰数",1,1,100),new("valley_contrast","峰谷对比",30,5,200)),
        new("local_dyn_threshold","局部动态差分阈值",Kernel(5,51,15,"mean_kernel"),new("offset","差值偏移",20,-80,80),Area),
        new("texture_gradient_energy","表面纹理梯度能量",new("min_energy","最低能量",0,0,500,true),new("max_energy","最高能量",80,1,1000,true)),
        new("golden_absdiff","标准金板像素差分",new("diff_thresh","差异阈值",30,5,200),new("min_diff_area","最小差异面积",20,1,100000))
    ];
    public Op Create()
    {
        var p = new JsonObject();
        foreach (var f in Fields) p[f.Key] = f.Choices == null ? JsonValue.Create(f.Default) : JsonValue.Create(f.Choices[0]);
        return new(Id, Name, p);
    }
}
public record Op(string Id, string UiName, JsonObject Params)
{
    [JsonIgnore] public Spec Spec => Spec.All.First(s => s.Id == Id);
    public double D(string k) => Spec.Fields.First(f => f.Key == k).Fix(Params[k]!.GetValue<double>());
    public int I(string k) => (int)D(k);
    public string S(string k) => Params[k]!.GetValue<string>();
    public void Validate(bool pre)
    {
        var spec = (pre ? Spec.All.Take(5) : Spec.All.Skip(5)).FirstOrDefault(s => s.Id == Id) ?? throw new ArgumentException($"未知算子或分组错误 {Id}");
        if (Params == null || Params.Count != spec.Fields.Length) throw new ArgumentException(Id + " 参数数量错误");
        foreach (var f in spec.Fields)
        {
            var v = Params[f.Key];
            bool valid = v is JsonValue j && (f.Choices != null ? j.TryGetValue<string>(out var s) && f.Choices.Contains(s) :
                j.TryGetValue<double>(out var n) && double.IsFinite(n) && n == f.Fix(n));
            if (!valid) throw new ArgumentException($"{Id}.{f.Key} 类型、范围或奇数核错误");
        }
        foreach (var (a, b) in new[] { ("thresh_min", "thresh_max"), ("min_area", "max_area"), ("target_min_gray", "target_max_gray"), ("min_pixel_ratio", "max_pixel_ratio"), ("h_min", "h_max"), ("min_width_px", "max_width_px"), ("min_radius", "max_radius"), ("min_energy", "max_energy") })
            if (Params.ContainsKey(b) && D(a) > D(b)) throw new ArgumentException(a + " 大于 " + b);
    }
}
public class Box
{
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
    [JsonIgnore] public Rect Bounds { get => new(X, Y, W, H); set => (X, Y, W, H) = (value.X, value.Y, value.Width, value.Height); }
    [JsonIgnore] public Point Center => new(X + W / 2, Y + H / 2);
}
public class Mark : Box
{
    public string MarkId { get; set; } = "";
    public int SearchMargin { get; set; } = 60;
    public double MinScore { get; set; } = .7;
    public string? Template { get; set; }
}
public class Roi : Box
{
    public string RoiId { get; set; } = "";
    public bool UseMarkFixture { get; set; } = true;
    public string CombineLogic { get; set; } = "AND";
    public List<Op> Preprocess { get; set; } = [];
    public List<Op> DetectAlgorithms { get; set; } = [];
    public Dictionary<string, string> References { get; set; } = [];
}
public record Config(string SchemaVersion, string RoiId, string ConfigVersion, bool? UseMarkFixture, string CombineLogic, List<Op> Preprocess, List<Op> DetectAlgorithms)
{
    public void Apply(Recipe recipe)
    {
        var roi = recipe.Rois.SingleOrDefault(x => x.RoiId == RoiId) ?? throw new ArgumentException("ROI 不存在");
        if (SchemaVersion != "1.0" || string.IsNullOrWhiteSpace(ConfigVersion) || UseMarkFixture == null || CombineLogic is not ("AND" or "OR") || Preprocess == null || DetectAlgorithms is not { Count: > 0 }) throw new ArgumentException("Config 版本、逻辑或算子列表错误");
        foreach (var op in Preprocess) op.Validate(true);
        foreach (var op in DetectAlgorithms) op.Validate(false);
        roi.UseMarkFixture = UseMarkFixture.Value;
        roi.CombineLogic = CombineLogic;
        roi.Preprocess = Preprocess.Select(x => x with { UiName = x.Spec.Name }).ToList();
        roi.DetectAlgorithms = DetectAlgorithms.Select(x => x with { UiName = x.Spec.Name }).ToList();
    }
}
public class Recipe
{
    public List<Roi> Rois { get; set; } = [];
    public List<Mark> Marks { get; set; } = [];
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public void Validate()
    {
        if (Marks.Count > 2 || Rois.Select(r => r.RoiId).Distinct().Count() != Rois.Count || Marks.Select(m => m.MarkId).Distinct().Count() != Marks.Count) throw new ArgumentException("编号或 Mark 数量错误");
        foreach (var b in Marks.Cast<Box>().Concat(Rois))
            if (b.X < 0 || b.Y < 0 || b.W < 3 || b.H < 3 || (long)b.X + b.W > 100000 || (long)b.Y + b.H > 100000) throw new ArgumentException("框尺寸错误");
        foreach (var m in Marks)
        {
            if (string.IsNullOrWhiteSpace(m.MarkId) || m.Template == null || m.MinScore is < .1 or > 1 || m.SearchMargin is < 0 or > 10000) throw new ArgumentException("Mark 参数错误");
            using var patch = Pixels.Decode(m.Template);
            if (patch.Width != m.W || patch.Height != m.H) throw new ArgumentException("Mark 模板尺寸不符");
        }
        foreach (var r in Rois)
        {
            if (r.CombineLogic is not ("AND" or "OR") || r.References == null || string.IsNullOrWhiteSpace(r.RoiId)) throw new ArgumentException("ROI 参数错误");
            foreach (var op in r.Preprocess) op.Validate(true);
            foreach (var op in r.DetectAlgorithms) op.Validate(false);
        }
    }
}
