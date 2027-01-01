using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using VisionAiCopilot.Core;

namespace VisionAiCopilot;

public static class Docking
{
    private static readonly Dictionary<Window, DispatcherTimer> timers = [];

    public static void Start(Window window, AppSettings settings)
    {
        Stop(window);
        if (!settings.DockToTarget || string.IsNullOrWhiteSpace(settings.TargetWindowKeyword))
        {
            return;
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => DockOnce(window, settings.TargetWindowKeyword);
        timers[window] = timer;
        timer.Start();
        DockOnce(window, settings.TargetWindowKeyword);
    }

    public static void Stop(Window window)
    {
        if (timers.Remove(window, out var timer))
        {
            timer.Stop();
        }
    }

    private static void DockOnce(Window window, string keyword)
    {
        var target = FindWindow(keyword);
        if (target == IntPtr.Zero)
        {
            return;
        }

        if (!GetWindowRect(target, out var rect))
        {
            return;
        }

        var source = PresentationSource.FromVisual(window) as HwndSource;
        if (source?.CompositionTarget is not { } screen || IsIconic(target) || target == source.Handle) return;
        var transform = screen.TransformFromDevice;
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(target, 2), ref monitor)) return;
        var work = monitor.Work;
        var min = transform.Transform(new Point(work.Left, work.Top));
        var max = transform.Transform(new Point(work.Right, work.Bottom));
        var center = transform.Transform(new Point(rect.Right, (rect.Top + rect.Bottom) / 2d));
        window.Left = Math.Clamp(center.X, min.X, Math.Max(min.X, max.X - window.ActualWidth));
        window.Top = Math.Clamp(center.Y - window.ActualHeight / 2, min.Y, Math.Max(min.Y, max.Y - window.ActualHeight));
    }

    private static IntPtr FindWindow(string keyword)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle))
            {
                return true;
            }

            var title = new StringBuilder(256);
            GetWindowText(handle, title, title.Capacity);
            if (title.ToString().Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                found = handle;
                return false;
            }

            return true;
        }, IntPtr.Zero);
        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public RectNative Bounds, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr handle, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr handle, ref MonitorInfo info);
    private delegate bool EnumWindowsCallback(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out RectNative rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNative
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
