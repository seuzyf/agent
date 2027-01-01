using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VisionAiCopilot;

public sealed class ManualWindow : Window
{
    public ManualWindow(string json)
    {
        Title = "算子手册";
        Width = 760;
        Height = 720;
        MinWidth = 500;
        MinHeight = 400;
        Background = (Brush)Application.Current.FindResource("VoidBlack");
        Foreground = (Brush)Application.Current.FindResource("Ash");
        var text = new TextBox
        {
            Text = json,
            IsReadOnly = true,
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Geist Mono, JetBrains Mono, Consolas"),
            FontSize = 11,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = (Brush)Application.Current.FindResource("Ink"),
            Foreground = (Brush)Application.Current.FindResource("Ash"),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(14)
        };
        Content = text;
    }
}
