using OpenCvSharp;
namespace Studio;
using Prop = VideoCaptureProperties;

public interface ICameraSource : IDisposable
{
    void Connect(int index);
    Mat Capture(bool flush = true);
    double? Get(Prop key);
    bool Set(Prop key, double value);
    object Parameters(Mat image);
}
public sealed class OpenCvUvcCameraSource : ICameraSource
{
    VideoCapture? device;
    int index = -1;
    readonly Dictionary<Prop, bool> supported = [];
    public static readonly Prop[] Keys = [Prop.AutoExposure, Prop.Exposure, Prop.Gain, Prop.Gamma, Prop.Brightness, Prop.Focus];
    public void Connect(int id)
    {
        if (device?.IsOpened() == true && id == index) return;
        Dispose();
        foreach (var backend in new[] { VideoCaptureAPIs.DSHOW, VideoCaptureAPIs.MSMF, VideoCaptureAPIs.ANY })
        {
            try
            {
                device = new VideoCapture(id, backend);
                if (device.IsOpened() && device.Grab())
                {
                    index = id;
                    // Probe each control with its current value. Manual exposure can reset auto mode.
                    double? originalAuto = null;
                    try { originalAuto = device.Get(Prop.AutoExposure); } catch (OpenCvSharpException) { }
                    foreach (var key in Keys.Reverse())
                    {
                        try
                        {
                            var v = key == Prop.AutoExposure ? originalAuto : device.Get(key);
                            supported[key] = v is double n && double.IsFinite(n) && device.Set(key, n);
                        }
                        catch (OpenCvSharpException) { supported[key] = false; }
                    }
                    return;
                }
            }
            catch (OpenCvSharpException) { }
            Dispose();
        }
        throw new InvalidOperationException("相机不可用，请检查设备编号或占用状态");
    }
    public Mat Capture(bool flush = true)
    {
        var frame = new Mat();
        try
        {
            if (device == null) throw new InvalidOperationException("相机未连接");
            for (int i = 0; i < (flush ? 4 : 1); i++) if (!device.Grab()) throw new IOException("相机取流失败");
            if (!device.Retrieve(frame) || frame.Empty()) throw new IOException("相机未返回有效帧");
            return frame;
        }
        catch { frame.Dispose(); Dispose(); throw; }
    }
    public double? Get(Prop key)
    {
        try { if (device != null && supported.GetValueOrDefault(key)) return device.Get(key); } catch (OpenCvSharpException) { }
        return null;
    }
    public bool Set(Prop key, double value)
    {
        try { return device != null && supported.GetValueOrDefault(key) && device.Set(key, value); } catch (OpenCvSharpException) { return false; }
    }
    public object Parameters(Mat image) => new
    {
        device_index = index,
        resolution = $"{image.Width}x{image.Height}",
        auto_exposure = Get(Prop.AutoExposure) is double v ? (bool?)(v >= .5) : null,
        exposure = Get(Prop.Exposure),
        gain = Get(Prop.Gain),
        gamma = Get(Prop.Gamma),
        brightness = Get(Prop.Brightness),
        focus = Get(Prop.Focus)
    };
    public void Dispose() { device?.Dispose(); device = null; supported.Clear(); }
}
