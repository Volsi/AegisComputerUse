using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AegisComputerUse.Core.Gemini;
using AegisComputerUse.Core.Security;

namespace AegisComputerUse.App;

public partial class GatewayLauncherWindow : Window
{
    public string? SelectedProxyUrl { get; private set; }
    public bool ShowOnStartup { get; private set; } = true;
    private bool _isTesting;

    public GatewayLauncherWindow(string? initialProxy, bool showOnStartup = true)
    {
        InitializeComponent();
        ProxyUrlBox.Text = initialProxy ?? string.Empty;
        ShowOnStartupCheck.IsChecked = showOnStartup;
        ShowOnStartup = showOnStartup;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        string? exePath = FindAntigravityGatewayExe();
        if (exePath is null)
        {
            ExternalGatewayStatusText.Text = "Antigravity_Gateway.exe не найден рядом с приложением — используйте встроенные пресеты VPN (Happ / Clash / Системный).";
            LaunchExternalGatewayBtn.IsEnabled = false;
        }
        else
        {
            ExternalGatewayStatusText.Text = $"Найден: {Path.GetFileName(exePath)}. Запускает ProxyBridge (порт 8586) для VPN-сессии.";
        }

        // If no proxy was configured yet, try silent auto-detect first
        if (string.IsNullOrWhiteSpace(ProxyUrlBox.Text))
        {
            string? detected = await GeminiApiClient.DetectActiveLocalProxyAsync();
            if (!string.IsNullOrWhiteSpace(detected))
            {
                ProxyUrlBox.Text = detected;
            }
        }

        await RunGatewayTestAsync();
    }

    private void OnHeaderDragMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private async void OnPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string url })
        {
            ProxyUrlBox.Text = url;
            await RunGatewayTestAsync();
        }
    }

    private async void OnAutoDetectClick(object sender, RoutedEventArgs e)
    {
        AutoDetectBtn.IsEnabled = false;
        AutoDetectBtn.Content = "⏳ Поиск...";
        try
        {
            string? detected = await GeminiApiClient.DetectActiveLocalProxyAsync();
            if (!string.IsNullOrWhiteSpace(detected))
            {
                ProxyUrlBox.Text = detected;
                SetStatus("#10B981", "#0D241D", "#155E44", "Найден локальный прокси", $"Обнаружен активный порт: {detected}. Проверяем доступ к API...", "…");
                await RunGatewayTestAsync();
            }
            else
            {
                SetStatus("#F59E0B", "#231B0E", "#78350F", "Локальный прокси не обнаружен", "Активные порты Happ (10809/10808), Clash (7890) или Bridge (8586) не найдены. Используется системная сеть / TUN VPN.", "—");
                await RunGatewayTestAsync();
            }
        }
        finally
        {
            AutoDetectBtn.Content = "⚡ Авто-поиск";
            AutoDetectBtn.IsEnabled = true;
        }
    }

    private async void OnLaunchExternalGatewayClick(object sender, RoutedEventArgs e)
    {
        string? exePath = FindAntigravityGatewayExe();
        if (exePath is null || !File.Exists(exePath))
        {
            SetStatus("#EF4444", "#261215", "#7F1D1D", "Файл не найден", "Поместите Antigravity_Gateway.exe в папку tools рядом с AegisComputerUse.exe.", "ERR");
            return;
        }

        LaunchExternalGatewayBtn.IsEnabled = false;
        LaunchExternalGatewayBtn.Content = "⏳ Запуск...";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty
            };
            Process.Start(psi);

            SetStatus("#38BDF8", "#0E2034", "#1D4E78", "Запуск Antigravity Gateway...", "Ожидание готовности порта ProxyBridge (127.0.0.1:8586)...", "…");

            // Wait up to 4 seconds for port 8586 to open
            bool bridgeReady = false;
            for (int i = 0; i < 8; i++)
            {
                await Task.Delay(500);
                if (await IsLocalPortOpenAsync(8586))
                {
                    bridgeReady = true;
                    break;
                }
            }

            ProxyUrlBox.Text = bridgeReady ? "http://127.0.0.1:8586" : "http://127.0.0.1:8586";
            await RunGatewayTestAsync();
        }
        catch (Exception ex)
        {
            SetStatus("#EF4444", "#261215", "#7F1D1D", "Ошибка запуска Gateway.exe", LogRedactor.Redact(ex.Message), "ERR");
        }
        finally
        {
            LaunchExternalGatewayBtn.Content = "🚀 Запустить Gateway.exe";
            LaunchExternalGatewayBtn.IsEnabled = true;
        }
    }

    private async void OnTestConnectionClick(object sender, RoutedEventArgs e) =>
        await RunGatewayTestAsync();

    private async Task RunGatewayTestAsync()
    {
        if (_isTesting) return;
        _isTesting = true;
        TestConnectionBtn.IsEnabled = false;
        TestConnectionBtn.Content = "⏳ Проверка...";

        string rawProxy = ProxyUrlBox.Text.Trim();
        string? normalizedProxy = string.IsNullOrWhiteSpace(rawProxy) ? null : rawProxy;
        GeminiApiClient.GlobalProxyUrl = normalizedProxy;

        SetStatus("#38BDF8", "#101B2B", "#223A5A", "Проверка соединения через шлюз...",
            normalizedProxy is null ? "Тестирование через системную сеть / TUN VPN..." : $"Тестирование туннеля {normalizedProxy} → Gemini API (TLS 1.3)...", "…");

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var handler = GeminiApiClient.CreateSocketsHttpHandler(GeminiApiClient.ValidateGoogleCertificate);
            using var http = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(8) };

            var sw = Stopwatch.StartNew();
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models");
            using HttpResponseMessage resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            sw.Stop();

            int code = (int)resp.StatusCode;
            string ms = $"{Math.Max(1, sw.ElapsedMilliseconds)} мс";

            if (code == 403)
            {
                string body = await resp.Content.ReadAsStringAsync(cts.Token);
                if (body.Contains("location is not supported", StringComparison.OrdinalIgnoreCase))
                {
                    SetStatus("#F59E0B", "#241A0D", "#78350F",
                        "Региональное ограничение Google (HTTP 403)",
                        "Сервер Google отвечает, но текущий IP заблокирован по региону. Включите Happ / VPN и выберите порт (10809 / 10808 / 8586).",
                        ms);
                    return;
                }
            }

            // 200, 400, 401, 403 (missing API key) all prove TLS 1.3 tunnel to Gemini API works!
            SetStatus("#10B981", "#0C211A", "#155E44",
                "Шлюз готов к работе (TLS 1.3 OK)",
                normalizedProxy is null
                    ? $"Прямое / системное подключение к Google Gemini API активно ({ms}). Можно запускать Aegis."
                    : $"Туннель {normalizedProxy} успешно подключён к Google Gemini API ({ms}). Можно запускать Aegis.",
                ms);
        }
        catch (Exception ex)
        {
            string msg = LogRedactor.Redact(ex.InnerException?.Message ?? ex.Message);
            SetStatus("#EF4444", "#261215", "#7F1D1D",
                "Шлюз недоступен",
                $"Не удалось подключиться ({msg}). Проверьте, запущен ли Happ / Clash / Gateway.exe, или выберите другой порт.",
                "ERR");
        }
        finally
        {
            TestConnectionBtn.Content = "🔍 Проверить шлюз";
            TestConnectionBtn.IsEnabled = true;
            _isTesting = false;
        }
    }

    private void OnLaunchAppClick(object sender, RoutedEventArgs e)
    {
        string rawProxy = ProxyUrlBox.Text.Trim();
        SelectedProxyUrl = string.IsNullOrWhiteSpace(rawProxy) ? null : rawProxy;
        ShowOnStartup = ShowOnStartupCheck.IsChecked == true;
        GeminiApiClient.GlobalProxyUrl = SelectedProxyUrl;
        SaveGatewaySettings(SelectedProxyUrl, ShowOnStartup);
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void SetStatus(string dotHex, string bgHex, string borderHex, string title, string detail, string latency)
    {
        StatusDot.Fill = BrushFromHex(dotHex);
        StatusCardBorder.Background = BrushFromHex(bgHex);
        StatusCardBorder.BorderBrush = BrushFromHex(borderHex);
        StatusTitleText.Text = title;
        StatusDetailText.Text = detail;
        LatencyText.Text = latency;
    }

    private static SolidColorBrush BrushFromHex(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));

    private static async Task<bool> IsLocalPortOpenAsync(int port)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            await tcp.ConnectAsync(IPAddress.Loopback, port, cts.Token);
            return tcp.Connected;
        }
        catch
        {
            return false;
        }
    }

    public static string? FindAntigravityGatewayExe()
    {
        string[] candidates =
        [
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "Antigravity_Gateway.exe"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Antigravity_Gateway.exe"),
            @"D:\AegisComputerUse\tools\Antigravity_Gateway.exe"
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    public static (string? ProxyUrl, bool ShowGatewayOnStartup) LoadGatewaySettings()
    {
        try
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AegisComputerUse",
                "settings.json");
            if (!File.Exists(path)) return (null, true);

            var node = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
            if (node is null) return (null, true);

            string? proxy = node["proxy"]?.GetValue<string?>();
            bool showOnStartup = node["showGatewayOnStartup"] is JsonNode showNode
                ? showNode.GetValue<bool>()
                : true;
            return (string.IsNullOrWhiteSpace(proxy) ? null : proxy, showOnStartup);
        }
        catch
        {
            return (null, true);
        }
    }

    public static void SaveGatewaySettings(string? proxyUrl, bool showGatewayOnStartup)
    {
        try
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AegisComputerUse",
                "settings.json");
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            JsonObject node = File.Exists(path)
                ? (JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? new JsonObject())
                : new JsonObject();

            node["proxy"] = proxyUrl ?? string.Empty;
            node["showGatewayOnStartup"] = showGatewayOnStartup;
            File.WriteAllText(path, node.ToJsonString());
        }
        catch
        {
            // Ignore write errors
        }
    }
}
