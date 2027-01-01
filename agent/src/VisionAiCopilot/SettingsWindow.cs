using System.Text;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VisionAiCopilot.Core;

namespace VisionAiCopilot;

public partial class SettingsWindow : Window
{
    readonly SettingsStore store;
    readonly AiClient client;
    readonly Dictionary<string, ModelProfile> profiles;
    readonly CancellationTokenSource lifetime = new();
    string provider = "";
    string model = "";
    string level = "minimal";
    public AppSettings Settings { get; private set; }

    public static string Unlock(ModelProfile profile)
    {
        if (string.IsNullOrEmpty(profile.ProtectedKey)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(profile.ProtectedKey), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is FormatException or CryptographicException) { return ""; }
    }
    static string Protect(string key) => string.IsNullOrWhiteSpace(key) ? "" : Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), null, DataProtectionScope.CurrentUser));

    public SettingsWindow(AppSettings settings, SettingsStore store, AiClient client)
    {
        this.store = store;
        this.client = client;
        Settings = settings;
        profiles = new(settings.Profiles);
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 32);
        Closed += (_, _) => lifetime.Cancel();
        PortBox.Text = settings.Port.ToString();
        FreePosition.IsChecked = !settings.DockToTarget;
        DockRight.IsChecked = settings.DockToTarget;
        TargetBox.Text = settings.TargetWindowKeyword;
        var current = settings.Provider;
        if (!profiles.ContainsKey(current) && settings.Model.Length != 0)
            profiles[current] = new(settings.BaseUrl, settings.Model, settings.Temperature, settings.Thinking, Protect(settings.ApiKey));
        foreach (var item in Protocol.GeminiModels)
            Option(ModelOptions, item, item, "Model", v => model = v).Margin = new Thickness(0, 0, 8, 6);
        foreach (var item in Protocol.Levels)
            Option(ThinkingOptions, item, item, "Level", v => level = v);
        foreach (var (name, id) in new[] { ("OpenAI", Protocol.Chat), ("Responses", Protocol.Responses), ("Gemini", Protocol.Gemini), ("Ollama", Protocol.Ollama) })
            Option(Protocols, name, id, "Provider", Switch);
        Select(Protocols, current);
        UrlBox.TextChanged += (_, _) =>
        {
            if (KeyBox.Password.Length > 0 && profiles.TryGetValue(provider, out var profile) &&
                !string.Equals(UrlBox.Text.Trim().TrimEnd('/'), profile.BaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                KeyBox.Clear();
        };
    }
    static RadioButton Option(Panel row, string label, string tag, string group, Action<string> action)
    {
        var button = new RadioButton { Content = label, Tag = tag, GroupName = group };
        button.Checked += (_, _) => action(tag);
        row.Children.Add(button);
        return button;
    }
    static void Select(Panel row, string id)
    {
        var options = row.Children.OfType<RadioButton>();
        (options.FirstOrDefault(b => Equals(b.Tag, id)) ?? options.First()).IsChecked = true;
    }
    void Remember()
    {
        if (provider == "") return;
        profiles[provider] = new(UrlBox.Text.Trim(), provider == Protocol.Gemini ? model : ModelBox.Text.Trim(), Temperature.Value, level, Protect(KeyBox.Password));
    }
    void Switch(string next)
    {
        Remember();
        Status.Text = "";
        provider = next;
        bool gemini = provider == Protocol.Gemini;
        var defaults = new ModelProfile(gemini ? "" : provider == Protocol.Ollama ? "http://127.0.0.1:11434" : "https://api.openai.com/v1",
            gemini ? Protocol.GeminiModels[0] : "", .2, "minimal", "");
        var profile = profiles.GetValueOrDefault(provider, defaults);
        UrlGroup.Visibility = ModelBox.Visibility = gemini ? Visibility.Collapsed : Visibility.Visible;
        ModelOptions.Visibility = ThinkingGroup.Visibility = gemini ? Visibility.Visible : Visibility.Collapsed;
        UrlBox.Text = profile.BaseUrl;
        KeyBox.Password = Unlock(profile);
        ModelBox.Text = profile.Model;
        Temperature.Value = profile.Temperature;
        if (gemini)
        {
            Select(ModelOptions, profile.Model);
            Select(ThinkingOptions, profile.Thinking);
        }
    }
    void PageChanged(object sender, RoutedEventArgs args)
    {
        if (Test == null) return;
        bool api = ModelTab.IsChecked == true;
        ModelPanel.Visibility = api ? Visibility.Visible : Visibility.Collapsed;
        CcdPanel.Visibility = api ? Visibility.Collapsed : Visibility.Visible;
        Test.Content = api ? "测试模型" : "测试 CCD";
        Status.Text = "";
    }
    AppSettings Read()
    {
        if (!int.TryParse(PortBox.Text, out int port) || port is < 1 or > 65535) throw new FormatException("CCD 端口应为 1–65535。");
        Remember();
        var profile = profiles[provider];
        return new AppSettings
        {
            Profiles = new(profiles),
            Provider = provider,
            BaseUrl = profile.BaseUrl,
            ApiKey = KeyBox.Password.Trim(),
            Model = profile.Model,
            Temperature = profile.Temperature,
            Thinking = profile.Thinking,
            Port = port,
            DockToTarget = DockRight.IsChecked == true,
            TargetWindowKeyword = TargetBox.Text.Trim()
        };
    }
    async void TestClick(object sender, RoutedEventArgs args)
    {
        Test.IsEnabled = ModelPanel.IsEnabled = CcdPanel.IsEnabled = ModelTab.IsEnabled = ConnectionTab.IsEnabled = false;
        Status.Foreground = (Brush)FindResource("Ash");
        Status.Text = "连接中…";
        try
        {
            var settings = Read();
            if (ModelTab.IsChecked == true)
            {
                if (!await client.TestConnectionAsync(settings, lifetime.Token)) throw new InvalidOperationException("模型返回的内容不符合预期。");
                Status.Text = $"{settings.Model} 文本测试通过";
            }
            else
            {
                using var http = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                var health = await new VisionHttpClient(http, () => settings.VisionUrl).GetHealthAsync(timeout.Token);
                if (!health.Ok || health.App != "CcdVisionStudio") throw new InvalidOperationException("未识别到 CcdVisionStudio。");
                Status.Text = $"{health.App} {health.Version} 已连接";
            }
            Status.Foreground = (Brush)FindResource("SuccessGreen");
        }
        catch (Exception ex) { Failure(ex); }
        finally { Test.IsEnabled = ModelPanel.IsEnabled = CcdPanel.IsEnabled = ModelTab.IsEnabled = ConnectionTab.IsEnabled = true; }
    }
    void Failure(Exception ex) { Status.Foreground = (Brush)FindResource("CoralPulse"); Status.Text = ex.Message; }
    async void SaveClick(object sender, RoutedEventArgs args)
    {
        try { Settings = Read(); await store.SaveAsync(Settings); if (IsVisible) DialogResult = true; }
        catch (Exception ex) { Failure(ex); }
    }
}
