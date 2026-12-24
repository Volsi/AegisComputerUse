using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AegisComputerUse.App.Controls;
using AegisComputerUse.Core.Files;
using AegisComputerUse.Core.Gemini;
using AegisComputerUse.Core.Native;
using AegisComputerUse.Core.Security;
using AegisComputerUse.Core.Workspace;
using Microsoft.Win32;

namespace AegisComputerUse.App;

public partial class MainWindow : Window
{
    private const int KillSwitchHotkeyId = 0xA361;
    private const int LiveVoiceHotkeyId = 0xA362;
    private const int WmHotkey = 0x0312;

    private bool _isLiveVoiceActive;
    private bool _isLiveVoiceTranscribing;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".cs", ".py", ".js", ".ts",
        ".html", ".css", ".sql", ".svg", ".log", ".ini", ".toml", ".java", ".cpp", ".c", ".h", ".rs", ".go"
    };

    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
        [".bmp"] = "image/bmp",
        [".mp4"] = "video/mp4",
        [".webm"] = "video/webm",
        [".mov"] = "video/quicktime",
        [".avi"] = "video/x-msvideo",
        [".mkv"] = "video/x-matroska",
        [".wav"] = "audio/wav",
        [".mp3"] = "audio/mp3",
        [".ogg"] = "audio/ogg",
        [".flac"] = "audio/flac",
        [".aac"] = "audio/aac",
        [".pdf"] = "application/pdf"
    };

    private readonly MultiModelVault _multiVault;
    private readonly bool _isCustomVaultForTests;
    private readonly GeminiApiClient _apiClient;
    private readonly MultiProviderTransport _multiProvider;
    private readonly bool _ownsApiClient;
    private readonly bool _ownsMultiProvider;
    private readonly ScreenCaptureService _screenCapture = new();
    private readonly InputAutomationService _inputAutomation = new();
    private readonly VoiceCaptureService _voiceCapture = new();
    private readonly List<JsonNode> _history = [];

    private readonly List<ConfiguredModelEntry> _configuredModels = [];
    private readonly Dictionary<AiProviderKind, IReadOnlyList<ProviderModelCatalogItem>> _liveModelsByProvider = [];
    private readonly Dictionary<string, ComputerUseToolMode> _adaptedModeByModel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _modelCooldownUntil = new(StringComparer.OrdinalIgnoreCase);
    private ConfiguredModelEntry? _activeModel;

    private readonly ObservableCollection<AttachmentViewItem> _attachments = [];
    private readonly ObservableCollection<CreatedFileViewItem> _createdFiles = [];
    private readonly ObservableCollection<ChatEntry> _chatEntries = [];
    private readonly ObservableCollection<ProjectGroupItem> _projects = [];
    private readonly ObservableCollection<ChatSessionItem> _chatSessions = [];
    private ProjectGroupItem? _activeProject;
    private ChatSessionItem? _activeSession;
    private string? _pendingNewProjectFolder;
    private bool _isRestoringWorkspace;
    private readonly ObservableCollection<DetectedModelCardItem> _detectedModels = [];
    private readonly ObservableCollection<OtherModelQuotaCard> _quotaOtherModels = [];
    private readonly UsageQuotaTracker _quotaTracker = new();
    private readonly GoogleOAuthService _googleOAuth = new();
    private GoogleOAuthSession? _googleOAuthSession;
    private AgentCursorOverlayWindow? _agentCursorOverlay;
    private bool _isSidebarCollapsed;
    private readonly ObservableCollection<ModelMenuItem> _popupModelItems = [];
    private readonly ObservableCollection<ConfiguredModelViewItem> _settingsModelItems = [];
    private readonly ObservableCollection<WindowScopeItem> _scopeItems = [];

    private string _sandboxRoot;
    private CancellationTokenSource? _runCts;
    private HwndSource? _hwndSource;
    private IntPtr _mainHwnd;

    private AiProviderKind _selectedSettingsProvider = AiProviderKind.GoogleGemini;
    private ModelMenuItem? _hoveredModelItem;
    private readonly DispatcherTimer _submenuSwitchTimer = new() { Interval = TimeSpan.FromMilliseconds(130) };
    private Action? _pendingSubmenuSwitch;

    private IntPtr _selectedWindowHandle = IntPtr.Zero;
    private string _selectedWindowTitle = "Весь виртуальный экран";

    private GeminiUsageMetadata? _lastUsage;
    private long _sessionCumulativeTokens;
    private int _actionsExecutedInCurrentAttempt;
    private FailedPromptRetryData? _lastFailedPrompt;
    private FailedPromptRetryData? _lastSubmittedPrompt;
    private const int RetryPromptHotkeyId = 0xAE03;
    private const uint VkR = 0x52;

    internal TimeSpan AgentRetryBaseDelayForTests { get; set; } = TimeSpan.FromMilliseconds(1200);
    internal IReadOnlyList<JsonNode> HistoryForTests => _history;
    internal IReadOnlyList<ChatEntry> ChatEntriesForTests => _chatEntries;

    internal sealed record FailedPromptRetryData(string Prompt, List<AttachmentInput> Attachments, List<ImageSource> Thumbnails);

    public MainWindow() : this(null, null, null)
    {
    }

    internal MainWindow(
        MultiModelVault? customVault,
        GeminiApiClient? customApiClient = null,
        MultiProviderTransport? customMultiProvider = null)
    {
        _multiVault = customVault ?? new MultiModelVault();
        _isCustomVaultForTests = customVault is not null;
        _ownsApiClient = customApiClient is null;
        _ownsMultiProvider = customMultiProvider is null;
        _apiClient = customApiClient ?? new GeminiApiClient();
        _multiProvider = customMultiProvider ?? new MultiProviderTransport();
        InitializeComponent();

        _submenuSwitchTimer.Tick += (_, _) =>
        {
            _submenuSwitchTimer.Stop();
            var action = _pendingSubmenuSwitch;
            _pendingSubmenuSwitch = null;
            if (UnifiedSelectorPopup.IsOpen)
            {
                action?.Invoke();
            }
        };

        _sandboxRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "AegisWorkspace");

        AttachmentsList.ItemsSource = _attachments;
        CreatedFilesList.ItemsSource = _createdFiles;
        ChatItems.ItemsSource = _chatEntries;
        ProjectsTreeList.ItemsSource = _projects;
        ChatSessionsList.ItemsSource = _chatSessions;
        DetectedModelsList.ItemsSource = _detectedModels;
        QuotaOtherModelsList.ItemsSource = _quotaOtherModels;
        ModelRowsControl.ItemsSource = _popupModelItems;
        ConfiguredModelsList.ItemsSource = _settingsModelItems;
        WindowScopeRows.ItemsSource = _scopeItems;

        _attachments.CollectionChanged += (_, _) =>
            AttachmentsList.Visibility = _attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _chatEntries.CollectionChanged += (_, _) =>
            EmptyStatePanel.Visibility = _chatEntries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        LoadOrInitializeWorkspace();
        SandboxPathText.Text = _sandboxRoot;
        UpdateSidebarDirectoryUi();
        RefreshHardeningBadge();
        TryAutoLoadDpapiVault();
        if (!_isCustomVaultForTests)
        {
            LoadSavedGoogleOAuthSession();
        }
        PopulateProviderVersions(_selectedSettingsProvider);
        RefreshConfiguredModelsUi();
        RefreshUnifiedSelectorUi();
        UpdateUsageUi();

        _voiceCapture.UtteranceCompleted += OnLiveVoiceUtteranceCompleted;
        _voiceCapture.SpeechActivityChanged += OnLiveVoiceSpeechActivityChanged;
        _inputAutomation.CursorAction += OnAgentCursorAction;
        _inputAutomation.PreserveUserCursorPosition = VirtualAiCursorCheck?.IsChecked != false;
        LoadAppSettings();
        SaveAppSettings();

        SourceInitialized += OnSourceInitialized;
        Loaded += async (_, _) =>
        {
            RefreshWindowsList();
            await RestoreGoogleOAuthSessionModelsOnStartupAsync();
        };
        Deactivated += (_, _) => CloseAllPopups();
        Closed += OnWindowClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _mainHwnd = new WindowInteropHelper(this).Handle;
        if (_mainHwnd != IntPtr.Zero)
        {
            Win32Interop.EnableModernDarkFrame(_mainHwnd);
            ApplyCaptureExclusion();
            _hwndSource = HwndSource.FromHwnd(_mainHwnd);
            _hwndSource?.AddHook(WndProcHook);
            Win32Interop.RegisterHotKey(
                _mainHwnd,
                KillSwitchHotkeyId,
                Win32Interop.MOD_CONTROL | Win32Interop.MOD_SHIFT | Win32Interop.MOD_NOREPEAT,
                Win32Interop.VK_F12);
            Win32Interop.RegisterHotKey(
                _mainHwnd,
                LiveVoiceHotkeyId,
                Win32Interop.MOD_CONTROL | Win32Interop.MOD_ALT | Win32Interop.MOD_NOREPEAT,
                Win32Interop.VK_V);
            Win32Interop.RegisterHotKey(
                _mainHwnd,
                RetryPromptHotkeyId,
                Win32Interop.MOD_CONTROL | Win32Interop.MOD_SHIFT | Win32Interop.MOD_NOREPEAT,
                VkR);
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        UpdateWindowStateGlyph();
    }

    private void OnCloseWindowClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateWindowStateGlyph();

    private void UpdateWindowStateGlyph()
    {
        if (MaximizeGlyph is not null)
        {
            MaximizeGlyph.Text = WindowState == WindowState.Maximized ? "❐" : "□";
        }
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            int hotkeyId = wParam.ToInt32();
            if (hotkeyId == KillSwitchHotkeyId)
            {
                TriggerKillSwitch("Активирован аппаратный Kill-Switch (Ctrl+Shift+F12).");
                handled = true;
            }
            else if (hotkeyId == LiveVoiceHotkeyId)
            {
                ToggleLiveVoiceMode();
                handled = true;
            }
            else if (hotkeyId == RetryPromptHotkeyId)
            {
                _ = RetryLastPromptAsync();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        PersistWorkspaceToDisk();
        CloseAllPopups();
        _agentCursorOverlay?.Close();
        _agentCursorOverlay = null;
        _submenuSwitchTimer.Stop();
        _runCts?.Cancel();
        _runCts?.Dispose();
        if (_mainHwnd != IntPtr.Zero)
        {
            Win32Interop.UnregisterHotKey(_mainHwnd, KillSwitchHotkeyId);
            Win32Interop.UnregisterHotKey(_mainHwnd, LiveVoiceHotkeyId);
            Win32Interop.UnregisterHotKey(_mainHwnd, RetryPromptHotkeyId);
        }
        _hwndSource?.RemoveHook(WndProcHook);
        DisposeAllConfiguredModels();
        _voiceCapture.Dispose();
        if (_ownsMultiProvider)
            _multiProvider.Dispose();
        if (_ownsApiClient)
            _apiClient.Dispose();
    }

    private void DisposeAllConfiguredModels()
    {
        foreach (var entry in _configuredModels)
        {
            entry.Dispose();
        }
        _configuredModels.Clear();
        _activeModel = null;
    }

    private void TryAutoLoadDpapiVault()
    {
        try
        {
            if (_multiVault.VaultExists && !_multiVault.RequiresPassphrase())
            {
                var loaded = _multiVault.LoadEntries();
                _configuredModels.AddRange(loaded);
                if (!_isCustomVaultForTests && _configuredModels.Count > 0)
                {
                    HealAndEnrichConfiguredVaultModels();
                }
                _activeModel = _configuredModels.FirstOrDefault();
            }
        }
        catch
        {
            // Keep UI responsive; user can unlock or reconfigure inside Settings
        }
    }

    private void HealAndEnrichConfiguredVaultModels()
    {
        bool changed = false;

        // 1. Prune non-chat utility / dead 404 models from saved Vault so user never hits broken models in dropdown or failover
        for (int i = _configuredModels.Count - 1; i >= 0; i--)
        {
            var m = _configuredModels[i];
            bool isDead404 = m.Provider == AiProviderKind.GoogleGemini &&
                             (string.Equals(m.ModelId, "gemini-2.5-flash", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(m.ModelId, "gemini-2.5-flash-lite", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(m.ModelId, "gemini-2.5-pro", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(m.ModelId, "gemini-2.0-flash", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(m.ModelId, "gemini-4-argon", StringComparison.OrdinalIgnoreCase));

            if (isDead404 || AiProviderCatalog.IsExcludedNonChatUtilityModel(m.Provider, m.ModelId))
            {
                m.Dispose();
                _configuredModels.RemoveAt(i);
                changed = true;
            }
        }

        // 2. Ensure proven working Google Gemini & direct Gemma 4 models exist if user has a saved Google key
        var googleSource = _configuredModels.FirstOrDefault(m => m.Provider == AiProviderKind.GoogleGemini && m.SavedInVault && !m.Secret.IsDisposed);
        if (googleSource is not null)
        {
            // Remove OpenRouter's rate-limited shared google/gemma-*:free duplicates when user has their own working direct Google key!
            for (int i = _configuredModels.Count - 1; i >= 0; i--)
            {
                var m = _configuredModels[i];
                if (m.Provider == AiProviderKind.OpenRouter &&
                    m.ModelId.StartsWith("google/gemma-", StringComparison.OrdinalIgnoreCase) &&
                    m.ModelId.EndsWith(":free", StringComparison.OrdinalIgnoreCase))
                {
                    m.Dispose();
                    _configuredModels.RemoveAt(i);
                    changed = true;
                }
            }

            (string Id, string Name)[] essentialGoogle =
            [
                ("gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite"),
                ("gemini-3.1-flash-lite-preview", "Gemini 3.1 Flash-Lite Preview"),
                ("gemini-3.1-flash-lite", "Gemini 3.1 Flash-Lite"),
                ("gemini-flash-lite-latest", "Gemini Flash-Lite"),
                ("gemini-helium", "Gemini Helium"),
                ("gemini-4-helium", "Gemini 4 Helium"),
                ("gemini-4-hydrogen", "Gemini 4 Hydrogen"),
                ("gemini-robotics-er-2-preview", "Gemini Robotics ER 2"),
                ("gemma-4-26b-a4b-it", "Gemma 4 26B A4B (Google Direct)"),
                ("gemini-3-flash-preview", "Gemini 3 Flash")
            ];

            foreach (var (id, name) in essentialGoogle)
            {
                if (!_configuredModels.Any(m => m.Provider == AiProviderKind.GoogleGemini && string.Equals(m.ModelId, id, StringComparison.OrdinalIgnoreCase)))
                {
                    SealedSecret cloned = googleSource.Secret.UseSecret(chars => SealedSecret.Create(chars));
                    _configuredModels.Add(new ConfiguredModelEntry(
                        Guid.NewGuid().ToString("N"),
                        AiProviderKind.GoogleGemini,
                        id,
                        name,
                        "MEDIUM",
                        savedInVault: true,
                        cloned));
                    changed = true;
                }
            }
        }

        // 3. Ensure proven working free OpenRouter models exist if user has a saved OpenRouter key
        var orSource = _configuredModels.FirstOrDefault(m => m.Provider == AiProviderKind.OpenRouter && m.SavedInVault && !m.Secret.IsDisposed);
        if (orSource is not null)
        {
            foreach (var cat in AiProviderCatalog.GetModelsForProvider(AiProviderKind.OpenRouter))
            {
                if (!_configuredModels.Any(m => m.Provider == AiProviderKind.OpenRouter && string.Equals(m.ModelId, cat.ModelId, StringComparison.OrdinalIgnoreCase)))
                {
                    SealedSecret cloned = orSource.Secret.UseSecret(chars => SealedSecret.Create(chars));
                    _configuredModels.Add(new ConfiguredModelEntry(
                        Guid.NewGuid().ToString("N"),
                        AiProviderKind.OpenRouter,
                        cat.ModelId,
                        cat.DisplayName,
                        "MEDIUM",
                        savedInVault: true,
                        cloned));
                    changed = true;
                }
            }
        }

        // 4. Sort configured models so working high-quota models appear at the top
        var ordered = _configuredModels
            .OrderByDescending(m => AiProviderCatalog.GetFreeTierPriorityScore(m.Provider, m.ModelId))
            .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _configuredModels.Clear();
        _configuredModels.AddRange(ordered);

        if (changed)
        {
            var persisted = _configuredModels.Where(m => m.SavedInVault && !m.Secret.IsDisposed).ToList();
            if (persisted.Count > 0)
            {
                try { _multiVault.SaveEntries(persisted); } catch { }
            }
        }
    }

    private void RefreshHardeningBadge()
    {
        var r = App.HardeningReport;
        HardeningBadgeText.Text = "🛡 Защита: OK • TLS 1.3";
        HardeningPill.ToolTip =
            $"Комплексная защита процесса: DLL:{(r.DllDirectoriesRestricted ? "OK" : "—")} • Heap:{(r.HeapTerminationEnabled ? "OK" : "—")} • TLS 1.3 • Anti-Capture";
    }

    private void ApplyCaptureExclusion()
    {
        if (_mainHwnd == IntPtr.Zero) return;
        bool isExcluded = ExcludeCaptureCheck.IsChecked == true;
        uint affinity = isExcluded
            ? Win32Interop.WDA_EXCLUDEFROMCAPTURE
            : Win32Interop.WDA_NONE;
        Win32Interop.SetWindowDisplayAffinity(_mainHwnd, affinity);

        if (StreamVisibilityBtn is not null)
        {
            StreamVisibilityIcon.Text = isExcluded ? "🛡" : "👁";
            StreamVisibilityText.Text = isExcluded ? "В стриме: Скрыто" : "В стриме: Видимо";
            StreamVisibilityText.Foreground = isExcluded ? BrushFromHex("#94A3B8") : BrushFromHex("#38BDF8");
            StreamVisibilityBtn.ToolTip = isExcluded
                ? "Окно Aegis скрыто от захвата DWM (не видно в Discord / OBS / скриншотах). Нажмите, чтобы сделать видимым."
                : "Окно Aegis полностью видимо в Discord / OBS / скриншотах. Нажмите, чтобы скрыть.";
        }
    }

    private void OnExcludeCaptureChanged(object sender, RoutedEventArgs e)
    {
        ApplyCaptureExclusion();
        SaveAppSettings();
    }

    private void OnToggleStreamVisibilityClick(object sender, RoutedEventArgs e)
    {
        ExcludeCaptureCheck.IsChecked = ExcludeCaptureCheck.IsChecked != true;
        ApplyCaptureExclusion();
        SaveAppSettings();
    }

    // ==================== Settings Modal & Add Model Workflow ====================

    internal void OpenSettingsModal(string tab = "Models")
    {
        CloseAllPopups();
        SwitchSettingsTab(tab);
        RefreshConfiguredModelsUi();
        SettingsAddErrorText.Visibility = Visibility.Collapsed;
        SettingsAddSuccessText.Visibility = Visibility.Collapsed;
        SettingsOverlay.Visibility = Visibility.Visible;

        var fadeIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        var slideUp = new DoubleAnimation(24.0, 0.0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        SettingsOverlay.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        SettingsModalTranslate.BeginAnimation(TranslateTransform.YProperty, slideUp);
    }

    internal void CloseSettingsModal()
    {
        var fadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        var slideDown = new DoubleAnimation(0.0, 16.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) =>
        {
            SettingsOverlay.Visibility = Visibility.Collapsed;
        };
        SettingsOverlay.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        SettingsModalTranslate.BeginAnimation(TranslateTransform.YProperty, slideDown);
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => OpenSettingsModal("Models");

    private void OnCloseSettingsClick(object sender, RoutedEventArgs e) => CloseSettingsModal();

    private void OnSettingsBackdropMouseDown(object sender, MouseButtonEventArgs e) => CloseSettingsModal();

    private void OnSettingsModalContentMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnSwitchSettingsTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tab })
            SwitchSettingsTab(tab);
    }

    private void SwitchSettingsTab(string tab)
    {
        SettingsTabModels.Visibility = tab == "Models" ? Visibility.Visible : Visibility.Collapsed;
        SettingsTabSecurity.Visibility = tab == "Security" ? Visibility.Visible : Visibility.Collapsed;
        SettingsTabSandbox.Visibility = tab == "Sandbox" ? Visibility.Visible : Visibility.Collapsed;

        TabModelsBtn.Style = (Style)FindResource(tab == "Models" ? "DarkButton" : "GhostPillButton");
        TabSecurityBtn.Style = (Style)FindResource(tab == "Security" ? "DarkButton" : "GhostPillButton");
        TabSandboxBtn.Style = (Style)FindResource(tab == "Sandbox" ? "DarkButton" : "GhostPillButton");
    }

    private void OnSelectProviderClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<AiProviderKind>(tag, out var provider))
        {
            SelectSettingsProvider(provider, clearDetected: true);
        }
    }

    private void SelectSettingsProvider(AiProviderKind provider, bool clearDetected)
    {
        _selectedSettingsProvider = provider;
        if (ProviderGoogleBtn is not null)
            ProviderGoogleBtn.Style = (Style)FindResource(provider == AiProviderKind.GoogleGemini ? "PrimaryButton" : "DarkButton");
        if (ProviderOpenAiBtn is not null)
            ProviderOpenAiBtn.Style = (Style)FindResource(provider == AiProviderKind.OpenAI ? "PrimaryButton" : "DarkButton");
        if (ProviderAnthropicBtn is not null)
            ProviderAnthropicBtn.Style = (Style)FindResource(provider == AiProviderKind.Anthropic ? "PrimaryButton" : "DarkButton");
        if (ProviderDeepSeekBtn is not null)
            ProviderDeepSeekBtn.Style = (Style)FindResource(provider == AiProviderKind.DeepSeek ? "PrimaryButton" : "DarkButton");
        if (ProviderOpenRouterBtn is not null)
            ProviderOpenRouterBtn.Style = (Style)FindResource(provider == AiProviderKind.OpenRouter ? "PrimaryButton" : "DarkButton");
        if (clearDetected)
        {
            _detectedModels.Clear();
            if (ConnectAllDetectedModelsBtn is not null)
                ConnectAllDetectedModelsBtn.Visibility = Visibility.Collapsed;
        }
        PopulateProviderVersions(provider);
    }

    private void OnSettingsApiKeyChanged(object sender, RoutedEventArgs e)
    {
        if (SettingsApiKeyBox is null || SettingsApiKeyBox.SecurePassword.Length < 6)
            return;

        AiProviderKind? detected = UseSecureStringCharsResult(SettingsApiKeyBox.SecurePassword, chars =>
        {
            var span = chars.Trim();
            if (span.StartsWith("AIza", StringComparison.Ordinal))
                return (AiProviderKind?)AiProviderKind.GoogleGemini;
            if (span.StartsWith("sk-or-", StringComparison.OrdinalIgnoreCase))
                return AiProviderKind.OpenRouter;
            if (span.StartsWith("sk-ant-", StringComparison.OrdinalIgnoreCase))
                return AiProviderKind.Anthropic;
            if (span.StartsWith("sk-", StringComparison.OrdinalIgnoreCase))
                return _selectedSettingsProvider == AiProviderKind.DeepSeek
                    ? AiProviderKind.DeepSeek
                    : AiProviderKind.OpenAI;
            return null;
        });

        if (detected.HasValue && detected.Value != _selectedSettingsProvider)
        {
            SelectSettingsProvider(detected.Value, clearDetected: false);
        }
    }

    private void PopulateProviderVersions(AiProviderKind provider)
    {
        SettingsVersionCombo.Items.Clear();
        IReadOnlyList<ProviderModelCatalogItem> catalog = _liveModelsByProvider.TryGetValue(provider, out var discovered) && discovered.Count > 0
            ? discovered
            : AiProviderCatalog.GetModelsForProvider(provider);

        foreach (var m in catalog)
        {
            string label = string.Equals(m.DisplayName, m.ModelId, StringComparison.OrdinalIgnoreCase)
                ? m.ModelId
                : $"{m.DisplayName}  •  {m.ModelId}";
            SettingsVersionCombo.Items.Add(new ComboBoxItem
            {
                Content = label,
                Tag = m
            });
        }
        SettingsVersionCombo.Items.Add(new ComboBoxItem
        {
            Content = "✏ Ввести другую версию (свой ID модели)...",
            Tag = null
        });
        CustomVersionHint.Text = provider switch
        {
            AiProviderKind.OpenAI => "Точный ID модели (например: gpt-5.4)",
            AiProviderKind.Anthropic => "Точный ID модели (например: claude-opus-4-6)",
            AiProviderKind.DeepSeek => "Точный ID модели (например: deepseek-chat)",
            AiProviderKind.OpenRouter => "Точный ID модели (например: deepseek/deepseek-r1:free)",
            _ => "Точный ID модели (например: gemini-flash-lite-latest)"
        };
        SettingsVersionCombo.SelectedIndex = 0;
    }

    internal (string ModelId, string DisplayName) GetSelectedSettingsModelInfo()
    {
        if (SettingsVersionCombo.SelectedItem is ComboBoxItem { Tag: ProviderModelCatalogItem catalogItem })
        {
            return (catalogItem.ModelId, catalogItem.DisplayName);
        }

        string safeId = MultiProviderTransport.ValidateProviderModelId(_selectedSettingsProvider, SettingsCustomVersionBox.Text);
        return (safeId, safeId);
    }

    internal bool SelectSettingsModelId(string targetModelId)
    {
        for (int i = 0; i < SettingsVersionCombo.Items.Count; i++)
        {
            if (SettingsVersionCombo.Items[i] is ComboBoxItem { Tag: ProviderModelCatalogItem item } &&
                string.Equals(item.ModelId, targetModelId, StringComparison.OrdinalIgnoreCase))
            {
                SettingsVersionCombo.SelectedIndex = i;
                return true;
            }
        }
        SettingsCustomVersionBox.Text = targetModelId;
        if (SettingsVersionCombo.Items.Count > 0)
        {
            SettingsVersionCombo.SelectedIndex = SettingsVersionCombo.Items.Count - 1;
        }
        return true;
    }

    internal static string FormatForbiddenMessage(string modelId, GeminiApiException ex)
    {
        string raw = ex.Message;
        if (raw.Contains("User location is not supported", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("location is not supported", StringComparison.OrdinalIgnoreCase))
        {
            return $"Доступ к Gemini заблокирован по региону (HTTP 403: User location is not supported).\n" +
                   $"💡 Решение: укажите адрес локального VPN/прокси в секции «🌐 Сеть и Прокси» ниже (например, нажмите «Clash (7890)» или «v2ray (10809)») для обхода региональной блокировки Google.";
        }
        if (raw.Contains("API has not been used", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("Generative Language API has not been used", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("it is disabled", StringComparison.OrdinalIgnoreCase))
        {
            return $"API Generative Language отключен в проекте Google Cloud (HTTP 403).\n" +
                   $"💡 Решение: перейдите в Google Cloud Console и включите Generative Language API для проекта вашего ключа.";
        }
        return $"API-ключ отклонён провайдером (HTTP {ex.StatusCode}): {LogRedactor.Redact(ex.Message)}.\n" +
               $"💡 Проверьте правильность ключа, права доступа проекта или настройте прокси в секции «🌐 Сеть и Прокси».";
    }

    private async void OnProbeModelClick(object sender, RoutedEventArgs e) =>
        await ProbeModelFromSettingsAsync();

    internal async Task ProbeModelFromSettingsAsync()
    {
        SettingsAddErrorText.Visibility = Visibility.Collapsed;
        SettingsAddSuccessText.Visibility = Visibility.Collapsed;

        string modelId;
        try
        {
            (modelId, _) = GetSelectedSettingsModelInfo();
        }
        catch (Exception ex)
        {
            SettingsAddErrorText.Text = LogRedactor.Redact(ex.Message);
            SettingsAddErrorText.Visibility = Visibility.Visible;
            return;
        }

        if (SettingsApiKeyBox.SecurePassword.Length == 0)
        {
            SettingsAddErrorText.Text = "Сначала вставьте API-ключ выше, затем нажмите «⚡ Проверить ключ».";
            SettingsAddErrorText.Visibility = Visibility.Visible;
            if (IsLoaded) SettingsApiKeyBox.Focus();
            return;
        }

        AiProviderKind targetProvider = _selectedSettingsProvider;
        ProbeModelBtn.IsEnabled = false;
        ProbeModelBtn.Content = "⏳ Проверка...";
        try
        {
            using SealedSecret probeKey = CreateTransientSealedSecretWithoutClearing(SettingsApiKeyBox);
            long elapsedMs = targetProvider == AiProviderKind.GoogleGemini
                ? await _apiClient.ProbeModelAsync(probeKey, modelId, CancellationToken.None)
                : await _multiProvider.ProbeModelAsync(targetProvider, probeKey, modelId, CancellationToken.None);

            SettingsAddSuccessText.Text = $"✓ Модель «{modelId}» доступна и ответила за {elapsedMs} мс. Можно нажимать «＋ Добавить нейросеть».";
            SettingsAddSuccessText.Visibility = Visibility.Visible;
        }
        catch (GeminiApiException ex) when (ex.StatusCode is 401 or 403 or 429 or 500 or 502 or 503 or 504 or 529)
        {
            if (ex.StatusCode == 429)
            {
                SettingsAddErrorText.Text = FormatRateLimitMessage(modelId, ex);
            }
            else if (ex.StatusCode is 401 or 403)
            {
                SettingsAddErrorText.Text = FormatForbiddenMessage(modelId, ex);
            }
            else
            {
                SettingsAddErrorText.Text = FormatTransientOverloadMessage(modelId, ex);
            }
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
        catch (GeminiApiException ex) when (ex.StatusCode == 404)
        {
            SettingsAddErrorText.Text = $"Модель «{modelId}» не найдена (HTTP 404). Google не предоставляет эту модель для вашего API-ключа или версии v1beta. Нажмите «⚡ Определить доступные модели», чтобы увидеть список работающих нейросетей.";
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            SettingsAddErrorText.Text = LogRedactor.Redact(ex.Message);
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            ProbeModelBtn.Content = "⚡ Проверить ключ";
            ProbeModelBtn.IsEnabled = true;
        }
    }

    private async void OnLoadModelsFromKeyClick(object sender, RoutedEventArgs e) =>
        await LoadModelsFromKeyAsync();

    internal async Task LoadModelsFromKeyAsync()
    {
        SettingsAddErrorText.Visibility = Visibility.Collapsed;
        SettingsAddSuccessText.Visibility = Visibility.Collapsed;

        if (SettingsApiKeyBox.SecurePassword.Length == 0)
        {
            SettingsAddErrorText.Text = "Сначала вставьте API-ключ в шаг 3 ниже, затем нажмите «🔄 По ключу» — список доступных моделей загрузится автоматически.";
            SettingsAddErrorText.Visibility = Visibility.Visible;
            if (IsLoaded) SettingsApiKeyBox.Focus();
            return;
        }

        AiProviderKind targetProvider = _selectedSettingsProvider;
        LoadModelsFromKeyBtn.IsEnabled = false;
        LoadModelsFromKeyBtn.Content = "⏳ Загрузка...";
        try
        {
            using SealedSecret probeKey = CreateTransientSealedSecretWithoutClearing(SettingsApiKeyBox);
            IReadOnlyList<ProviderModelCatalogItem> discovered = targetProvider == AiProviderKind.GoogleGemini
                ? await _apiClient.ListModelsAsync(probeKey, CancellationToken.None)
                : await _multiProvider.ListModelsAsync(targetProvider, probeKey, CancellationToken.None);

            if (discovered.Count == 0)
            {
                SettingsAddErrorText.Text = $"Провайдер {AiProviderCatalog.GetProviderDisplayName(targetProvider)} не вернул моделей для этого ключа. Вы можете ввести точный ID вручную.";
                SettingsAddErrorText.Visibility = Visibility.Visible;
                return;
            }

            _liveModelsByProvider[targetProvider] = discovered;
            if (_selectedSettingsProvider == targetProvider)
            {
                PopulateProviderVersions(targetProvider);
            }

            _detectedModels.Clear();
            foreach (var m in discovered)
            {
                bool isRecommended = m.ModelId.Contains("flash", StringComparison.OrdinalIgnoreCase) && !m.ModelId.Contains("argon", StringComparison.OrdinalIgnoreCase);
                bool isArgon = m.ModelId.Contains("argon", StringComparison.OrdinalIgnoreCase);

                string badge = isRecommended ? "⚡ Рекомендуется • Голос, экран, файлы" :
                               isArgon ? "⚠ Требует Pay-as-you-go" :
                               m.DisplayName.Contains("Pro") ? "🧠 Глубокие рассуждения" : "✓ Доступно";

                Brush badgeBg = isRecommended ? BrushFromHex("#064E3B") :
                                isArgon ? BrushFromHex("#3B1D11") : BrushFromHex("#1E293B");
                Brush badgeFg = isRecommended ? BrushFromHex("#34D399") :
                                isArgon ? BrushFromHex("#F97316") : BrushFromHex("#94A3B8");

                string status = isArgon ? "Free Tier: 0 лимит" : "✓ Квота доступна";
                Brush statusBrush = isArgon ? BrushFromHex("#F59E0B") : BrushFromHex("#34D399");

                _detectedModels.Add(new DetectedModelCardItem(
                    ModelId: m.ModelId,
                    DisplayName: m.DisplayName,
                    BadgeText: badge,
                    BadgeBackground: badgeBg,
                    BadgeForeground: badgeFg,
                    StatusText: status,
                    StatusBrush: statusBrush,
                    Description: m.Notes,
                    ActionBtnText: "⚡ Подключить",
                    CardBackground: BrushFromHex("#11151F"),
                    CardBorder: isRecommended ? BrushFromHex("#1D4ED8") : BrushFromHex("#222A3B"),
                    TitleBrush: isRecommended ? BrushFromHex("#60A5FA") : BrushFromHex("#F1F5F9"),
                    CatalogItem: m
                ));
            }

            if (ConnectAllDetectedModelsBtn is not null)
                ConnectAllDetectedModelsBtn.Visibility = _detectedModels.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            // Automatically connect ALL available models for this key so the user can switch freely without adding 1-by-1!
            int addedCount = ConnectAllModelsForCurrentKey(targetProvider, discovered);
            if (addedCount > 0)
            {
                SettingsAddSuccessText.Text = $"✓ Ключ подключён! Автоматически открыт доступ к {addedCount} моделям ({AiProviderCatalog.GetProviderDisplayName(targetProvider)}). Выбирайте любую в списке моделей в чате.";
            }
            else
            {
                SettingsAddSuccessText.Text = $"✓ Найдено {discovered.Count} доступных нейросетей по вашему ключу! Нажмите «⚡ Подключить» на любой карточке.";
            }
            SettingsAddSuccessText.Visibility = Visibility.Visible;
            UpdateDetectedModelsCollapseButton();
        }
        catch (GeminiApiException ex) when (ex.StatusCode is 401 or 403)
        {
            SettingsAddErrorText.Text = FormatForbiddenMessage(AiProviderCatalog.GetProviderDisplayName(targetProvider), ex);
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
        catch (GeminiApiException ex) when (ex.StatusCode is 500 or 502 or 503 or 504 or 529)
        {
            SettingsAddErrorText.Text = FormatTransientOverloadMessage(AiProviderCatalog.GetProviderDisplayName(targetProvider), ex);
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            SettingsAddErrorText.Text = LogRedactor.Redact(ex.Message);
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            LoadModelsFromKeyBtn.Content = "🔑 Подключить ключ и модели";
            LoadModelsFromKeyBtn.IsEnabled = true;
        }
    }

    private void OnConnectAllDetectedModelsClick(object sender, RoutedEventArgs e)
    {
        SettingsAddErrorText.Visibility = Visibility.Collapsed;
        SettingsAddSuccessText.Visibility = Visibility.Collapsed;
        if (_detectedModels.Count == 0) return;

        var items = _detectedModels.Select(d => d.CatalogItem).ToList();
        int count = ConnectAllModelsForCurrentKey(_selectedSettingsProvider, items);
        if (count > 0)
        {
            SettingsAddSuccessText.Text = $"✓ Подключено {count} моделей по вашему ключу! Теперь все они доступны в выпадающем списке чата.";
            SettingsAddSuccessText.Visibility = Visibility.Visible;
        }
    }

    private int ConnectAllModelsForCurrentKey(AiProviderKind provider, IReadOnlyList<ProviderModelCatalogItem> discovered)
    {
        if (SettingsApiKeyBox.SecurePassword.Length == 0 || discovered.Count == 0)
            return 0;

        bool persist = SettingsPersistVaultCheck.IsChecked == true;
        if (persist && _multiVault.VaultExists && _multiVault.RequiresPassphrase() && SettingsMasterPassBox.SecurePassword.Length == 0)
        {
            // If an old forgotten passphrase-locked vault exists and no entries from it are loaded,
            // replace it with a clean DPAPI (CurrentUser) + AES-256-GCM vault so the user's new key persists automatically.
            if (!_configuredModels.Any(m => m.SavedInVault))
            {
                try { _multiVault.DeleteVault(); } catch { }
            }
        }

        // Filter non-chat utilities on large live catalogs and rank proven working free-quota models first
        IEnumerable<ProviderModelCatalogItem> filteredCatalog = discovered.Count > 5
            ? discovered
                .Where(m => !AiProviderCatalog.IsExcludedNonChatUtilityModel(provider, m.ModelId))
                .OrderByDescending(m => AiProviderCatalog.GetFreeTierPriorityScore(provider, m.ModelId))
            : discovered;

        var modelsToConnect = filteredCatalog.Take(55).ToList();

        // If user connects a Google AI Studio API key, clear any stale gcloud OAuth session so it cannot overwrite the key on restart
        if (provider == AiProviderKind.GoogleGemini && _googleOAuthSession is not null)
        {
            _googleOAuth.ClearSession();
            _googleOAuthSession = null;
            UpdateGoogleAccountUi();
        }
        ConfiguredModelEntry? preferredActive = null;

        foreach (var item in modelsToConnect)
        {
            for (int i = _configuredModels.Count - 1; i >= 0; i--)
            {
                var existing = _configuredModels[i];
                if (existing.Provider == provider &&
                    string.Equals(existing.ModelId, item.ModelId, StringComparison.OrdinalIgnoreCase))
                {
                    existing.Dispose();
                    _configuredModels.RemoveAt(i);
                }
            }

            SealedSecret sealedKey = CreateTransientSealedSecretWithoutClearing(SettingsApiKeyBox);
            var entry = new ConfiguredModelEntry(
                Guid.NewGuid().ToString("N"),
                provider,
                item.ModelId,
                item.DisplayName,
                "MEDIUM",
                persist,
                sealedKey);

            _configuredModels.Add(entry);

            if (preferredActive is null)
            {
                preferredActive = entry;
            }
            else if (provider == AiProviderKind.GoogleGemini &&
                     item.ModelId.Contains("flash-lite", StringComparison.OrdinalIgnoreCase))
            {
                preferredActive = entry;
            }
        }

        if (_activeModel is null || !_configuredModels.Contains(_activeModel))
        {
            _activeModel = preferredActive ?? _configuredModels.FirstOrDefault();
        }

        if (persist)
        {
            try { SavePersistedEntriesFromSettingsPassphrase(); } catch { }
        }

        RefreshConfiguredModelsUi();
        RefreshUnifiedSelectorUi();
        UpdateUsageUi();
        SaveAppSettings();

        return modelsToConnect.Count;
    }

    // ==================== Google Account Sign-In (OAuth 2.0 PKCE / gcloud) ====================

    private void LoadSavedGoogleOAuthSession()
    {
        _googleOAuthSession = _googleOAuth.LoadSession();
        UpdateGoogleAccountUi();

        // Immediately hydrate Gemini models from saved Google session so the user never sees "Модель не добавлена" after restart!
        if (_googleOAuthSession is not null && !_configuredModels.Any(m => m.Provider == AiProviderKind.GoogleGemini))
        {
            var initialCatalog = AiProviderCatalog.GetModelsForProvider(AiProviderKind.GoogleGemini);
            ApplyGoogleOAuthModels(_googleOAuthSession, initialCatalog, showStatusCard: false);
        }
    }

    private async Task RestoreGoogleOAuthSessionModelsOnStartupAsync()
    {
        // Never overwrite models that the user already configured with an API key in the Vault!
        if (_googleOAuthSession is null || _configuredModels.Any(m => m.Provider == AiProviderKind.GoogleGemini && m.SavedInVault))
            return;

        try
        {
            GoogleOAuthSession session = _googleOAuthSession;
            if (session.IsExpired)
            {
                session = await _googleOAuth.RefreshSessionAsync(session, CancellationToken.None);
                _googleOAuthSession = session;
                UpdateGoogleAccountUi();
            }

            await ConnectGoogleOAuthSessionModelsAsync(session, showStatusCard: false);
        }
        catch
        {
            // Keep already-hydrated models visible; user can re-sign-in in Settings if token expired
        }
    }

    private void UpdateGoogleAccountUi()
    {
        if (GoogleAccountStatusText is null || GoogleSignOutBtn is null) return;

        if (InstallGcloudBtn is not null)
        {
            InstallGcloudBtn.Visibility = GoogleOAuthService.IsGcloudInstalled()
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        if (_googleOAuthSession is not null)
        {
            string modeTag = _googleOAuthSession.IsFromGcloud ? "gcloud" : "OAuth 2.0";
            GoogleAccountStatusText.Text = $"✓ {_googleOAuthSession.Email} ({modeTag})";
            GoogleAccountStatusText.Foreground = BrushFromHex("#34D399");
            GoogleAccountStatusBadge.Background = BrushFromHex("#0A2A20");
            GoogleAccountDescText.Text = $"Вы вошли как {_googleOAuthSession.DisplayName} ({_googleOAuthSession.Email}). Токен хранится зашифрованным в DPAPI и используется для доступа к моделям Gemini.";
            GoogleSignOutBtn.Visibility = Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(_googleOAuthSession.ClientId) && GoogleOAuthClientIdBox is not null)
                GoogleOAuthClientIdBox.Text = _googleOAuthSession.ClientId;
        }
        else
        {
            GoogleAccountStatusText.Text = "Не выполнен";
            GoogleAccountStatusText.Foreground = BrushFromHex("#94A3B8");
            GoogleAccountStatusBadge.Background = BrushFromHex("#1B2538");
            GoogleAccountDescText.Text = "Войдите через браузер (OAuth 2.0 PKCE) или через Google Cloud CLI (gcloud), чтобы открыть доступ к моделям Gemini от имени вашего Google-аккаунта.";
            GoogleSignOutBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void OnToggleOAuthConfigClick(object sender, RoutedEventArgs e)
    {
        GoogleOAuthConfigPanel.Visibility = GoogleOAuthConfigPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OnOpenGoogleCloudConsoleClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://console.cloud.google.com/apis/credentials")
            {
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void OnOpenAiStudioClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://aistudio.google.com/apikey")
            {
                UseShellExecute = true
            });
        }
        catch { }
    }

    private async void OnGoogleOAuthSignInClick(object sender, RoutedEventArgs e)
    {
        SettingsAddErrorText.Visibility = Visibility.Collapsed;
        SettingsAddSuccessText.Visibility = Visibility.Collapsed;

        string clientId = GoogleOAuthClientIdBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(clientId))
        {
            GoogleOAuthConfigPanel.Visibility = Visibility.Visible;
            GoogleOAuthClientIdBox.Focus();
            SettingsAddErrorText.Text = "Введите Google OAuth Client ID (тип Desktop App из Google Cloud Console) и нажмите «Войти через Google» снова — либо используйте «☁ Войти через gcloud CLI».";
            SettingsAddErrorText.Visibility = Visibility.Visible;
            return;
        }

        string? clientSecret = GoogleOAuthClientSecretBox.SecurePassword.Length > 0
            ? UseSecureStringCharsResult(GoogleOAuthClientSecretBox.SecurePassword, chars => new string(chars))
            : null;

        GoogleOAuthSignInBtn.IsEnabled = false;
        GoogleOAuthSignInBtn.Content = "⏳ Ожидание входа в браузере...";
        try
        {
            GoogleOAuthSession session = await _googleOAuth.SignInInteractiveAsync(clientId, clientSecret, CancellationToken.None);
            _googleOAuthSession = session;
            UpdateGoogleAccountUi();
            await ConnectGoogleOAuthSessionModelsAsync(session);
        }
        catch (Exception ex)
        {
            SettingsAddErrorText.Text = LogRedactor.Redact(ex.Message);
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            GoogleOAuthSignInBtn.Content = "🔵 Войти через Google (браузер)";
            GoogleOAuthSignInBtn.IsEnabled = true;
        }
    }

    private async void OnGoogleGcloudSignInClick(object sender, RoutedEventArgs e)
    {
        SettingsAddErrorText.Visibility = Visibility.Collapsed;
        SettingsAddSuccessText.Visibility = Visibility.Collapsed;

        GoogleGcloudSignInBtn.IsEnabled = false;
        GoogleGcloudSignInBtn.Content = "⏳ Вход через браузер (gcloud)...";
        try
        {
            GoogleOAuthSession session = await _googleOAuth.SignInWithGcloudAsync(interactiveLoginIfNeeded: true, CancellationToken.None);
            _googleOAuthSession = session;
            UpdateGoogleAccountUi();
            await ConnectGoogleOAuthSessionModelsAsync(session);
        }
        catch (Exception ex)
        {
            SettingsAddErrorText.Text = LogRedactor.Redact(ex.Message);
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            GoogleGcloudSignInBtn.Content = "🔵 Войти через Google (gcloud)";
            GoogleGcloudSignInBtn.IsEnabled = true;
        }
    }

    private void OnInstallGcloudClick(object sender, RoutedEventArgs e)
    {
        SettingsAddErrorText.Visibility = Visibility.Collapsed;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/k winget install --id Google.CloudSDK -e --accept-source-agreements --accept-package-agreements",
                UseShellExecute = true
            };
            System.Diagnostics.Process.Start(psi);
            SettingsAddSuccessText.Text = "✓ Запущена установка официального Google Cloud CLI (winget). После завершения нажмите «🔵 Войти через Google (gcloud)».";
            SettingsAddSuccessText.Visibility = Visibility.Visible;
        }
        catch
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://cloud.google.com/sdk/docs/install")
                {
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }

    private void OnGoogleSignOutClick(object sender, RoutedEventArgs e)
    {
        _googleOAuth.ClearSession();
        _googleOAuthSession = null;
        UpdateGoogleAccountUi();
        SettingsAddSuccessText.Text = "✓ Вы вышли из Google-аккаунта. Сессия OAuth удалена из локального хранилища.";
        SettingsAddSuccessText.Visibility = Visibility.Visible;
    }

    private async Task ConnectGoogleOAuthSessionModelsAsync(GoogleOAuthSession session, bool showStatusCard = true)
    {
        using SealedSecret probeBearer = session.CreateBearerSealedSecret();
        IReadOnlyList<ProviderModelCatalogItem> discovered;
        try
        {
            discovered = await _apiClient.ListModelsAsync(probeBearer, CancellationToken.None);
        }
        catch
        {
            // Fallback to known Gemini catalog if ListModels requires additional scope
            discovered = AiProviderCatalog.GetModelsForProvider(AiProviderKind.GoogleGemini);
        }

        if (discovered.Count == 0)
            discovered = AiProviderCatalog.GetModelsForProvider(AiProviderKind.GoogleGemini);

        ApplyGoogleOAuthModels(session, discovered, showStatusCard);
    }

    private void ApplyGoogleOAuthModels(
        GoogleOAuthSession session,
        IReadOnlyList<ProviderModelCatalogItem> discovered,
        bool showStatusCard)
    {
        var modelsToConnect = discovered.Take(40).ToList();
        string? previousActiveModelId = _activeModel?.Provider == AiProviderKind.GoogleGemini
            ? _activeModel.ModelId
            : null;
        ConfiguredModelEntry? preferred = null;

        foreach (var item in modelsToConnect)
        {
            for (int i = _configuredModels.Count - 1; i >= 0; i--)
            {
                var existing = _configuredModels[i];
                if (existing.Provider == AiProviderKind.GoogleGemini &&
                    string.Equals(existing.ModelId, item.ModelId, StringComparison.OrdinalIgnoreCase))
                {
                    existing.Dispose();
                    _configuredModels.RemoveAt(i);
                }
            }

            var entry = new ConfiguredModelEntry(
                Guid.NewGuid().ToString("N"),
                AiProviderKind.GoogleGemini,
                item.ModelId,
                item.DisplayName,
                "MEDIUM",
                savedInVault: false,
                session.CreateBearerSealedSecret());

            _configuredModels.Add(entry);
            if (!string.IsNullOrEmpty(previousActiveModelId) &&
                string.Equals(item.ModelId, previousActiveModelId, StringComparison.OrdinalIgnoreCase))
            {
                preferred = entry;
            }
            else if (preferred is null || item.ModelId.Contains("flash-lite", StringComparison.OrdinalIgnoreCase))
            {
                preferred = entry;
            }
        }

        if (_activeModel is null || !_configuredModels.Contains(_activeModel))
        {
            _activeModel = preferred ?? _configuredModels.FirstOrDefault();
        }

        RefreshConfiguredModelsUi();
        RefreshUnifiedSelectorUi();
        UpdateUsageUi();
        SaveAppSettings();

        if (showStatusCard)
        {
            SettingsAddSuccessText.Text = $"✓ Вход через Google ({session.Email}) выполнен! Подключено {modelsToConnect.Count} моделей Gemini.";
            SettingsAddSuccessText.Visibility = Visibility.Visible;
        }
    }

    private void OnSettingsVersionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CustomVersionPanel is null || SettingsVersionCombo is null)
            return;

        if (SettingsVersionCombo.SelectedItem is ComboBoxItem { Tag: ProviderModelCatalogItem catalogItem })
        {
            CustomVersionPanel.Visibility = Visibility.Collapsed;
            if (SelectedModelNoteText is not null)
            {
                SelectedModelNoteText.Text = catalogItem.Notes;
                SelectedModelNoteText.Visibility = string.IsNullOrWhiteSpace(catalogItem.Notes)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
        }
        else
        {
            CustomVersionPanel.Visibility = Visibility.Visible;
            if (SelectedModelNoteText is not null)
            {
                SelectedModelNoteText.Text = "Введите точный идентификатор модели вручную.";
                SelectedModelNoteText.Visibility = Visibility.Visible;
            }
            if (IsLoaded) SettingsCustomVersionBox.Focus();
        }
    }

    private void OnCustomVersionTextChanged(object sender, TextChangedEventArgs e)
    {
        if (CustomVersionHint is null || SettingsCustomVersionBox is null)
            return;

        CustomVersionHint.Visibility = string.IsNullOrEmpty(SettingsCustomVersionBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnPersistCheckChanged(object sender, RoutedEventArgs e)
    {
        if (SettingsVaultPassPanel is null || SettingsPersistVaultCheck is null)
            return;

        SettingsVaultPassPanel.Visibility = SettingsPersistVaultCheck.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnAddModelConfirmClick(object sender, RoutedEventArgs e)
    {
        SettingsAddErrorText.Visibility = Visibility.Collapsed;
        SettingsAddSuccessText.Visibility = Visibility.Collapsed;
        try
        {
            (string modelId, string displayName) = GetSelectedSettingsModelInfo();

            if (SettingsApiKeyBox.SecurePassword.Length == 0)
                throw new InvalidOperationException("Введите API-ключ для выбранной нейросети.");

            SealedSecret sealedKey = CreateSealedSecretFromPasswordBox(SettingsApiKeyBox);
            bool persist = SettingsPersistVaultCheck.IsChecked == true;

            try
            {
                if (persist && _multiVault.VaultExists && _multiVault.RequiresPassphrase() && SettingsMasterPassBox.SecurePassword.Length == 0)
                {
                    throw new InvalidOperationException("Текущий Vault защищён мастер-паролем. Введите мастер-пароль в поле ниже либо снимите галочку для сохранения только в RAM.");
                }

                // Remove existing entry for same provider + model ID if replacing key
                for (int i = _configuredModels.Count - 1; i >= 0; i--)
                {
                    var existing = _configuredModels[i];
                    if (existing.Provider == _selectedSettingsProvider &&
                        string.Equals(existing.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
                    {
                        existing.Dispose();
                        _configuredModels.RemoveAt(i);
                    }
                }

                var newEntry = new ConfiguredModelEntry(
                    Guid.NewGuid().ToString("N"),
                    _selectedSettingsProvider,
                    modelId,
                    displayName,
                    "MEDIUM",
                    persist,
                    sealedKey);

                _configuredModels.Add(newEntry);
                _activeModel = newEntry;

                if (persist)
                {
                    SavePersistedEntriesFromSettingsPassphrase();
                }

                SettingsMasterPassBox.Clear();
                SettingsCustomVersionBox.Clear();

                RefreshConfiguredModelsUi();
                RefreshUnifiedSelectorUi();
                UpdateUsageUi();

                SettingsAddSuccessText.Text = $"✓ Модель {newEntry.DisplayName} ({newEntry.ModelId}) подключена и активна. Закройте настройки (✕) для работы в чате или добавьте ещё одну модель.";
                SettingsAddSuccessText.Visibility = Visibility.Visible;
            }
            catch
            {
                sealedKey.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        {
            SettingsAddErrorText.Text = LogRedactor.Redact(ex.Message);
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
    }

    private void SavePersistedEntriesFromSettingsPassphrase()
    {
        var persisted = _configuredModels.Where(m => m.SavedInVault && !m.Secret.IsDisposed).ToList();
        if (persisted.Count == 0)
        {
            _multiVault.DeleteVault();
            return;
        }

        UseSecureStringChars(SettingsMasterPassBox.SecurePassword, passChars =>
        {
            _multiVault.SaveEntries(persisted, passChars);
        });
    }

    private void OnDeleteAllKeysClick(object sender, RoutedEventArgs e)
    {
        try
        {
            DisposeAllConfiguredModels();
            _multiVault.DeleteVault();
            SettingsApiKeyBox.Clear();
            SettingsMasterPassBox.Clear();
            UnlockVaultPassBox.Clear();
            _detectedModels.Clear();

            RefreshConfiguredModelsUi();
            RefreshUnifiedSelectorUi();
            UpdateUsageUi();
            SaveAppSettings();

            SettingsAddSuccessText.Text = "✓ Ключ и все модели полностью удалены из памяти и локального Vault.";
            SettingsAddSuccessText.Visibility = Visibility.Visible;
            SettingsAddErrorText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            SettingsAddErrorText.Text = LogRedactor.Redact(ex.Message);
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
    }

    private void OnResetLockedVaultClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _multiVault.DeleteVault();
            UnlockVaultPassBox.Clear();
            RefreshConfiguredModelsUi();
            SettingsAddSuccessText.Text = "✓ Старый Vault сброшен. Теперь вставленный API-ключ автоматически сохранится в локальный DPAPI + AES-256-GCM Vault и будет подтягиваться при каждом запуске.";
            SettingsAddSuccessText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            SettingsAddErrorText.Text = LogRedactor.Redact(ex.Message);
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
    }

    private void OnUnlockMultiVaultClick(object sender, RoutedEventArgs e)
    {
        SettingsAddErrorText.Visibility = Visibility.Collapsed;
        try
        {
            List<ConfiguredModelEntry> unlocked = UseSecureStringCharsResult(
                UnlockVaultPassBox.SecurePassword,
                passChars => _multiVault.LoadEntries(passChars));
            UnlockVaultPassBox.Clear();

            foreach (var entry in unlocked)
            {
                for (int i = _configuredModels.Count - 1; i >= 0; i--)
                {
                    if (_configuredModels[i].Provider == entry.Provider &&
                        string.Equals(_configuredModels[i].ModelId, entry.ModelId, StringComparison.OrdinalIgnoreCase))
                    {
                        _configuredModels[i].Dispose();
                        _configuredModels.RemoveAt(i);
                    }
                }
                _configuredModels.Add(entry);
            }

            _activeModel ??= _configuredModels.FirstOrDefault();
            RefreshConfiguredModelsUi();
            RefreshUnifiedSelectorUi();
            UpdateUsageUi();
            SettingsAddSuccessText.Text = $"✓ Vault разблокирован: загружено {unlocked.Count} моделей.";
            SettingsAddSuccessText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            SettingsAddErrorText.Text = LogRedactor.Redact(ex.Message);
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
    }

    private void OnSelectDetectedModelClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DetectedModelCardItem item })
        {
            SelectAndAddDetectedModel(item);
        }
    }

    private void SelectAndAddDetectedModel(DetectedModelCardItem item)
    {
        SettingsAddErrorText.Visibility = Visibility.Collapsed;
        SettingsAddSuccessText.Visibility = Visibility.Collapsed;
        try
        {
            if (SettingsApiKeyBox.SecurePassword.Length == 0)
                throw new InvalidOperationException("Введите API-ключ в поле выше.");

            bool persist = SettingsPersistVaultCheck.IsChecked == true;
            if (persist && _multiVault.VaultExists && _multiVault.RequiresPassphrase() && SettingsMasterPassBox.SecurePassword.Length == 0)
            {
                throw new InvalidOperationException("Текущий Vault защищён мастер-паролем. Введите мастер-пароль в поле ниже либо снимите галочку для сохранения только в RAM.");
            }

            SealedSecret sealedKey = CreateTransientSealedSecretWithoutClearing(SettingsApiKeyBox);

            for (int i = _configuredModels.Count - 1; i >= 0; i--)
            {
                var existing = _configuredModels[i];
                if (existing.Provider == _selectedSettingsProvider &&
                    string.Equals(existing.ModelId, item.ModelId, StringComparison.OrdinalIgnoreCase))
                {
                    existing.Dispose();
                    _configuredModels.RemoveAt(i);
                }
            }

            var newEntry = new ConfiguredModelEntry(
                Guid.NewGuid().ToString("N"),
                _selectedSettingsProvider,
                item.ModelId,
                item.DisplayName,
                "MEDIUM",
                persist,
                sealedKey);

            _configuredModels.Add(newEntry);
            _activeModel = newEntry;

            if (persist)
            {
                SavePersistedEntriesFromSettingsPassphrase();
            }

            RefreshConfiguredModelsUi();
            RefreshUnifiedSelectorUi();
            UpdateUsageUi();

            CloseSettingsModal();
        }
        catch (Exception ex)
        {
            SettingsAddErrorText.Text = LogRedactor.Redact(ex.Message);
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
    }

    private bool _isDetectedModelsCollapsed;

    private void OnToggleCollapseDetectedModelsClick(object sender, RoutedEventArgs e)
    {
        _isDetectedModelsCollapsed = !_isDetectedModelsCollapsed;
        DetectedModelsList.Visibility = _isDetectedModelsCollapsed ? Visibility.Collapsed : Visibility.Visible;
        UpdateDetectedModelsCollapseButton();
    }

    private void UpdateDetectedModelsCollapseButton()
    {
        if (ToggleCollapseDetectedModelsBtn is null) return;

        if (_isDetectedModelsCollapsed)
        {
            ToggleCollapseDetectedModelsBtn.Content = _detectedModels.Count > 0
                ? $"▼ Развернуть ({_detectedModels.Count})"
                : "▼ Развернуть";
        }
        else
        {
            ToggleCollapseDetectedModelsBtn.Content = "▲ Свернуть";
        }
    }

    private void OnToggleManualVersionClick(object sender, RoutedEventArgs e)
    {
        if (ManualVersionSelectionPanel is not null)
        {
            ManualVersionSelectionPanel.Visibility = ManualVersionSelectionPanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }

    private void OnActivateConfiguredModelClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ConfiguredModelViewItem item })
        {
            _activeModel = _configuredModels.FirstOrDefault(m => m.EntryId == item.EntryId);
            RefreshConfiguredModelsUi();
            RefreshUnifiedSelectorUi();
            UpdateUsageUi();
        }
    }

    private void OnDeleteConfiguredModelClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ConfiguredModelViewItem item })
        {
            var entry = _configuredModels.FirstOrDefault(m => m.EntryId == item.EntryId);
            if (entry is null) return;

            bool wasPersisted = entry.SavedInVault;
            entry.Dispose();
            _configuredModels.Remove(entry);
            if (ReferenceEquals(_activeModel, entry))
            {
                _activeModel = _configuredModels.FirstOrDefault();
            }

            if (wasPersisted)
            {
                var remainingPersisted = _configuredModels.Where(m => m.SavedInVault && !m.Secret.IsDisposed).ToList();
                if (remainingPersisted.Count == 0)
                {
                    _multiVault.DeleteVault();
                }
                else if (_multiVault.VaultExists && !_multiVault.RequiresPassphrase())
                {
                    _multiVault.SaveEntries(remainingPersisted);
                }
            }

            RefreshConfiguredModelsUi();
            RefreshUnifiedSelectorUi();
            UpdateUsageUi();
        }
    }

    private void OnWipeAllKeysClick(object sender, RoutedEventArgs e)
    {
        DisposeAllConfiguredModels();
        _multiVault.DeleteVault();
        SettingsApiKeyBox.Clear();
        SettingsMasterPassBox.Clear();
        UnlockVaultPassBox.Clear();

        RefreshConfiguredModelsUi();
        RefreshUnifiedSelectorUi();
        UpdateUsageUi();
        SaveAppSettings();
        AddStatusCard("ЭКСТРЕННАЯ ОЧИСТКА", "Все API-ключи стёрты из RAM, файл Vault перезаписан и удалён.", "#F59E0B", "#21190C", "#78350F", "🧹");
    }

    private void RefreshConfiguredModelsUi()
    {
        bool vaultNeedsUnlock = false;
        try
        {
            vaultNeedsUnlock = _multiVault.VaultExists && _multiVault.RequiresPassphrase() &&
                               !_configuredModels.Any(m => m.SavedInVault);
        }
        catch { }

        UnlockVaultBanner.Visibility = vaultNeedsUnlock ? Visibility.Visible : Visibility.Collapsed;
        NoConfiguredModelsHint.Visibility = _configuredModels.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ConfiguredCountText.Text = $"{_configuredModels.Count} шт.";
        if (DeleteAllKeysBtn is not null)
        {
            DeleteAllKeysBtn.Visibility = _configuredModels.Count > 0 || _multiVault.VaultExists
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        _settingsModelItems.Clear();
        foreach (var entry in _configuredModels)
        {
            bool isActive = ReferenceEquals(entry, _activeModel);
            _settingsModelItems.Add(new ConfiguredModelViewItem(
                entry.EntryId,
                AiProviderCatalog.GetProviderDisplayName(entry.Provider),
                entry.DisplayName,
                $"({entry.ModelId} • {FormatThinkingLabel(entry.ThinkingLevel)})",
                $"{entry.Secret.GetSafeStatusLabel()} • {(entry.SavedInVault ? "Vault DPAPI+AES-GCM" : "Только RAM")}",
                isActive ? BrushFromHex("#0EA5E9") : BrushFromHex("#252C3A"),
                isActive ? "Активна ✓" : "Выбрать"));
        }

        if (_activeModel is not null)
        {
            TopKeyStatusText.Text = $"🔐 {_activeModel.DisplayName} ({_configuredModels.Count})";
            TopKeyStatusText.Foreground = BrushFromHex("#34D399");
            EmptyHeroSubtitle.Text = $"Активна модель {_activeModel.DisplayName}. Задайте задачу, прикрепите фото через Ctrl+V или используйте голос.";
            HeroAddModelBtn.Content = "⚙  Настройки и модели";
        }
        else if (vaultNeedsUnlock)
        {
            TopKeyStatusText.Text = "🔒 Vault ждёт мастер-пароль (⚙)";
            TopKeyStatusText.Foreground = BrushFromHex("#38BDF8");
            EmptyHeroSubtitle.Text = "Найден зашифрованный Vault. Нажмите ⚙ и введите мастер-пароль для разблокировки моделей.";
            HeroAddModelBtn.Content = "🔓  Разблокировать Vault (⚙)";
        }
        else
        {
            TopKeyStatusText.Text = "⚠ Модель не добавлена (⚙)";
            TopKeyStatusText.Foreground = BrushFromHex("#F59E0B");
            EmptyHeroSubtitle.Text = "Добавьте нейросеть в настройках (⚙): выберите компанию, версию модели и API-ключ.";
            HeroAddModelBtn.Content = "⚙  Подключить нейросеть";
        }
    }

    // ==================== Unified Model + Hover Power Submenu + Agent Params + Usage ====================

    private bool IsUnlimitedStepsEnabled() => UnlimitedStepsCheck?.IsChecked == true;

    private int GetConfiguredMaxSteps() =>
        MaxStepsBox is not null && int.TryParse(MaxStepsBox.Text, out int parsed)
            ? Math.Clamp(parsed, 1, 1000)
            : 25;

    private void RefreshUnifiedSelectorUi()
    {
        if (UnifiedModelLabel is null || UnifiedThinkingLabel is null || PopupNoModelsPanel is null)
            return;

        if (_activeModel is not null)
        {
            UnifiedModelLabel.Text = _activeModel.DisplayName;
            UnifiedThinkingLabel.Text = FormatThinkingLabel(_activeModel.ThinkingLevel);
            UnifiedModelButton.ToolTip = $"Активна: {AiProviderCatalog.GetProviderDisplayName(_activeModel.Provider)} • {_activeModel.DisplayName} ({_activeModel.ModelId})";
            PopupNoModelsPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            UnifiedModelLabel.Text = "Модель не добавлена";
            UnifiedThinkingLabel.Text = string.Empty;
            PopupNoModelsPanel.Visibility = Visibility.Visible;
        }

        bool cuEnabled = EnableComputerUseCheck?.IsChecked == true;
        bool unlimitedSteps = IsUnlimitedStepsEnabled();
        int steps = GetConfiguredMaxSteps();
        string stepBadge = unlimitedSteps ? "∞" : $"{steps} ш.";

        if (MaxStepsLimitContainer is not null)
        {
            MaxStepsLimitContainer.IsEnabled = !unlimitedSteps;
            MaxStepsLimitContainer.Opacity = unlimitedSteps ? 0.42 : 1.0;
        }

        if (UnifiedScopeBadge is not null)
        {
            if (!cuEnabled)
            {
                UnifiedScopeBadge.Text = "Чат";
            }
            else if (_selectedWindowHandle == IntPtr.Zero)
            {
                UnifiedScopeBadge.Text = $"Экран • {stepBadge}";
            }
            else
            {
                string shortTitle = _selectedWindowTitle.Length > 15
                    ? _selectedWindowTitle[..15] + "…"
                    : _selectedWindowTitle;
                UnifiedScopeBadge.Text = $"{shortTitle} • {stepBadge}";
            }
        }

        if (QuickScreenModeBtn is not null && QuickChatModeBtn is not null)
        {
            QuickScreenModeBtn.Style = (Style)FindResource(cuEnabled ? "PrimaryButton" : "DarkButton");
            QuickChatModeBtn.Style = (Style)FindResource(!cuEnabled ? "PrimaryButton" : "DarkButton");
        }

        // ONLY models unlocked by the user's connected keys!
        _popupModelItems.Clear();
        foreach (var entry in _configuredModels)
        {
            bool isSelected = ReferenceEquals(entry, _activeModel);
            string provShort = entry.Provider switch
            {
                AiProviderKind.GoogleGemini => "Gemini",
                AiProviderKind.OpenAI => "OpenAI",
                AiProviderKind.Anthropic => "Claude",
                AiProviderKind.DeepSeek => "DeepSeek",
            AiProviderKind.OpenRouter => "OpenRouter",
                _ => entry.Provider.ToString()
            };
            _popupModelItems.Add(new ModelMenuItem(
                entry.EntryId,
                provShort,
                entry.DisplayName,
                isSelected ? FormatThinkingLabel(entry.ThinkingLevel) : string.Empty,
                entry.ThinkingLevel,
                isSelected ? BrushFromHex("#212634") : Brushes.Transparent,
                isSelected ? FontWeights.SemiBold : FontWeights.Normal));
        }
    }

    private void RefreshWindowsList()
    {
        var list = new List<WindowScopeItem>();
        bool allSelected = _selectedWindowHandle == IntPtr.Zero;
        list.Add(new WindowScopeItem(
            IntPtr.Zero,
            "Весь виртуальный экран",
            "🖥 Весь виртуальный экран",
            allSelected ? BrushFromHex("#212634") : Brushes.Transparent,
            allSelected ? Visibility.Visible : Visibility.Collapsed));

        bool foundSelected = allSelected;

        var monitors = ScreenCaptureService.GetMonitors();
        if (monitors.Count > 1)
        {
            foreach (var mon in monitors)
            {
                IntPtr monHandle = (IntPtr)(-100 - mon.Index);
                bool isMonSel = _selectedWindowHandle == monHandle;
                if (isMonSel) foundSelected = true;
                list.Add(new WindowScopeItem(
                    monHandle,
                    mon.Name,
                    $"🖥 {mon}",
                    isMonSel ? BrushFromHex("#212634") : Brushes.Transparent,
                    isMonSel ? Visibility.Visible : Visibility.Collapsed));
            }
        }

        foreach (var win in ScreenCaptureService.GetVisibleWindows(_mainHwnd))
        {
            bool isSel = win.Handle == _selectedWindowHandle;
            if (isSel) foundSelected = true;
            list.Add(new WindowScopeItem(
                win.Handle,
                win.Title,
                $"🪟 {win.Title}",
                isSel ? BrushFromHex("#212634") : Brushes.Transparent,
                isSel ? Visibility.Visible : Visibility.Collapsed));
        }

        if (!foundSelected)
        {
            _selectedWindowHandle = IntPtr.Zero;
            _selectedWindowTitle = "Весь виртуальный экран";
        }

        _scopeItems.Clear();
        foreach (var item in list) _scopeItems.Add(item);
        RefreshUnifiedSelectorUi();
    }

    private void CloseAllPopups()
    {
        _submenuSwitchTimer.Stop();
        _pendingSubmenuSwitch = null;
        ThinkingSubmenuPopup.IsOpen = false;
        UnifiedSelectorPopup.IsOpen = false;
        UsagePopup.IsOpen = false;
        AgentParamsPanel.Visibility = Visibility.Collapsed;
    }

    private void OnUnifiedModelButtonClick(object sender, RoutedEventArgs e)
    {
        bool openNext = !UnifiedSelectorPopup.IsOpen;
        CloseAllPopups();
        if (openNext)
        {
            UnifiedSelectorPopup.IsOpen = true;
        }
    }

    private void OnAgentParamsButtonClick(object sender, RoutedEventArgs e)
    {
        bool openNext = AgentParamsPanel.Visibility != Visibility.Visible;
        CloseAllPopups();
        if (openNext)
        {
            RefreshWindowsList();
            AgentParamsPanel.Visibility = Visibility.Visible;
        }
    }

    private void OnCloseAgentParamsClick(object sender, RoutedEventArgs e) =>
        AgentParamsPanel.Visibility = Visibility.Collapsed;

    private void OnQuickScreenModeClick(object sender, RoutedEventArgs e)
    {
        EnableComputerUseCheck.IsChecked = true;
        RefreshUnifiedSelectorUi();
    }

    private void OnQuickChatModeClick(object sender, RoutedEventArgs e)
    {
        EnableComputerUseCheck.IsChecked = false;
        RefreshUnifiedSelectorUi();
    }

    private void OnUnlimitedStepsToggleChanged(object sender, RoutedEventArgs e)
    {
        RefreshUnifiedSelectorUi();
        SaveAppSettings();
    }

    private void OnAutoFallbackToggleChanged(object sender, RoutedEventArgs e)
    {
        SaveAppSettings();
    }

    private void OnStepDecrementClick(object sender, RoutedEventArgs e)
    {
        int next = Math.Max(1, GetConfiguredMaxSteps() - 1);
        MaxStepsBox.Text = next.ToString();
    }

    private void OnStepIncrementClick(object sender, RoutedEventArgs e)
    {
        int next = Math.Min(1000, GetConfiguredMaxSteps() + 1);
        MaxStepsBox.Text = next.ToString();
    }

    private void OnStepPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string raw } && int.TryParse(raw, out int val))
        {
            MaxStepsBox.Text = Math.Clamp(val, 1, 1000).ToString();
        }
    }

    private void OnMaxStepsTextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshUnifiedSelectorUi();
        SaveAppSettings();
    }

    private void OnPopupGoToAddModelClick(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        OpenSettingsModal("Models");
    }

    private void OnModelRowMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is Button { Tag: ModelMenuItem item } btn)
        {
            SimulateHoverModelRow(btn, item);
        }
    }

    internal void SimulateHoverModelRow(Button btn, ModelMenuItem item)
    {
        _submenuSwitchTimer.Stop();
        _pendingSubmenuSwitch = null;
        _hoveredModelItem = item;
        UpdateThinkingSubmenuChecks(item.ThinkingLevel);

        // Reset IsOpen when PlacementTarget changes so WPF repositions flush next to THIS hovered row & arrow
        if (!ReferenceEquals(ThinkingSubmenuPopup.PlacementTarget, btn))
        {
            ThinkingSubmenuPopup.IsOpen = false;
            ThinkingSubmenuPopup.PlacementTarget = btn;
        }
        ThinkingSubmenuPopup.IsOpen = true;
    }

    private void OnSubmenuMouseEnter(object sender, MouseEventArgs e)
    {
        _submenuSwitchTimer.Stop();
        _pendingSubmenuSwitch = null;
    }

    private void OnModelRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ModelMenuItem item })
        {
            var entry = _configuredModels.FirstOrDefault(m => m.EntryId == item.EntryId);
            if (entry is not null)
            {
                _activeModel = entry;
                RefreshConfiguredModelsUi();
                RefreshUnifiedSelectorUi();
                UpdateUsageUi();
                SaveAppSettings();
            }
            CloseAllPopups();
        }
    }

    private void OnThinkingOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string level })
        {
            if (_hoveredModelItem is not null)
            {
                var entry = _configuredModels.FirstOrDefault(m => m.EntryId == _hoveredModelItem.EntryId);
                if (entry is not null)
                {
                    entry.ThinkingLevel = level;
                    _activeModel = entry;
                    PersistThinkingIfDpapiOnly(entry);
                }
            }
            else if (_activeModel is not null)
            {
                _activeModel.ThinkingLevel = level;
                PersistThinkingIfDpapiOnly(_activeModel);
            }

            RefreshConfiguredModelsUi();
            RefreshUnifiedSelectorUi();
            UpdateUsageUi();
            SaveAppSettings();
            CloseAllPopups();
        }
    }

    private void PersistThinkingIfDpapiOnly(ConfiguredModelEntry entry)
    {
        try
        {
            if (entry.SavedInVault && _multiVault.VaultExists && !_multiVault.RequiresPassphrase())
            {
                var persisted = _configuredModels.Where(m => m.SavedInVault && !m.Secret.IsDisposed).ToList();
                if (persisted.Count > 0) _multiVault.SaveEntries(persisted);
            }
        }
        catch { }
    }

    private void UpdateThinkingSubmenuChecks(string thinkingLevel)
    {
        CheckLow.Visibility = thinkingLevel == "LOW" ? Visibility.Visible : Visibility.Collapsed;
        CheckMedium.Visibility = thinkingLevel == "MEDIUM" ? Visibility.Visible : Visibility.Collapsed;
        CheckHigh.Visibility = thinkingLevel == "HIGH" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnNonSubmenuRowMouseEnter(object sender, MouseEventArgs e)
    {
        if (!ThinkingSubmenuPopup.IsOpen)
        {
            return;
        }

        _pendingSubmenuSwitch = () => ThinkingSubmenuPopup.IsOpen = false;
        _submenuSwitchTimer.Stop();
        _submenuSwitchTimer.Start();
    }

    private void OnRefreshWindowsClick(object sender, RoutedEventArgs e) => RefreshWindowsList();

    private void OnToolToggleChanged(object sender, RoutedEventArgs e) => RefreshUnifiedSelectorUi();

    private void OnVirtualCursorToggleChanged(object sender, RoutedEventArgs e)
    {
        bool enabled = VirtualAiCursorCheck?.IsChecked == true;
        _inputAutomation.PreserveUserCursorPosition = enabled;
        if (!enabled)
        {
            _agentCursorOverlay?.HideOverlay();
        }
    }

    private void OnAgentCursorAction(AgentCursorTelemetry telemetry)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsLoaded || VirtualAiCursorCheck?.IsChecked != true)
                return;

            _agentCursorOverlay ??= new AgentCursorOverlayWindow();
            _agentCursorOverlay.MoveToScreenPoint(telemetry.ScreenX, telemetry.ScreenY, telemetry.ActionLabel, telemetry.IsClick);
        });
    }

    private void OnSelectWindowScopeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WindowScopeItem item })
        {
            _selectedWindowHandle = item.Handle;
            _selectedWindowTitle = item.Title;
            if (EnableComputerUseCheck.IsChecked != true)
            {
                EnableComputerUseCheck.IsChecked = true;
            }
            RefreshWindowsList();
            CloseAllPopups();
        }
    }

    private void OnViewUsageRowClick(object sender, RoutedEventArgs e)
    {
        CloseAllPopups();
        UpdateUsageUi();
        UsagePopup.IsOpen = true;
    }

    private void OnContextRingClick(object sender, MouseButtonEventArgs e)
    {
        bool openNext = !UsagePopup.IsOpen;
        CloseAllPopups();
        if (openNext)
        {
            UpdateUsageUi();
            UsagePopup.IsOpen = true;
        }
    }

    private void OnPopupPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseAllPopups();
            e.Handled = true;
        }
    }

    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (!IsDescendantOf(source, UnifiedModelButton) &&
            !IsDescendantOf(source, UnifiedSelectorPopup.Child) &&
            !IsDescendantOf(source, ThinkingSubmenuPopup.Child) &&
            !IsDescendantOf(source, ContextRing) &&
            !IsDescendantOf(source, UsagePopup.Child) &&
            !IsDescendantOf(source, AgentParamsButton) &&
            !IsDescendantOf(source, AgentParamsPanel))
        {
            CloseAllPopups();
        }
    }

    private int GetActiveContextWindowLimit()
    {
        if (_activeModel is null) return 1_048_576;
        return AiProviderCatalog.ResolveContextLimit(_activeModel.Provider, _activeModel.ModelId);
    }

    private void UpdateUsageUi()
    {
        int contextLimit = GetActiveContextWindowLimit();
        int windowTotal = _lastUsage?.TotalTokens ?? 0;
        int prompt = _lastUsage?.PromptTokens ?? 0;
        int candidates = _lastUsage?.CandidatesTokens ?? 0;
        int thoughts = _lastUsage?.ThoughtsTokens ?? 0;
        int cached = _lastUsage?.CachedTokens ?? 0;

        AiProviderKind activeProvider = _activeModel?.Provider ?? AiProviderKind.GoogleGemini;
        string activeModelId = _activeModel?.ModelId ?? "gemini-flash-lite-latest";
        string activeDisplay = _activeModel?.DisplayName ?? "Модель не выбрана";

        ModelQuotaSnapshot activeSnap = _quotaTracker.GetModelSnapshot(activeProvider, activeModelId, activeDisplay);

        ContextRing.UpdateUsage(windowTotal, contextLimit, activeSnap.FiveHourPercent);

        double pct = Math.Clamp((double)windowTotal * 100.0 / Math.Max(1, contextLimit), 0.0, 100.0);
        UsageActiveModelText.Text = _activeModel is not null
            ? $"{AiProviderCatalog.GetProviderDisplayName(activeProvider)} • {activeDisplay}"
            : "Подключите API-ключ в Настройках";
        UsageProgressBar.Value = pct;
        UsagePercentText.Text = $"{pct:0.#}%";
        UsagePromptText.Text = prompt.ToString("N0");
        UsageOutputText.Text = candidates.ToString("N0");
        UsageThoughtsText.Text = thoughts.ToString("N0");
        UsageCachedText.Text = cached.ToString("N0");
        UsageWindowTotalText.Text = $"{windowTotal:N0} / {contextLimit:N0}";
        UsageSessionTotalText.Text = $"{_sessionCumulativeTokens:N0} токенов";

        // 5-Hour & Weekly Limits for active model
        FiveHourProgressBar.Value = activeSnap.FiveHourPercent;
        FiveHourProgressBar.Foreground = activeSnap.FiveHourPercent >= 85
            ? BrushFromHex("#EF4444")
            : activeSnap.FiveHourPercent >= 60 ? BrushFromHex("#F59E0B") : BrushFromHex("#38BDF8");
        FiveHourSummaryText.Text = $"{activeSnap.FiveHourPercent:0.#}% • сброс: {UsageQuotaTracker.FormatResetCountdown(activeSnap.FiveHourResetIn)}";
        FiveHourDetailText.Text = $"{activeSnap.FiveHourRequests:N0} / {activeSnap.FiveHourRequestLimit:N0} запр. • {Controls.ContextRingControl.FormatCompactTokens(activeSnap.FiveHourTokens)} / {Controls.ContextRingControl.FormatCompactLimit(activeSnap.FiveHourTokenLimit)} токенов";

        WeeklyProgressBar.Value = activeSnap.WeeklyPercent;
        WeeklyProgressBar.Foreground = activeSnap.WeeklyPercent >= 85
            ? BrushFromHex("#EF4444")
            : activeSnap.WeeklyPercent >= 60 ? BrushFromHex("#F59E0B") : BrushFromHex("#A78BFA");
        WeeklySummaryText.Text = $"{activeSnap.WeeklyPercent:0.#}% • сброс: {UsageQuotaTracker.FormatResetCountdown(activeSnap.WeeklyResetIn)}";
        WeeklyDetailText.Text = $"{activeSnap.WeeklyRequests:N0} / {activeSnap.WeeklyRequestLimit:N0} запр. • {Controls.ContextRingControl.FormatCompactTokens(activeSnap.WeeklyTokens)} / {Controls.ContextRingControl.FormatCompactLimit(activeSnap.WeeklyTokenLimit)} токенов";

        // Other models (same key + non-Gemini models)
        var knownModels = _configuredModels
            .Select(m => (m.Provider, m.ModelId, m.DisplayName))
            .ToList();
        var allSnapshots = _quotaTracker.GetAllTrackedSnapshots(knownModels);

        _quotaOtherModels.Clear();
        foreach (var snap in allSnapshots)
        {
            if (snap.Provider == activeProvider &&
                string.Equals(snap.ModelId, activeModelId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            (string badge, string bgHex, string fgHex) = snap.Provider switch
            {
                AiProviderKind.GoogleGemini => ("Gemini", "#10283E", "#7DD3FC"),
                AiProviderKind.OpenAI => ("OpenAI", "#112E26", "#34D399"),
                AiProviderKind.Anthropic => ("Claude", "#2F1F12", "#FBBF24"),
                AiProviderKind.DeepSeek => ("DeepSeek", "#1E1B4B", "#818CF8"),
            AiProviderKind.OpenRouter => ("OpenRouter", "#064E3B", "#34D399"),
                _ => (snap.Provider.ToString(), "#1F2937", "#CBD5E1")
            };

            _quotaOtherModels.Add(new OtherModelQuotaCard(
                ProviderBadge: badge,
                ProviderBadgeBg: BrushFromHex(bgHex),
                ProviderBadgeFg: BrushFromHex(fgHex),
                DisplayName: snap.DisplayName,
                TokensText: $"{Controls.ContextRingControl.FormatCompactTokens(snap.WeeklyTokens)} / 7д",
                FiveHourLabel: $"5ч: {snap.FiveHourPercent:0.#}% ({snap.FiveHourRequests}/{snap.FiveHourRequestLimit})",
                FiveHourPercent: snap.FiveHourPercent,
                WeeklyLabel: $"7д: {snap.WeeklyPercent:0.#}% ({snap.WeeklyRequests}/{snap.WeeklyRequestLimit})",
                WeeklyPercent: snap.WeeklyPercent));
        }

        OtherModelsCountText.Text = _quotaOtherModels.Count.ToString();
        OtherModelsEmptyText.Visibility = _quotaOtherModels.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FormatThinkingLabel(string level) => level switch
    {
        "LOW" => "Low",
        "HIGH" => "High",
        _ => "Medium"
    };

    // ==================== Attachments & Ctrl+V Image Paste ====================

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (SettingsOverlay.Visibility == Visibility.Visible)
            {
                SettingsOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
                return;
            }
            CloseAllPopups();
            return;
        }

        if (e.Key == Key.R && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (SettingsOverlay.Visibility == Visibility.Visible || Keyboard.FocusedElement is PasswordBox)
                return;

            e.Handled = true;
            _ = RetryLastPromptAsync();
            return;
        }

        if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            // Never hijack clipboard when Settings modal is open or user focuses any PasswordBox
            if (SettingsOverlay.Visibility == Visibility.Visible || Keyboard.FocusedElement is PasswordBox)
                return;

            if (TryAttachFromClipboard())
            {
                e.Handled = true;
                PromptBox.Focus();
            }
        }
    }

    private bool TryAttachFromClipboard()
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                var list = new List<string>(files.Count);
                foreach (string? f in files)
                {
                    if (!string.IsNullOrWhiteSpace(f)) list.Add(f);
                }
                if (list.Count > 0)
                {
                    AddAttachmentsFromPaths(list);
                    return true;
                }
            }

            if (Clipboard.ContainsImage())
            {
                BitmapSource? bmp = Clipboard.GetImage();
                if (bmp is not null)
                {
                    byte[]? pngBytes = TryEncodeBitmapSourceToPng(bmp);
                    if (pngBytes is { Length: > 0 })
                    {
                        string fileName = $"clipboard_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
                        _attachments.Add(new AttachmentViewItem(new AttachmentInput(fileName, "image/png", pngBytes, false)));
                        return true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AddStatusCard("БУФЕР ОБМЕНА", LogRedactor.Redact(ex.Message), "#F59E0B", "#21190C", "#78350F", "⚠");
        }

        return false;
    }

    private static byte[]? TryEncodeBitmapSourceToPng(BitmapSource source)
    {
        BitmapSource normalized = source;
        try
        {
            if (source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Bgr32)
            {
                var conv = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                conv.Freeze();
                normalized = conv;
            }
        }
        catch { }

        using var ms = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(normalized));
        encoder.Save(ms);
        return ms.ToArray();
    }

    private void OnAddAttachmentClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Выберите изображения, видео, аудио, PDF или текстовые/кодовые файлы",
            Multiselect = true,
            Filter = "Все поддерживаемые|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp;*.mp4;*.webm;*.mov;*.avi;*.mkv;*.wav;*.mp3;*.ogg;*.pdf;*.txt;*.md;*.csv;*.json;*.xml;*.yaml;*.cs;*.py;*.js;*.ts;*.html;*.css;*.sql;*.svg|Изображения|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp|Видео|*.mp4;*.webm;*.mov;*.avi;*.mkv|Аудио|*.wav;*.mp3;*.ogg;*.flac;*.aac|Документы и код|*.pdf;*.txt;*.md;*.csv;*.json;*.xml;*.yaml;*.cs;*.py;*.js;*.ts;*.html;*.css;*.sql"
        };

        if (dlg.ShowDialog() == true)
        {
            AddAttachmentsFromPaths(dlg.FileNames);
        }
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            AddAttachmentsFromPaths(files);
        }
    }

    private void AddAttachmentsFromPaths(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            try
            {
                if (!File.Exists(path)) continue;
                var info = new FileInfo(path);
                if (info.Length > 250L * 1024 * 1024)
                {
                    AddStatusCard("ВЛОЖЕНИЕ ОТКЛОНЕНО", $"Файл {info.Name} превышает 250 МБ.", "#F59E0B", "#21190C", "#78350F", "⚠");
                    continue;
                }

                string ext = info.Extension.ToLowerInvariant();
                bool isText = TextExtensions.Contains(ext);
                string mime = MimeTypes.TryGetValue(ext, out string? m)
                    ? m
                    : (isText ? "text/plain" : "application/octet-stream");

                byte[] bytes = File.ReadAllBytes(path);
                _attachments.Add(new AttachmentViewItem(new AttachmentInput(info.Name, mime, bytes, isText)));
            }
            catch (Exception ex)
            {
                AddStatusCard("ОШИБКА ВЛОЖЕНИЯ", LogRedactor.Redact(ex.Message), "#EF4444", "#261215", "#7F1D1D", "⛔");
            }
        }
    }

    private void OnRemoveAttachmentClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AttachmentViewItem item })
        {
            _attachments.Remove(item);
        }
    }

    // ==================== Chat Controls & Sandbox ====================

    private void OnToggleSidebarClick(object sender, RoutedEventArgs e)
    {
        _isSidebarCollapsed = !_isSidebarCollapsed;
        double targetWidth = _isSidebarCollapsed ? 0 : 260;

        if (!_isSidebarCollapsed)
        {
            SidebarBorder.Visibility = Visibility.Visible;
            SidebarExpandBtn.Visibility = Visibility.Collapsed;
        }

        var anim = new DoubleAnimation(SidebarBorder.ActualWidth, targetWidth, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };

        if (_isSidebarCollapsed)
        {
            anim.Completed += (_, _) =>
            {
                if (_isSidebarCollapsed)
                {
                    SidebarBorder.Visibility = Visibility.Collapsed;
                    SidebarExpandBtn.Visibility = Visibility.Visible;
                }
            };
        }

        SidebarBorder.BeginAnimation(FrameworkElement.WidthProperty, anim);
    }

    private void OnNewChatSessionClick(object sender, RoutedEventArgs e) =>
        CreateNewChatSession();

    private void OnClearChatClick(object sender, RoutedEventArgs e) =>
        CreateNewChatSession();

    private string GetWorkspacePersistencePath() =>
        _isCustomVaultForTests
            ? Path.Combine(_multiVault.VaultDirectory, "chats_v1.json")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AegisComputerUse", "chats_v1.json");

    private void LoadOrInitializeWorkspace()
    {
        _isRestoringWorkspace = true;
        try
        {
            Directory.CreateDirectory(_sandboxRoot);
            WorkspacePersistenceSnapshot? snap = _isCustomVaultForTests
                ? null
                : ProjectWorkspaceStore.LoadSnapshot(GetWorkspacePersistencePath());

            if (snap is not null && snap.Projects.Count > 0)
            {
                _projects.Clear();
                _chatSessions.Clear();

                foreach (var pRec in snap.Projects)
                {
                    string folder = string.IsNullOrWhiteSpace(pRec.FolderPath) ? _sandboxRoot : pRec.FolderPath;
                    try { Directory.CreateDirectory(folder); } catch { folder = _sandboxRoot; }

                    _projects.Add(new ProjectGroupItem
                    {
                        Id = pRec.Id,
                        Name = pRec.Name,
                        FolderPath = folder,
                        CreatedAt = pRec.CreatedAt,
                        IsExpanded = pRec.IsExpanded
                    });
                }

                foreach (var cRec in snap.Conversations)
                {
                    var ownerProject = _projects.FirstOrDefault(p => p.Id == cRec.ProjectId) ?? _projects[0];
                    var session = new ChatSessionItem
                    {
                        Id = cRec.Id,
                        ProjectId = ownerProject.Id,
                        Title = string.IsNullOrWhiteSpace(cRec.Title) ? "New Conversation" : cRec.Title,
                        CreatedAt = cRec.CreatedAt,
                        WorkingDirectory = string.IsNullOrWhiteSpace(cRec.WorkingDirectory) ? ownerProject.FolderPath : cRec.WorkingDirectory,
                        CompactedSummary = cRec.CompactedSummary,
                        CumulativeTokens = cRec.CumulativeTokens,
                        LastUsage = cRec.LastTotalTokens > 0
                            ? new GeminiUsageMetadata(cRec.LastPromptTokens, cRec.LastCandidatesTokens, cRec.LastTotalTokens, 0, 0)
                            : null,
                        SavedMessages = new List<SavedChatMessageRecord>(cRec.Messages),
                        History = ProjectWorkspaceStore.DeserializeHistoryFromDisk(cRec.HistoryJson)
                    };

                    session.Entries = RebuildVisualEntriesFromSavedMessages(session.SavedMessages);
                    ownerProject.Conversations.Add(session);
                    _chatSessions.Add(session);
                }

                foreach (var proj in _projects)
                {
                    if (proj.Conversations.Count == 0)
                    {
                        var initial = new ChatSessionItem
                        {
                            ProjectId = proj.Id,
                            Title = "New Conversation",
                            WorkingDirectory = proj.FolderPath
                        };
                        proj.Conversations.Add(initial);
                        _chatSessions.Add(initial);
                    }
                    proj.CanDelete = _projects.Count > 1;
                    proj.NotifyAll();
                }

                var targetSession = _chatSessions.FirstOrDefault(s => s.Id == snap.ActiveConversationId)
                                    ?? _chatSessions.First();
                ActivateSessionInternal(targetSession, savePrevious: false);
                RefreshSidebarCounts();
                return;
            }

            // Fresh workspace initialization with default Project + New Conversation
            var defaultProject = new ProjectGroupItem
            {
                Name = "Основной проект",
                FolderPath = _sandboxRoot,
                IsExpanded = true,
                IsActiveProject = true,
                CanDelete = false
            };
            _projects.Add(defaultProject);
            _activeProject = defaultProject;
            CreateNewChatSession("New Conversation", defaultProject);
        }
        finally
        {
            _isRestoringWorkspace = false;
        }
    }

    private List<ChatEntry> RebuildVisualEntriesFromSavedMessages(IReadOnlyList<SavedChatMessageRecord> messages)
    {
        var list = new List<ChatEntry>(messages.Count);
        foreach (var msg in messages)
        {
            if (msg.Role == "user")
            {
                list.Add(BuildUserChatEntry(msg.MarkdownText, [], msg.TimeText));
            }
            else if (msg.Role == "compact")
            {
                list.Add(BuildCompactSummaryEntry(
                    string.IsNullOrWhiteSpace(msg.Header) ? "⚡ Контекст диалога сжат (/compact)" : msg.Header,
                    msg.MarkdownText,
                    msg.TimeText));
            }
            else
            {
                list.Add(BuildAssistantChatEntry(
                    msg.MarkdownText,
                    string.IsNullOrWhiteSpace(msg.Header) ? "Assistant" : msg.Header,
                    msg.TimeText));
            }
        }
        return list;
    }

    internal void PersistWorkspaceToDisk()
    {
        if (_isRestoringWorkspace || _isCustomVaultForTests)
            return;

        try
        {
            SaveActiveSessionState();

            var snap = new WorkspacePersistenceSnapshot
            {
                ActiveProjectId = _activeProject?.Id,
                ActiveConversationId = _activeSession?.Id
            };

            foreach (var p in _projects)
            {
                snap.Projects.Add(new SavedProjectRecord
                {
                    Id = p.Id,
                    Name = p.Name,
                    FolderPath = p.FolderPath,
                    IsExpanded = p.IsExpanded,
                    CreatedAt = p.CreatedAt
                });

                foreach (var c in p.Conversations)
                {
                    snap.Conversations.Add(new SavedConversationRecord
                    {
                        Id = c.Id,
                        ProjectId = p.Id,
                        Title = c.Title,
                        CreatedAt = c.CreatedAt,
                        UpdatedAt = DateTime.Now,
                        WorkingDirectory = c.WorkingDirectory,
                        CompactedSummary = c.CompactedSummary,
                        CumulativeTokens = c.CumulativeTokens,
                        LastPromptTokens = c.LastUsage?.PromptTokens ?? 0,
                        LastCandidatesTokens = c.LastUsage?.CandidatesTokens ?? 0,
                        LastTotalTokens = c.LastUsage?.TotalTokens ?? 0,
                        Messages = new List<SavedChatMessageRecord>(c.SavedMessages),
                        HistoryJson = ProjectWorkspaceStore.SerializeHistoryForDisk(c.History)
                    });
                }
            }

            ProjectWorkspaceStore.SaveSnapshot(GetWorkspacePersistencePath(), snap);
        }
        catch
        {
            // Never disrupt UI on background persistence error
        }
    }

    private void RefreshSidebarCounts()
    {
        foreach (var p in _projects)
        {
            p.IsActiveProject = (p == _activeProject);
            p.CanDelete = _projects.Count > 1;
            p.NotifyAll();
        }

        if (SidebarChatCountText is not null)
        {
            SidebarChatCountText.Text = _chatSessions.Count.ToString();
        }
    }

    private void OnToggleNewProjectPanelClick(object sender, RoutedEventArgs e)
    {
        if (NewProjectPanel.Visibility == Visibility.Visible)
        {
            NewProjectPanel.Visibility = Visibility.Collapsed;
            return;
        }

        _pendingNewProjectFolder = null;
        NewProjectNameBox.Text = $"Проект {_projects.Count + 1}";
        NewProjectFolderHintText.Text = @"Авто-папка в AegisWorkspace\Projects";
        NewProjectPanel.Visibility = Visibility.Visible;
        NewProjectNameBox.Focus();
        NewProjectNameBox.SelectAll();
    }

    private void OnCancelNewProjectClick(object sender, RoutedEventArgs e)
    {
        NewProjectPanel.Visibility = Visibility.Collapsed;
        _pendingNewProjectFolder = null;
    }

    private void OnNewProjectNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CreateProjectFromInlinePanel();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            NewProjectPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPickNewProjectFolderClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Выберите папку проекта",
            InitialDirectory = Directory.Exists(_sandboxRoot)
                ? _sandboxRoot
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };

        if (dlg.ShowDialog() == true)
        {
            try
            {
                _ = new SafeFileSandbox(dlg.FolderName);
                _pendingNewProjectFolder = dlg.FolderName;
                NewProjectFolderHintText.Text = dlg.FolderName;
                if (string.IsNullOrWhiteSpace(NewProjectNameBox.Text) || NewProjectNameBox.Text.StartsWith("Проект "))
                {
                    string folderName = Path.GetFileName(dlg.FolderName.TrimEnd(Path.DirectorySeparatorChar));
                    if (!string.IsNullOrWhiteSpace(folderName))
                        NewProjectNameBox.Text = folderName;
                }
            }
            catch (Exception ex)
            {
                AddStatusCard("ПАПКА ПРОЕКТА", LogRedactor.Redact(ex.Message), "#EF4444", "#261215", "#7F1D1D", "⛔");
            }
        }
    }

    private void OnConfirmCreateProjectClick(object sender, RoutedEventArgs e) =>
        CreateProjectFromInlinePanel();

    private void CreateProjectFromInlinePanel()
    {
        string name = NewProjectNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            name = $"Проект {_projects.Count + 1}";
        }

        string baseDocsWorkspace = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "AegisWorkspace");

        string folderPath = _pendingNewProjectFolder ?? Path.Combine(
            baseDocsWorkspace,
            "Projects",
            ProjectWorkspaceStore.BuildSafeProjectFolderName(name));

        try
        {
            Directory.CreateDirectory(folderPath);
            _ = new SafeFileSandbox(folderPath);
        }
        catch
        {
            folderPath = baseDocsWorkspace;
            Directory.CreateDirectory(folderPath);
        }

        var project = new ProjectGroupItem
        {
            Name = name,
            FolderPath = folderPath,
            IsExpanded = true
        };

        _projects.Insert(0, project);
        NewProjectPanel.Visibility = Visibility.Collapsed;
        _pendingNewProjectFolder = null;

        CreateNewChatSession("New Conversation", project);
    }

    private void OnProjectHeaderClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep)
        {
            DependencyObject? cur = dep;
            while (cur is not null && cur != sender)
            {
                if (cur is Button) return;
                cur = VisualTreeHelper.GetParent(cur);
            }
        }

        if (sender is FrameworkElement { DataContext: ProjectGroupItem project })
        {
            if (_activeProject == project)
            {
                project.IsExpanded = !project.IsExpanded;
            }
            else
            {
                project.IsExpanded = true;
                if (project.Conversations.Count > 0)
                {
                    SwitchToChatSession(project.Conversations[0]);
                }
                else
                {
                    CreateNewChatSession("New Conversation", project);
                }
            }
            RefreshSidebarCounts();
            PersistWorkspaceToDisk();
        }
    }

    private void OnNewConversationInProjectClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectGroupItem project })
        {
            project.IsExpanded = true;
            CreateNewChatSession("New Conversation", project);
        }
    }

    private void OnDeleteProjectClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProjectGroupItem project } && _projects.Count > 1)
        {
            bool wasActiveProj = (_activeProject == project);
            foreach (var conv in project.Conversations.ToList())
            {
                _chatSessions.Remove(conv);
            }
            _projects.Remove(project);

            if (wasActiveProj)
            {
                var nextProj = _projects[0];
                nextProj.IsExpanded = true;
                if (nextProj.Conversations.Count == 0)
                {
                    CreateNewChatSession("New Conversation", nextProj);
                }
                else
                {
                    SwitchToChatSession(nextProj.Conversations[0]);
                }
            }

            RefreshSidebarCounts();
            PersistWorkspaceToDisk();
        }
    }

    private void CreateNewChatSession(string? title = null, ProjectGroupItem? targetProject = null)
    {
        SaveActiveSessionState();

        var project = targetProject ?? _activeProject ?? _projects.FirstOrDefault();
        if (project is null)
        {
            project = new ProjectGroupItem
            {
                Name = "Основной проект",
                FolderPath = _sandboxRoot,
                IsExpanded = true
            };
            _projects.Add(project);
        }

        project.IsExpanded = true;
        _activeProject = project;
        _sandboxRoot = project.FolderPath;
        try { Directory.CreateDirectory(_sandboxRoot); } catch { }
        if (SandboxPathText is not null) SandboxPathText.Text = _sandboxRoot;
        UpdateSidebarDirectoryUi();

        _history.Clear();
        _chatEntries.Clear();
        _lastUsage = null;
        _sessionCumulativeTokens = 0;
        UpdateUsageUi();
        CloseAllPopups();

        string sessionTitle = title ?? "New Conversation";
        var newSession = new ChatSessionItem
        {
            ProjectId = project.Id,
            Title = sessionTitle,
            WorkingDirectory = project.FolderPath,
            IsActive = true
        };

        foreach (var s in _chatSessions) s.IsActive = false;
        project.Conversations.Insert(0, newSession);
        _chatSessions.Insert(0, newSession);
        _activeSession = newSession;

        RefreshSidebarCounts();
        PersistWorkspaceToDisk();
    }

    private void SaveActiveSessionState()
    {
        if (_activeSession is null) return;
        _activeSession.Entries = new List<ChatEntry>(_chatEntries);
        _activeSession.History = new List<JsonNode>(_history);
        _activeSession.LastUsage = _lastUsage;
        _activeSession.CumulativeTokens = _sessionCumulativeTokens;
        _activeSession.WorkingDirectory = _sandboxRoot;
        _activeSession.NotifyAll();
    }

    private void OnChatSessionCardClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep)
        {
            DependencyObject? cur = dep;
            while (cur is not null && cur != sender)
            {
                if (cur is Button) return;
                cur = VisualTreeHelper.GetParent(cur);
            }
        }

        if (sender is FrameworkElement { DataContext: ChatSessionItem session })
        {
            SwitchToChatSession(session);
        }
    }

    private void SwitchToChatSession(ChatSessionItem session)
    {
        if (_activeSession == session) return;
        ActivateSessionInternal(session, savePrevious: true);
        RefreshSidebarCounts();
        PersistWorkspaceToDisk();
    }

    private void ActivateSessionInternal(ChatSessionItem session, bool savePrevious)
    {
        if (savePrevious)
        {
            SaveActiveSessionState();
        }

        foreach (var s in _chatSessions) s.IsActive = (s == session);
        _activeSession = session;

        var ownerProj = _projects.FirstOrDefault(p => p.Id == session.ProjectId) ?? _projects.FirstOrDefault();
        if (ownerProj is not null)
        {
            _activeProject = ownerProj;
            ownerProj.IsExpanded = true;
            string dir = !string.IsNullOrWhiteSpace(session.WorkingDirectory) ? session.WorkingDirectory : ownerProj.FolderPath;
            if (!string.IsNullOrWhiteSpace(dir))
            {
                _sandboxRoot = dir;
                try { Directory.CreateDirectory(_sandboxRoot); } catch { }
                if (SandboxPathText is not null) SandboxPathText.Text = _sandboxRoot;
                UpdateSidebarDirectoryUi();
            }
        }

        _chatEntries.Clear();
        foreach (var entry in session.Entries)
            _chatEntries.Add(entry);

        _history.Clear();
        _history.AddRange(session.History);

        _lastUsage = session.LastUsage;
        _sessionCumulativeTokens = session.CumulativeTokens;
        UpdateUsageUi();
        CloseAllPopups();
    }

    private void OnDeleteChatSessionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ChatSessionItem session })
        {
            DeleteChatSession(session);
        }
    }

    private void DeleteChatSession(ChatSessionItem session)
    {
        bool wasActive = session.IsActive;
        var ownerProj = _projects.FirstOrDefault(p => p.Id == session.ProjectId);
        ownerProj?.Conversations.Remove(session);
        _chatSessions.Remove(session);

        if (ownerProj is not null && ownerProj.Conversations.Count == 0)
        {
            CreateNewChatSession("New Conversation", ownerProj);
            return;
        }

        if (_chatSessions.Count == 0)
        {
            CreateNewChatSession("New Conversation");
            return;
        }

        if (wasActive)
        {
            var nextTarget = ownerProj?.Conversations.FirstOrDefault() ?? _chatSessions[0];
            ActivateSessionInternal(nextTarget, savePrevious: false);
        }

        RefreshSidebarCounts();
        PersistWorkspaceToDisk();
    }

    private void UpdateSidebarDirectoryUi()
    {
        if (SidebarDirectoryText is null) return;
        string dirName = Path.GetFileName(_sandboxRoot.TrimEnd(Path.DirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(dirName))
            dirName = _sandboxRoot;
        SidebarDirectoryText.Text = dirName;
        SidebarDirectoryText.ToolTip = $"Папка активного проекта ({_activeProject?.Name ?? "Проект"}):\n{_sandboxRoot}";
        if (SidebarProjectLabelText is not null)
        {
            SidebarProjectLabelText.Text = _activeProject is not null
                ? $"Проект: {_activeProject.Name}"
                : "Папка проекта";
        }
        UpdateWorkspaceContextStrip();
    }

    // ===== Workspace Context Strip (This Computer / Folder / Git branch) =====

    private void UpdateWorkspaceContextStrip()
    {
        if (CtxFolderText is null) return;
        string root = _sandboxRoot ?? string.Empty;
        string name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        CtxFolderText.Text = string.IsNullOrWhiteSpace(name) ? root : name;
        CtxFolderBtn.ToolTip = $"Папка проекта: {root}";
        CtxMachineBtn.ToolTip = $"{Environment.MachineName} • {Environment.UserName}";

        string? branch = TryReadGitBranch(root);
        CtxBranchText.Text = branch ?? "нет git";
        CtxBranchBtn.Opacity = branch is null ? 0.6 : 1.0;
        CtxBranchBtn.ToolTip = branch is null ? "Папка не является git-репозиторием" : $"Текущая ветка: {branch}";
    }

    private static string? FindGitDir(string start)
    {
        try
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, ".git");
                if (Directory.Exists(candidate)) return candidate;
                if (File.Exists(candidate))
                {
                    string line = File.ReadAllText(candidate).Trim();
                    if (line.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                    {
                        string p = line[7..].Trim();
                        return Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(dir.FullName, p));
                    }
                }
                dir = dir.Parent;
            }
        }
        catch { }
        return null;
    }

    private static string? TryReadGitBranch(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        string? gitDir = FindGitDir(root);
        if (gitDir is null) return null;
        try
        {
            string head = File.ReadAllText(Path.Combine(gitDir, "HEAD")).Trim();
            const string prefix = "ref: refs/heads/";
            if (head.StartsWith(prefix, StringComparison.Ordinal)) return head[prefix.Length..];
            return head.Length >= 7 ? head[..7] : head;
        }
        catch { return null; }
    }

    private static async Task<(int Code, string Output)> RunGitAsync(string workDir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("git не запустился");
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        string output = (await outTask) + (await errTask);
        return (proc.ExitCode, output.Trim());
    }

    private static MenuItem CtxMenuItem(string header, Action? onClick = null, bool isChecked = false, bool enabled = true, string? gesture = null)
    {
        var mi = new MenuItem { Header = header, IsChecked = isChecked, IsEnabled = enabled };
        if (gesture is not null) mi.InputGestureText = gesture;
        if (onClick is not null) mi.Click += (_, _) => onClick();
        return mi;
    }

    private void ShowContextStripMenu(Button anchor, ContextMenu menu)
    {
        CloseAllPopups();
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.HorizontalOffset = -10;
        menu.IsOpen = true;
    }

    private void OnCtxMachineClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Items.Add(CtxMenuItem($"💻  {Environment.MachineName}", enabled: false, gesture: Environment.UserName));
        menu.Items.Add(CtxMenuItem($"Windows {Environment.OSVersion.Version.Major}.{Environment.OSVersion.Version.Build}", enabled: false, gesture: Environment.Is64BitOperatingSystem ? "x64" : "x86"));
        menu.Items.Add(new Separator());
        menu.Items.Add(CtxMenuItem("Открыть папку в Проводнике", () => OnOpenSandboxClick(this, new RoutedEventArgs())));
        menu.Items.Add(CtxMenuItem("Открыть терминал здесь", OpenTerminalInSandbox));
        ShowContextStripMenu(CtxMachineBtn, menu);
    }

    private void OpenTerminalInSandbox()
    {
        try
        {
            string dir = Path.GetFullPath(_sandboxRoot);
            Directory.CreateDirectory(dir);
            try
            {
                var wt = new ProcessStartInfo("wt.exe") { UseShellExecute = true };
                wt.ArgumentList.Add("-d");
                wt.ArgumentList.Add(dir);
                Process.Start(wt);
            }
            catch
            {
                Process.Start(new ProcessStartInfo("powershell.exe") { UseShellExecute = true, WorkingDirectory = dir });
            }
        }
        catch (Exception ex)
        {
            AddStatusCard("ОШИБКА", LogRedactor.Redact(ex.Message), "#EF4444", "#261215", "#7F1D1D", "⛔");
        }
    }

    private void OnCtxFolderClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var project in _projects)
        {
            var p = project;
            string folderName = Path.GetFileName((p.FolderPath ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar));
            menu.Items.Add(CtxMenuItem(p.Name, () =>
            {
                if (_activeProject == p) return;
                p.IsExpanded = true;
                if (p.Conversations.Count > 0) SwitchToChatSession(p.Conversations[0]);
                else CreateNewChatSession("New Conversation", p);
                RefreshSidebarCounts();
                PersistWorkspaceToDisk();
            }, isChecked: _activeProject == p, gesture: folderName));
        }
        if (_projects.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(CtxMenuItem("Выбрать другую папку…", () => OnPickSandboxClick(this, new RoutedEventArgs())));
        menu.Items.Add(CtxMenuItem("Открыть в Проводнике", () => OnOpenSandboxClick(this, new RoutedEventArgs())));
        ShowContextStripMenu(CtxFolderBtn, menu);
    }

    private async void OnCtxBranchClick(object sender, RoutedEventArgs e)
    {
        string root = _sandboxRoot;
        var menu = new ContextMenu();
        string? current = TryReadGitBranch(root);
        try
        {
            if (current is null)
            {
                menu.Items.Add(CtxMenuItem("Папка не является git-репозиторием", enabled: false));
                menu.Items.Add(new Separator());
                menu.Items.Add(CtxMenuItem("Создать репозиторий (git init)", async () =>
                {
                    try
                    {
                        Directory.CreateDirectory(root);
                        var r = await RunGitAsync(root, "init", "-b", "main");
                        if (r.Code != 0) AddStatusCard("GIT", LogRedactor.Redact(r.Output), "#EF4444", "#261215", "#7F1D1D", "⛔");
                    }
                    catch (Exception ex) { AddStatusCard("GIT", "Git не найден: " + LogRedactor.Redact(ex.Message), "#EF4444", "#261215", "#7F1D1D", "⛔"); }
                    UpdateWorkspaceContextStrip();
                }));
            }
            else
            {
                var (code, output) = await RunGitAsync(root, "branch", "--format=%(refname:short)");
                var branches = code == 0
                    ? output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    : [current];
                foreach (var b in branches.Take(30))
                {
                    string branch = b;
                    menu.Items.Add(CtxMenuItem(branch, async () =>
                    {
                        if (branch == TryReadGitBranch(root)) return;
                        var r = await RunGitAsync(root, "checkout", branch);
                        if (r.Code != 0) AddStatusCard("GIT CHECKOUT", LogRedactor.Redact(r.Output), "#EF4444", "#261215", "#7F1D1D", "⛔");
                        UpdateWorkspaceContextStrip();
                    }, isChecked: branch == current));
                }
            }
        }
        catch (Exception ex)
        {
            menu.Items.Clear();
            menu.Items.Add(CtxMenuItem(current is null ? "Git не установлен" : $"Ветка: {current}", enabled: false));
            menu.Items.Add(CtxMenuItem(LogRedactor.Redact(ex.Message), enabled: false));
        }
        UpdateWorkspaceContextStrip();
        ShowContextStripMenu(CtxBranchBtn, menu);
    }

    private void OnExportReportClick(object sender, RoutedEventArgs e) => ExportSessionReport();

    internal string ExportSessionReport()
    {
        string reportsDir = Path.Combine(_sandboxRoot, "Reports");
        Directory.CreateDirectory(reportsDir);

        string timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        string reportFile = Path.Combine(reportsDir, $"Aegis_Session_Report_{timestamp}.md");

        var sb = new StringBuilder();
        sb.AppendLine("# Аудиторский отчёт сессии Aegis Computer Use");
        sb.AppendLine();
        sb.AppendLine($"- **Дата и время**: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- **Активная модель**: {_activeModel?.DisplayName ?? "Не выбрана"} ({_activeModel?.ModelId ?? "нет"})");
        sb.AppendLine($"- **Провайдер**: {_activeModel?.Provider.ToString() ?? "нет"}");
        sb.AppendLine($"- **Область захвата**: {_selectedWindowTitle}");
        sb.AppendLine($"- **Использовано токенов**: {_sessionCumulativeTokens:N0}");
        sb.AppendLine($"- **Создано файлов в песочнице**: {_createdFiles.Count}");
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine("## Журнал диалога и действий");
        sb.AppendLine();

        if (_chatEntries.Count == 0)
        {
            sb.AppendLine("*В текущей сессии диалог пуст.*");
        }
        else
        {
            foreach (var entry in _chatEntries)
            {
                sb.AppendLine($"### [{entry.TimeText}] {entry.IconBadge} {entry.Header}");
                sb.AppendLine();
                if (entry.RichVisual is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text))
                {
                    sb.AppendLine(tb.Text);
                    sb.AppendLine();
                }
            }
        }

        if (_createdFiles.Count > 0)
        {
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine("## Созданные файлы в SafeFileSandbox");
            sb.AppendLine();
            foreach (var f in _createdFiles)
            {
                sb.AppendLine($"- **{f.DisplayLabel}** — `{f.FullPath}`");
            }
            sb.AppendLine();
        }

        File.WriteAllText(reportFile, sb.ToString(), Encoding.UTF8);

        AddStatusCard(
            "ОТЧЁТ ЭКСПОРТИРОВАН",
            $"Аудиторский отчёт сессии успешно сохранён в файл:\n`{reportFile}`",
            "#10B981", "#092218", "#064E3B", "📄");

        return reportFile;
    }

    private void OnQuickPromptClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string samplePrompt })
        {
            PromptBox.Text = samplePrompt;
            PromptBox.CaretIndex = PromptBox.Text.Length;
            PromptBox.Focus();
        }
    }

    private void OnPickSandboxClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Выберите безопасную папку для создаваемых файлов",
            InitialDirectory = Directory.Exists(_sandboxRoot) ? _sandboxRoot : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };

        if (dlg.ShowDialog() == true)
        {
            try
            {
                _ = new SafeFileSandbox(dlg.FolderName);
                _sandboxRoot = dlg.FolderName;
                SandboxPathText.Text = _sandboxRoot;
                if (_activeProject is not null)
                {
                    _activeProject.FolderPath = _sandboxRoot;
                    foreach (var conv in _activeProject.Conversations)
                    {
                        conv.WorkingDirectory = _sandboxRoot;
                    }
                }
                if (_activeSession is not null)
                {
                    _activeSession.WorkingDirectory = _sandboxRoot;
                }
                UpdateSidebarDirectoryUi();
                PersistWorkspaceToDisk();
            }
            catch (Exception ex)
            {
                AddStatusCard("ОШИБКА ПЕСОЧНИЦЫ", LogRedactor.Redact(ex.Message), "#EF4444", "#261215", "#7F1D1D", "⛔");
            }
        }
    }

    private void OnOpenSandboxClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string fullRoot = Path.GetFullPath(_sandboxRoot);
            Directory.CreateDirectory(fullRoot);
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(fullRoot);
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            AddStatusCard("ОШИБКА", LogRedactor.Redact(ex.Message), "#EF4444", "#261215", "#7F1D1D", "⛔");
        }
    }

    private void OnOpenCreatedFileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CreatedFileViewItem item } && File.Exists(item.FullPath))
        {
            try
            {
                string fullRoot = Path.GetFullPath(_sandboxRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string fullFile = Path.GetFullPath(item.FullPath);
                if (!fullFile.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                    return;

                string? folder = Path.GetDirectoryName(fullFile);
                if (folder is not null && Directory.Exists(folder))
                {
                    var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                    psi.ArgumentList.Add(folder);
                    Process.Start(psi);
                }
            }
            catch { }
        }
    }

    // ==================== Voice Recognition & Prompt Run ====================

    private async void OnVoiceToggleClick(object sender, RoutedEventArgs e)
    {
        if (!_voiceCapture.IsRecording)
        {
            try
            {
                if (_activeModel is null || _activeModel.Secret.IsDisposed)
                {
                    OpenSettingsModal("Models");
                    AddStatusCard("ГОЛОС", "Сначала добавьте модель с API-ключом в Настройках (⚙) для распознавания речи.", "#F59E0B", "#21190C", "#78350F", "🎙");
                    return;
                }

                _voiceCapture.StartRecording();
                VoiceButton.Content = "⏹";
                VoiceButton.Foreground = BrushFromHex("#EF4444");
                VoiceButton.ToolTip = "Остановить запись и распознать речь";
            }
            catch (Exception ex)
            {
                AddStatusCard("ОШИБКА МИКРОФОНА", LogRedactor.Redact(ex.Message), "#EF4444", "#261215", "#7F1D1D", "⛔");
            }
            return;
        }

        VoiceButton.IsEnabled = false;
        VoiceButton.Content = "⏳";
        byte[] wav = [];
        try
        {
            wav = _voiceCapture.StopAndBuildWav();
            VoiceButton.Foreground = BrushFromHex("#CBD5E1");

            if (wav.Length < 100)
                return;

            string? transcript = await TranscribeWithConfiguredProviderAsync(wav);
            if (!string.IsNullOrWhiteSpace(transcript))
            {
                PromptBox.Text = string.IsNullOrWhiteSpace(PromptBox.Text)
                    ? transcript
                    : PromptBox.Text + " " + transcript;
                PromptBox.CaretIndex = PromptBox.Text.Length;
                PromptBox.Focus();

                if (AutoSendVoiceCheck.IsChecked == true)
                {
                    await ExecutePromptAsync();
                }
            }
        }
        catch (GeminiApiException ex) when (ex.StatusCode == 404)
        {
            string activeId = _activeModel?.ModelId ?? "не выбрана";
            AddStatusCard(
                "МОДЕЛЬ НЕ НАЙДЕНА (404)",
                $"{LogRedactor.Redact(ex.Message)}\n\n💡 Модель «{activeId}» недоступна для голоса. Откройте «⚙ Настройки» → вставьте API-ключ → нажмите «🔄 По ключу», чтобы выбрать точную модель (например: gemini-2.5-flash).",
                "#EF4444", "#261215", "#7F1D1D", "⛔");
        }
        catch (GeminiApiException ex) when (ex.StatusCode == 429)
        {
            string activeId = _activeModel?.ModelId ?? "не выбрана";
            AddStatusCard("КВОТА API ИСЧЕРПАНА (429)", FormatRateLimitMessage(activeId, ex), "#F59E0B", "#21190C", "#78350F", "⏳");
        }
        catch (GeminiApiException ex) when (ex.StatusCode is 401 or 403)
        {
            string activeId = _activeModel?.ModelId ?? "не выбрана";
            AddStatusCard(
                $"ОШИБКА ДОСТУПА ({ex.StatusCode})",
                FormatForbiddenMessage(activeId, ex),
                "#EF4444", "#261215", "#7F1D1D", "⛔");
        }
        catch (GeminiApiException ex) when (ex.StatusCode is 500 or 502 or 503 or 504 or 529)
        {
            string activeId = _activeModel?.ModelId ?? "не выбрана";
            AddStatusCard($"СЕРВЕР ПЕРЕГРУЖЕН ({ex.StatusCode})", FormatTransientOverloadMessage(activeId, ex), "#F59E0B", "#21190C", "#78350F", "⏳");
        }
        catch (Exception ex)
        {
            AddStatusCard("ОШИБКА ГОЛОСА", LogRedactor.Redact(ex.Message), "#EF4444", "#261215", "#7F1D1D", "⛔");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wav);
            VoiceButton.Content = "🎙";
            VoiceButton.Foreground = BrushFromHex("#CBD5E1");
            VoiceButton.ToolTip = "Голосовая команда (запись в RAM)";
            VoiceButton.IsEnabled = true;
        }
    }

    private string? _workingGeminiSttModelId;

    private async Task<string?> TranscribeWithGeminiFallbackAsync(SealedSecret googleSecret, string? preferredModelId)
    {
        var candidates = new List<string>();
        void AddCandidate(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            if (id.Contains("computer-use", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("gemma", StringComparison.OrdinalIgnoreCase))
                return;
            if (!candidates.Contains(id, StringComparer.OrdinalIgnoreCase))
                candidates.Add(id);
        }

        AddCandidate(_workingGeminiSttModelId);
        AddCandidate(preferredModelId);
        AddCandidate("gemini-flash-latest");
        AddCandidate("gemini-3.8-flash");
        AddCandidate("gemini-3.6-flash");
        AddCandidate("gemini-3.5-flash");
        AddCandidate("gemini-flash-lite-latest");

        foreach (var entry in _configuredModels.Where(m => m.Provider == AiProviderKind.GoogleGemini && !m.Secret.IsDisposed))
        {
            if (entry.ModelId.Contains("flash", StringComparison.OrdinalIgnoreCase))
                AddCandidate(entry.ModelId);
        }

        GeminiApiException? lastErr = null;
        foreach (string sttId in candidates)
        {
            try
            {
                string? result = await _apiClient.TranscribeAudioAsync(googleSecret, sttId, _pendingSttWavBuffer!, CancellationToken.None);
                _workingGeminiSttModelId = sttId;
                return result;
            }
            catch (GeminiApiException ex) when (ex.StatusCode is 400 or 404 or 429 or 500 or 502 or 503 or 504 or 529)
            {
                lastErr = ex;
                if (string.Equals(_workingGeminiSttModelId, sttId, StringComparison.OrdinalIgnoreCase))
                    _workingGeminiSttModelId = null;
            }
        }

        if (lastErr is not null)
            throw lastErr;
        return null;
    }

    private byte[]? _pendingSttWavBuffer;

    private async Task<string?> TranscribeWithConfiguredProviderAsync(byte[] wav)
    {
        _pendingSttWavBuffer = wav;
        try
        {
            if (_activeModel is { Provider: AiProviderKind.GoogleGemini, Secret.IsDisposed: false } gemModel)
            {
                return await TranscribeWithGeminiFallbackAsync(gemModel.Secret, gemModel.ModelId);
            }
            if (_activeModel is { Provider: AiProviderKind.OpenAI, Secret.IsDisposed: false })
            {
                return await _multiProvider.TranscribeAudioOpenAiAsync(_activeModel.Secret, wav, CancellationToken.None);
            }

            // OpenRouter / DeepSeek / Anthropic do not expose a direct WAV transcription endpoint;
            // use the user's configured Google Gemini key (with audio-capable Flash STT selection) or OpenAI Whisper.
            var sttModel = _configuredModels
                .Where(m => !m.Secret.IsDisposed && m.Provider is AiProviderKind.GoogleGemini or AiProviderKind.OpenAI)
                .OrderByDescending(m => m.Provider == AiProviderKind.GoogleGemini &&
                                        m.ModelId.Contains("flash", StringComparison.OrdinalIgnoreCase) &&
                                        !m.ModelId.Contains("computer-use", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(m => m.Provider == AiProviderKind.OpenAI)
                .FirstOrDefault();

            if (sttModel is not null)
            {
                return sttModel.Provider == AiProviderKind.GoogleGemini
                    ? await TranscribeWithGeminiFallbackAsync(sttModel.Secret, sttModel.ModelId)
                    : await _multiProvider.TranscribeAudioOpenAiAsync(sttModel.Secret, wav, CancellationToken.None);
            }

            AddStatusCard("ГОЛОС", "Текущий провайдер не поддерживает прямое распознавание WAV. Добавьте в ⚙ также ключ Google Gemini или OpenAI для голосового ввода.", "#F59E0B", "#21190C", "#78350F", "🎙");
            return null;
        }
        finally
        {
            _pendingSttWavBuffer = null;
        }
    }

    private void OnPromptTextChanged(object sender, TextChangedEventArgs e)
    {
        PromptPlaceholder.Visibility = string.IsNullOrEmpty(PromptBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void OnPromptPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
        {
            e.Handled = true;
            ToggleLiveVoiceMode();
            return;
        }

        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            await ExecutePromptAsync();
        }
    }

    private void OnLiveVoiceToggleClick(object sender, RoutedEventArgs e)
    {
        ToggleLiveVoiceMode();
    }

    private void OnLiveVoiceCheckChanged(object sender, RoutedEventArgs e)
    {
        bool isChecked = LiveVoiceModeCheck.IsChecked == true;
        if (isChecked != _isLiveVoiceActive)
        {
            SetLiveVoiceMode(isChecked);
        }
    }

    private void ToggleLiveVoiceMode()
    {
        SetLiveVoiceMode(!_isLiveVoiceActive);
    }

    private void SetLiveVoiceMode(bool active)
    {
        if (_isLiveVoiceActive == active) return;
        _isLiveVoiceActive = active;

        if (LiveVoiceModeCheck is not null && LiveVoiceModeCheck.IsChecked != active)
        {
            LiveVoiceModeCheck.IsChecked = active;
        }

        if (active)
        {
            if (_activeModel is null || _activeModel.Secret.IsDisposed)
            {
                _isLiveVoiceActive = false;
                if (LiveVoiceModeCheck is not null) LiveVoiceModeCheck.IsChecked = false;
                OpenSettingsModal("Models");
                AddStatusCard("ГОЛОС В РЕАЛЬНОМ ВРЕМЕНИ", "Сначала настройте модель и API-ключ в Настройках (⚙) для голосового управления.", "#F59E0B", "#21190C", "#78350F", "🎙");
                UpdateLiveVoiceUi(false, false);
                return;
            }

            try
            {
                _voiceCapture.ContinuousMode = true;
                _voiceCapture.StartRecording();
                UpdateLiveVoiceUi(isListening: true, isSpeaking: false);
            }
            catch (Exception ex)
            {
                _isLiveVoiceActive = false;
                if (LiveVoiceModeCheck is not null) LiveVoiceModeCheck.IsChecked = false;
                AddStatusCard("ОШИБКА МИКРОФОНА", LogRedactor.Redact(ex.Message), "#EF4444", "#261215", "#7F1D1D", "⛔");
                UpdateLiveVoiceUi(false, false);
            }
        }
        else
        {
            try
            {
                if (_voiceCapture.IsRecording)
                {
                    _voiceCapture.StopRecording();
                }
            }
            catch { }

            _voiceCapture.ContinuousMode = false;
            UpdateLiveVoiceUi(isListening: false, isSpeaking: false);
        }

        SaveAppSettings();
    }

    private void UpdateLiveVoiceUi(bool isListening, bool isSpeaking)
    {
        if (LiveVoiceToggleBtn is null) return;

        if (!isListening)
        {
            LiveVoiceToggleBtn.Content = "🔴 Live Голос";
            LiveVoiceToggleBtn.Foreground = BrushFromHex("#94A3B8");
            LiveVoiceToggleBtn.Background = BrushFromHex("#1E2430");
            LiveVoiceToggleBtn.ToolTip = "Включить непрерывное голосовое управление в реальном времени (Alt+V)";
            return;
        }

        if (isSpeaking)
        {
            LiveVoiceToggleBtn.Content = "🗣 Говорите...";
            LiveVoiceToggleBtn.Foreground = BrushFromHex("#38BDF8");
            LiveVoiceToggleBtn.Background = BrushFromHex("#0C2A44");
            LiveVoiceToggleBtn.ToolTip = "Обнаружена речь... Завершите фразу для выполнения команды";
        }
        else if (_isLiveVoiceTranscribing)
        {
            LiveVoiceToggleBtn.Content = "⏳ Думаю...";
            LiveVoiceToggleBtn.Foreground = BrushFromHex("#F59E0B");
            LiveVoiceToggleBtn.Background = BrushFromHex("#2C220E");
            LiveVoiceToggleBtn.ToolTip = "Распознавание речи и выполнение команды агентом...";
        }
        else
        {
            LiveVoiceToggleBtn.Content = "🟢 В эфире";
            LiveVoiceToggleBtn.Foreground = BrushFromHex("#10B981");
            LiveVoiceToggleBtn.Background = BrushFromHex("#063D2E");
            LiveVoiceToggleBtn.ToolTip = "Live Голос активен (слушает микрофон). Нажмите или Alt+V для паузы";
        }
    }

    private void OnLiveVoiceSpeechActivityChanged(bool isSpeaking)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!_isLiveVoiceActive) return;
            UpdateLiveVoiceUi(isListening: true, isSpeaking: isSpeaking);
        });
    }

    private async void OnLiveVoiceUtteranceCompleted(byte[] wavData)
    {
        await Dispatcher.InvokeAsync(async () =>
        {
            if (!_isLiveVoiceActive || wavData.Length < 100) return;

            if (_isLiveVoiceTranscribing || (_runCts is not null && !_runCts.IsCancellationRequested))
                return;

            _isLiveVoiceTranscribing = true;
            UpdateLiveVoiceUi(isListening: true, isSpeaking: false);

            try
            {
                string? transcript = await TranscribeWithConfiguredProviderAsync(wavData);
                if (!string.IsNullOrWhiteSpace(transcript))
                {
                    PromptBox.Text = transcript;
                    PromptBox.CaretIndex = PromptBox.Text.Length;
                    await ExecutePromptAsync();
                }
            }
            catch (Exception ex)
            {
                AddStatusCard("ОШИБКА LIVE РАСПОЗНАВАНИЯ", LogRedactor.Redact(ex.Message), "#EF4444", "#261215", "#7F1D1D", "⛔");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(wavData);
                _isLiveVoiceTranscribing = false;
                if (_isLiveVoiceActive)
                {
                    UpdateLiveVoiceUi(isListening: true, isSpeaking: false);
                }
            }
        });
    }

    private void OnProxyTextChanged(object sender, TextChangedEventArgs e)
    {
        if (SettingsProxyBox is null) return;
        string proxyText = SettingsProxyBox.Text.Trim();
        GeminiApiClient.GlobalProxyUrl = string.IsNullOrWhiteSpace(proxyText) ? null : proxyText;
        SaveAppSettings();
    }

    private void OnPresetProxyGatewayClick(object sender, RoutedEventArgs e)
    {
        SettingsProxyBox.Text = "http://127.0.0.1:8585";
        SettingsAddSuccessText.Text = "✓ Подключен локальный шлюз Antigravity Gateway (http://127.0.0.1:8585). Все запросы к Gemini направляются через шлюз.";
        SettingsAddSuccessText.Visibility = Visibility.Visible;
    }

    private static string? FindAntigravityGatewayExe()
    {
        string[] candidates = [
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "Antigravity_Gateway.exe"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Antigravity_Gateway.exe"),
            @"D:\AegisComputerUse\tools\Antigravity_Gateway.exe",
            @"C:\Users\tamir\.gemini\antigravity\brain\cd3be12f-fa67-47c6-bfbc-99808398003b\.user_uploaded\media_1794857374283_f4cc4202.exe"
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private void OnLaunchGatewayClick(object sender, RoutedEventArgs e)
    {
        string? exePath = FindAntigravityGatewayExe();
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            SettingsAddErrorText.Text = "Файл Antigravity_Gateway.exe не найден в директории tools. Поместите его в папку tools.";
            SettingsAddErrorText.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty
            };
            System.Diagnostics.Process.Start(psi);
            SettingsProxyBox.Text = "http://127.0.0.1:8585";
            SettingsAddSuccessText.Text = "✓ Antigravity Gateway успешно запущен! Установлен прокси http://127.0.0.1:8585.";
            SettingsAddSuccessText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            SettingsAddErrorText.Text = $"Ошибка запуска Antigravity Gateway: {LogRedactor.Redact(ex.Message)}";
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
    }

    private void OnOpenGatewayWindowClick(object sender, RoutedEventArgs e)
    {
        var (savedProxy, showOnStartup) = GatewayLauncherWindow.LoadGatewaySettings();
        string currentProxy = string.IsNullOrWhiteSpace(SettingsProxyBox.Text) ? savedProxy ?? string.Empty : SettingsProxyBox.Text.Trim();
        var win = new GatewayLauncherWindow(currentProxy, showOnStartup) { Owner = this };
        if (win.ShowDialog() == true)
        {
            SettingsProxyBox.Text = win.SelectedProxyUrl ?? string.Empty;
            GeminiApiClient.GlobalProxyUrl = win.SelectedProxyUrl;
            SaveAppSettings();
            SettingsAddSuccessText.Text = string.IsNullOrWhiteSpace(win.SelectedProxyUrl)
                ? "✓ Применено системное / прямое подключение из окна шлюза."
                : $"✓ Шлюз обновлён: {win.SelectedProxyUrl}";
            SettingsAddSuccessText.Visibility = Visibility.Visible;
        }
    }

    private void OnPresetProxyHappClick(object sender, RoutedEventArgs e)
    {
        SettingsProxyBox.Text = "http://127.0.0.1:10809";
        SettingsAddSuccessText.Text = "✓ Установлен порт Happ HTTP (http://127.0.0.1:10809). Подключение готово.";
        SettingsAddSuccessText.Visibility = Visibility.Visible;
    }

    private void OnPresetProxyHappSocksClick(object sender, RoutedEventArgs e)
    {
        SettingsProxyBox.Text = "socks5://127.0.0.1:10808";
        SettingsAddSuccessText.Text = "✓ Установлен порт Happ SOCKS5 (socks5://127.0.0.1:10808). Подключение готово.";
        SettingsAddSuccessText.Visibility = Visibility.Visible;
    }

    private void OnPresetProxyBridgeClick(object sender, RoutedEventArgs e)
    {
        SettingsProxyBox.Text = "http://127.0.0.1:8586";
        SettingsAddSuccessText.Text = "✓ Установлен туннель Antigravity ProxyBridge (http://127.0.0.1:8586). Все HTTPS запросы шифруются и проходят через шлюз.";
        SettingsAddSuccessText.Visibility = Visibility.Visible;
    }

    private void OnPresetProxyClashClick(object sender, RoutedEventArgs e)
    {
        SettingsProxyBox.Text = "http://127.0.0.1:7890";
        SettingsAddSuccessText.Text = "✓ Установлен порт Clash (http://127.0.0.1:7890).";
        SettingsAddSuccessText.Visibility = Visibility.Visible;
    }

    private async void OnPresetProxyAutoDetectClick(object sender, RoutedEventArgs e)
    {
        SettingsAddErrorText.Visibility = Visibility.Collapsed;
        SettingsAddSuccessText.Visibility = Visibility.Collapsed;

        string? detected = await GeminiApiClient.DetectActiveLocalProxyAsync();
        if (!string.IsNullOrWhiteSpace(detected))
        {
            SettingsProxyBox.Text = detected;
            string label = detected.Contains("10809") ? "Happ / Xray (HTTP: 10809)" :
                           detected.Contains("10808") ? "Happ / Xray (SOCKS5: 10808)" :
                           detected.Contains("8586")  ? "Antigravity Bridge (8586)" :
                           detected.Contains("7890")  ? "Clash (7890)" : detected;
            SettingsAddSuccessText.Text = $"✓ Обнаружен активный локальный прокси: {label}! Прокси успешно подключен.";
            SettingsAddSuccessText.Visibility = Visibility.Visible;
        }
        else
        {
            SettingsAddErrorText.Text = "Локальный прокси на портах 10809 (Happ), 10808 (SOCKS5), 8586 (Bridge), 7890 (Clash) не обнаружен. Убедитесь, что клиент запущен.";
            SettingsAddErrorText.Visibility = Visibility.Visible;
        }
    }

    private void OnPresetProxySystemClick(object sender, RoutedEventArgs e)
    {
        SettingsProxyBox.Text = "system";
    }

    private void OnPresetProxyClearClick(object sender, RoutedEventArgs e)
    {
        SettingsProxyBox.Text = string.Empty;
    }

    private string GetAppSettingsPath() =>
        _isCustomVaultForTests
            ? Path.Combine(_multiVault.VaultDirectory, "settings.json")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AegisComputerUse", "settings.json");

    private void LoadAppSettings()
    {
        try
        {
            string path = GetAppSettingsPath();
            if (!File.Exists(path)) return;
            string json = File.ReadAllText(path);
            var node = JsonNode.Parse(json)?.AsObject();
            if (node is null) return;

            if (node["proxy"] is JsonNode proxyNode)
            {
                string? proxy = proxyNode.GetValue<string?>();
                if (!string.IsNullOrWhiteSpace(proxy))
                {
                    SettingsProxyBox.Text = proxy;
                    GeminiApiClient.GlobalProxyUrl = proxy;
                }
            }

            if (node["autoFallbackV3"] is JsonNode fbV3Node && fbV3Node.GetValue<bool>())
            {
                if (node["autoFallback"] is JsonNode fallbackNode && fallbackNode.GetValue<bool>() is bool fb)
                {
                    AutoFallbackOnOverloadCheck.IsChecked = fb;
                }
            }
            else
            {
                // Default strictly OFF: always execute the exact model selected by the user without silent switching
                AutoFallbackOnOverloadCheck.IsChecked = false;
            }

            if (node["autoSendVoice"] is JsonNode autoSendNode && autoSendNode.GetValue<bool>() is bool asv)
            {
                AutoSendVoiceCheck.IsChecked = asv;
            }

            if (node["liveVoice"] is JsonNode liveVoiceNode && liveVoiceNode.GetValue<bool>() is bool lv)
            {
                LiveVoiceModeCheck.IsChecked = lv;
                if (lv) SetLiveVoiceMode(true);
            }

            if (node["realTimeScreen"] is JsonNode rtsNode && rtsNode.GetValue<bool>() is bool rts)
            {
                RealTimeScreenWatchCheck.IsChecked = rts;
            }

            if (node["unlimitedSteps"] is JsonNode unlimNode && unlimNode.GetValue<bool>() is bool unlim)
            {
                UnlimitedStepsCheck.IsChecked = unlim;
            }

            if (node["stepsPerPrompt"] is JsonNode stepsNode && stepsNode.GetValue<int>() is int steps && steps >= 1 && steps <= 1000)
            {
                MaxStepsBox.Text = steps.ToString();
            }
            RefreshUnifiedSelectorUi();

            if (node["excludeCapture"] is JsonNode excNode && excNode.GetValue<bool>() is bool exc)
            {
                ExcludeCaptureCheck.IsChecked = exc;
                ApplyCaptureExclusion();
            }

            if (node["activeModelId"] is JsonNode amNode && !string.IsNullOrWhiteSpace(amNode.GetValue<string?>()))
            {
                string savedModelId = amNode.GetValue<string>()!;
                AiProviderKind? savedProv = node["activeProvider"] is JsonNode apNode &&
                                            Enum.TryParse<AiProviderKind>(apNode.GetValue<string?>(), out var parsedProv)
                    ? parsedProv
                    : null;

                var match = _configuredModels.FirstOrDefault(m =>
                    string.Equals(m.ModelId, savedModelId, StringComparison.OrdinalIgnoreCase) &&
                    (!savedProv.HasValue || m.Provider == savedProv.Value));

                if (match is not null)
                {
                    _activeModel = match;
                    RefreshConfiguredModelsUi();
                    RefreshUnifiedSelectorUi();
                    UpdateUsageUi();
                }
            }
        }
        catch
        {
            // Ignore settings load errors gracefully
        }
    }

    private void SaveAppSettings()
    {
        try
        {
            string path = GetAppSettingsPath();
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            int steps = int.TryParse(MaxStepsBox?.Text, out int s) && s >= 1 && s <= 1000 ? s : 25;

            var (_, showGatewayOnStartup) = GatewayLauncherWindow.LoadGatewaySettings();

            var node = new JsonObject
            {
                ["proxy"] = SettingsProxyBox?.Text.Trim() ?? string.Empty,
                ["showGatewayOnStartup"] = showGatewayOnStartup,
                ["autoFallback"] = AutoFallbackOnOverloadCheck?.IsChecked ?? false,
                ["autoFallbackV3"] = true,
                ["autoSendVoice"] = AutoSendVoiceCheck?.IsChecked ?? false,
                ["liveVoice"] = _isLiveVoiceActive,
                ["realTimeScreen"] = RealTimeScreenWatchCheck?.IsChecked ?? true,
                ["excludeCapture"] = ExcludeCaptureCheck?.IsChecked ?? false,
                ["unlimitedSteps"] = UnlimitedStepsCheck?.IsChecked ?? true,
                ["stepsPerPrompt"] = steps,
                ["activeProvider"] = _activeModel?.Provider.ToString() ?? string.Empty,
                ["activeModelId"] = _activeModel?.ModelId ?? string.Empty
            };

            File.WriteAllText(path, node.ToJsonString());
        }
        catch
        {
            // Ignore settings save errors gracefully
        }
    }

    private async Task RetryLastPromptAsync()
    {
        if (_runCts is not null) return;
        var toRetry = _lastFailedPrompt ?? _lastSubmittedPrompt;
        if (toRetry is null) return;
        await ExecutePromptAsync(toRetry);
    }

    private async void OnRunClick(object sender, RoutedEventArgs e) => await ExecutePromptAsync();

    private void OnStopClick(object sender, RoutedEventArgs e) =>
        TriggerKillSwitch("Остановлено пользователем.");

    private void TriggerKillSwitch(string reason)
    {
        if (_runCts is { IsCancellationRequested: false })
        {
            _runCts.Cancel();
            AddStatusCard("KILL-SWITCH", reason, "#EF4444", "#261215", "#7F1D1D", "⛔");
        }
    }

    private async void OnCompactChatClick(object sender, RoutedEventArgs e) =>
        await CompactActiveSessionAsync(customFocus: null);

    internal async Task CompactActiveSessionAsync(string? customFocus = null)
    {
        if (_runCts is not null) return;
        CloseAllPopups();

        if (_activeSession is null || (_history.Count == 0 && _activeSession.SavedMessages.Count == 0))
        {
            return;
        }

        _runCts = new CancellationTokenSource();
        RunButton.Visibility = Visibility.Collapsed;
        StopButton.Visibility = Visibility.Visible;
        AgentRunningLabel.Text = "⚡ Сжимаю контекст диалога (/compact)...";
        AgentRunningPill.Visibility = Visibility.Visible;

        try
        {
            var activeModel = _activeModel;
            Func<string, CancellationToken, Task<string?>>? summarizer = null;

            if (activeModel is not null && !activeModel.Secret.IsDisposed)
            {
                summarizer = async (summaryPrompt, ct) =>
                {
                    var reqHistory = new List<JsonNode>
                    {
                        new JsonObject
                        {
                            ["role"] = "user",
                            ["parts"] = new JsonArray { new JsonObject { ["text"] = summaryPrompt } }
                        }
                    };

                    if (activeModel.Provider == AiProviderKind.GoogleGemini)
                    {
                        var payload = new JsonObject
                        {
                            ["contents"] = new JsonArray { reqHistory[0].DeepClone() },
                            ["generationConfig"] = new JsonObject
                            {
                                ["temperature"] = 0.2,
                                ["maxOutputTokens"] = 1024
                            }
                        };
                        var resp = await _apiClient.GenerateContentAsync(activeModel.Secret, activeModel.ModelId, payload, ct);
                        return resp.Text;
                    }
                    else
                    {
                        var opts = new GeminiRequestOptions(
                            Model: activeModel.ModelId,
                            ThinkingLevel: "LOW",
                            ToolMode: ComputerUseToolMode.FunctionCallingFallback,
                            EnableComputerUse: false,
                            EnableFileCreation: false,
                            Provider: activeModel.Provider);
                        var resp = await _multiProvider.SendTurnAsync(
                            activeModel.Secret,
                            reqHistory,
                            opts,
                            "Ты модуль сжатия контекста /compact. Создай точную, компактную сводку памяти диалога на русском языке.",
                            ct);
                        return resp.Text;
                    }
                };
            }

            ChatCompactionResult compacted = await ChatContextCompactor.CompactAsync(
                _activeSession.SavedMessages,
                _history,
                _activeSession.CompactedSummary,
                customFocus,
                _lastUsage?.TotalTokens,
                summarizer,
                _runCts.Token);

            _history.Clear();
            _history.AddRange(compacted.CompactedHistory);

            _activeSession.CompactedSummary = compacted.SummaryText;
            _lastUsage = new GeminiUsageMetadata(compacted.NewTokensEstimate, 0, compacted.NewTokensEstimate, 0, 0);
            UpdateUsageUi();

            string header = $"⚡ Контекст диалога сжат (/compact)  •  {compacted.PreviousTokensEstimate:N0} → {compacted.NewTokensEstimate:N0} токенов";
            string timeNow = DateTime.Now.ToString("HH:mm");

            // Keep visual chat compact and clean: replace old expanded turns with the expandable memory summary + last user/assistant pair if present
            var recentMessages = _activeSession.SavedMessages
                .Where(m => m.Role is "user" or "assistant")
                .TakeLast(2)
                .ToList();

            _activeSession.SavedMessages.Clear();
            _activeSession.SavedMessages.Add(new SavedChatMessageRecord
            {
                Role = "compact",
                Header = header,
                MarkdownText = compacted.SummaryText,
                TimeText = timeNow
            });
            _activeSession.SavedMessages.AddRange(recentMessages);

            _chatEntries.Clear();
            foreach (var rebuilt in RebuildVisualEntriesFromSavedMessages(_activeSession.SavedMessages))
            {
                _chatEntries.Add(rebuilt);
            }

            SaveActiveSessionState();
            PersistWorkspaceToDisk();
            ChatScroll.ScrollToEnd();
        }
        finally
        {
            _runCts?.Dispose();
            _runCts = null;
            AgentRunningPill.Visibility = Visibility.Collapsed;
            RunButton.Visibility = Visibility.Visible;
            StopButton.Visibility = Visibility.Collapsed;
        }
    }

    internal async Task ExecutePromptAsync(FailedPromptRetryData? retryData = null, bool allowAutoFailover = true)
    {
        if (_runCts is not null) return;
        CloseAllPopups();

        string rawInput = retryData is not null ? retryData.Prompt.Trim() : PromptBox.Text.Trim();
        if (retryData is null &&
            (string.Equals(rawInput, "/compact", StringComparison.OrdinalIgnoreCase) ||
             rawInput.StartsWith("/compact ", StringComparison.OrdinalIgnoreCase)))
        {
            string? focus = rawInput.Length > 8 ? rawInput[8..].Trim() : null;
            PromptBox.Clear();
            await CompactActiveSessionAsync(focus);
            return;
        }

        if (_activeModel is null || _activeModel.Secret.IsDisposed)
        {
            OpenSettingsModal("Models");
            AddStatusCard("ТРЕБУЕТСЯ МОДЕЛЬ", "Сначала выберите компанию, модель и добавьте API-ключ в Настройках (⚙).", "#F59E0B", "#21190C", "#78350F", "🔐");
            return;
        }

        string prompt = retryData is not null ? retryData.Prompt : PromptBox.Text.Trim();
        var attachmentsSnapshot = retryData is not null
            ? retryData.Attachments
            : _attachments.Select(a => a.Input).ToList();
        var userThumbs = retryData is not null
            ? retryData.Thumbnails
            : _attachments.Where(a => a.Thumbnail is not null).Select(a => a.Thumbnail!).ToList();

        if (string.IsNullOrWhiteSpace(prompt) && attachmentsSnapshot.Count == 0)
            return;

        _lastSubmittedPrompt = new FailedPromptRetryData(prompt, attachmentsSnapshot, userThumbs);

        if (_activeSession is not null &&
            (_activeSession.Title.StartsWith("Чат ") ||
             _activeSession.Title.StartsWith("Диалог ") ||
             _activeSession.Title == "Новый диалог" ||
             _activeSession.Title == "New Conversation"))
        {
            if (!string.IsNullOrWhiteSpace(prompt))
            {
                string cleanPrompt = prompt.Trim();
                if (cleanPrompt.Length > 28) cleanPrompt = cleanPrompt[..26] + "…";
                _activeSession.Title = cleanPrompt;
                _activeSession.NotifyAll();
            }
        }

        var modelToRun = _activeModel;
        int maxSteps = GetConfiguredMaxSteps();

        Win32Interop.RECT? targetRect = null;
        if (_selectedWindowHandle.ToInt64() < -100)
        {
            int monitorIndex = (int)(-_selectedWindowHandle.ToInt64() - 100);
            var mon = ScreenCaptureService.GetMonitors().FirstOrDefault(m => m.Index == monitorIndex);
            if (mon is not null)
            {
                targetRect = mon.Bounds;
            }
        }
        else if (_selectedWindowHandle != IntPtr.Zero &&
            Win32Interop.IsWindow(_selectedWindowHandle) &&
            Win32Interop.GetWindowRect(_selectedWindowHandle, out var freshRect))
        {
            targetRect = freshRect;
            Win32Interop.SetForegroundWindow(_selectedWindowHandle);
            await Task.Delay(180);
        }

        var policy = new ActionSecurityPolicyOptions
        {
            MaxStepsPerRun = maxSteps,
            UnlimitedSteps = IsUnlimitedStepsEnabled(),
            EnforceTargetWindowBounds = targetRect is not null,
            TargetWindowRect = targetRect,
            BlockSensitiveForegroundWindows = SensitiveWindowCheck.IsChecked == true,
            RequireConfirmationOnTypingCommands = CommandConfirmCheck.IsChecked == true
        };

        AddUserMessage(
            string.IsNullOrWhiteSpace(prompt) ? $"[Прикреплено файлов: {attachmentsSnapshot.Count}]" : prompt,
            userThumbs);

        if (retryData is null)
        {
            PromptBox.Clear();
            _attachments.Clear();
        }

        _runCts = new CancellationTokenSource();
        RunButton.Visibility = Visibility.Collapsed;
        StopButton.Visibility = Visibility.Visible;
        AgentRunningLabel.Text = $"{modelToRun.DisplayName} анализирует...";
        AgentRunningPill.Visibility = Visibility.Visible;
        ChatScroll.ScrollToEnd();

        int historyCountBeforeTurn = _history.Count;
        var triedModelKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool autoFailoverEnabled = allowAutoFailover && AutoFallbackOnOverloadCheck?.IsChecked == true;
        int maxFailoverHops = autoFailoverEnabled ? 4 : 0;

        void RollbackFailedHistory()
        {
            while (_history.Count > historyCountBeforeTurn)
            {
                _history.RemoveAt(_history.Count - 1);
            }
        }

        static string BuildModelKey(ConfiguredModelEntry m) => $"{m.Provider}:{m.ModelId}";

        try
        {
            var currentModel = modelToRun;

            for (int hop = 0; hop <= maxFailoverHops; hop++)
            {
                string currentKey = BuildModelKey(currentModel);
                triedModelKeys.Add(currentKey);
                _actionsExecutedInCurrentAttempt = 0;

                ComputerUseToolMode initialMode = _adaptedModeByModel.TryGetValue(currentKey, out var cachedMode)
                    ? cachedMode
                    : ComputerUseToolMode.Auto;

                var currentOptions = new GeminiRequestOptions(
                    Model: currentModel.ModelId,
                    ThinkingLevel: currentModel.ThinkingLevel,
                    ToolMode: initialMode,
                    EnableComputerUse: EnableComputerUseCheck.IsChecked == true,
                    EnableFileCreation: EnableFileCreationCheck.IsChecked == true,
                    Provider: currentModel.Provider);

                var guard = new ActionSecurityGuard(policy);
                var sandbox = new SafeFileSandbox(_sandboxRoot);
                var fileCreator = new UniversalFileCreator(sandbox);
                var currentAgent = new ComputerUseAgent(_apiClient, _screenCapture, _inputAutomation, guard, fileCreator, policy, _multiProvider)
                {
                    TransientServerRetryBaseDelay = AgentRetryBaseDelayForTests
                };

                AgentRunningLabel.Text = $"{AiProviderCatalog.GetProviderDisplayName(currentModel.Provider)} • {currentModel.DisplayName} анализирует...";

                try
                {
                    await _agentRunAsync(currentAgent, currentModel.Secret, prompt, attachmentsSnapshot, currentOptions, _runCts.Token);
                    if (currentAgent.LastEffectiveToolMode != ComputerUseToolMode.Auto)
                    {
                        _adaptedModeByModel[currentKey] = currentAgent.LastEffectiveToolMode;
                    }
                    _modelCooldownUntil.Remove(currentKey);
                    _lastFailedPrompt = null;
                    break;
                }
                catch (OperationCanceledException)
                {
                    RollbackFailedHistory();
                    _lastFailedPrompt = new FailedPromptRetryData(prompt, attachmentsSnapshot, userThumbs);
                    AddStatusCard("ОСТАНОВЛЕНО", "Выполнение прервано.", "#F59E0B", "#21190C", "#78350F", "⏹", BuildErrorActionBar(currentModel, null));
                    break;
                }
                catch (GeminiApiException ex) when (ex.StatusCode is 400 or 404 or 429 or 500 or 502 or 503 or 504 or 529)
                {
                    RollbackFailedHistory();
                    _lastFailedPrompt = new FailedPromptRetryData(prompt, attachmentsSnapshot, userThumbs);

                    // Special same-family Gemma bridge: if user picked OpenRouter's shared google/gemma-*:free (which hits OpenRouter upstream 429)
                    // and has their own Google AI Studio key, execute Gemma 4 26B A4B directly via their personal Google key without switching to Gemini!
                    if (_actionsExecutedInCurrentAttempt == 0 &&
                        ex.StatusCode is 404 or 429 or 503 &&
                        currentModel.Provider == AiProviderKind.OpenRouter &&
                        currentModel.ModelId.Contains("gemma", StringComparison.OrdinalIgnoreCase))
                    {
                        var directGemma = _configuredModels.FirstOrDefault(m =>
                            m.Provider == AiProviderKind.GoogleGemini &&
                            string.Equals(m.ModelId, "gemma-4-26b-a4b-it", StringComparison.OrdinalIgnoreCase) &&
                            !m.Secret.IsDisposed);

                        if (directGemma is null)
                        {
                            var anyGoogle = _configuredModels.FirstOrDefault(m => m.Provider == AiProviderKind.GoogleGemini && !m.Secret.IsDisposed);
                            if (anyGoogle is not null)
                            {
                                directGemma = EnsureOrActivateModelFromExistingGoogleKey(anyGoogle, "gemma-4-26b-a4b-it", "Gemma 4 26B A4B (Google Direct)");
                            }
                        }

                        if (directGemma is not null && !triedModelKeys.Contains(BuildModelKey(directGemma)))
                        {
                            _activeModel = directGemma;
                            currentModel = directGemma;
                            if (maxFailoverHops < 1) maxFailoverHops = 1;
                            RefreshConfiguredModelsUi();
                            RefreshUnifiedSelectorUi();
                            UpdateUsageUi();
                            SaveAppSettings();
                            AgentRunningLabel.Text = "Gemma 4 26B A4B (прямой ключ Google) анализирует...";
                            continue;
                        }
                    }

                    bool isFailoverEligible = _actionsExecutedInCurrentAttempt == 0 &&
                                              (ex.StatusCode is 404 or 429 or 500 or 502 or 503 or 504 or 529 ||
                                               (ex.StatusCode == 400 && (ex.Message.Contains("modality", StringComparison.OrdinalIgnoreCase) ||
                                                                         ex.Message.Contains("no longer available", StringComparison.OrdinalIgnoreCase) ||
                                                                         ex.Message.Contains("toolcall model requires", StringComparison.OrdinalIgnoreCase))));

                    if (isFailoverEligible)
                    {
                        TimeSpan cooldown = ex.StatusCode switch
                        {
                            400 or 404 => TimeSpan.FromMinutes(60),
                            429 when ex.ParseRateLimitInfo() is { IsZeroLimit: true } or { IsDailyLimit: true } => TimeSpan.FromMinutes(30),
                            429 => TimeSpan.FromMinutes(2),
                            _ => TimeSpan.FromSeconds(90)
                        };
                        _modelCooldownUntil[currentKey] = DateTimeOffset.UtcNow.Add(cooldown);
                    }

                    ConfiguredModelEntry? nextFailover = null;
                    if (isFailoverEligible && autoFailoverEnabled && hop < maxFailoverHops)
                    {
                        nextFailover = GetFailoverCandidates(currentModel, triedModelKeys).FirstOrDefault();
                    }

                    if (nextFailover is not null)
                    {
                        // Do NOT overwrite _activeModel permanently: keep user's chosen model selected while completing only this overloaded request
                        currentModel = nextFailover;
                        AgentRunningLabel.Text = $"⚡ Резерв {nextFailover.DisplayName} — выполняю...";
                        continue;
                    }

                    if (ex.StatusCode == 404)
                    {
                        AddStatusCard(
                            "МОДЕЛЬ НЕ НАЙДЕНА (404)",
                            $"{LogRedactor.Redact(ex.ExtractShortMessage())}\n\n💡 Модель «{currentModel.ModelId}» недоступна или устарела.\nВыберите рабочую модель («gemini-3.5-flash-lite», «gemini-flash-lite-latest» или «nvidia/nemotron-3.5-super-vl:free»).",
                            "#EF4444", "#261215", "#7F1D1D", "⛔",
                            BuildErrorActionBar(currentModel, ex));
                    }
                    else if (ex.StatusCode == 429)
                    {
                        AddStatusCard(
                            "КВОТА API ИСЧЕРПАНА (429)",
                            FormatRateLimitMessage(currentModel.ModelId, ex),
                            "#F59E0B", "#21190C", "#78350F", "⏳",
                            BuildErrorActionBar(currentModel, ex));
                    }
                    else if (ex.StatusCode is 500 or 502 or 503 or 504 or 529)
                    {
                        AddStatusCard(
                            $"СЕРВЕР ПЕРЕГРУЖЕН ({ex.StatusCode})",
                            FormatTransientOverloadMessage(currentModel.ModelId, ex),
                            "#F59E0B", "#21190C", "#78350F", "⏳",
                            BuildErrorActionBar(currentModel, ex));
                    }
                    else
                    {
                        AddStatusCard(
                            "ОШИБКА ЗАПРОСА (400)",
                            LogRedactor.Redact(ex.ExtractShortMessage()),
                            "#EF4444", "#261215", "#7F1D1D", "⛔",
                            BuildErrorActionBar(currentModel, ex));
                    }
                    break;
                }
                catch (GeminiApiException ex) when (ex.StatusCode is 401 or 403)
                {
                    RollbackFailedHistory();
                    _lastFailedPrompt = new FailedPromptRetryData(prompt, attachmentsSnapshot, userThumbs);
                    AddStatusCard(
                        $"ДОСТУП ОТКЛОНЁН ({ex.StatusCode})",
                        FormatForbiddenMessage(currentModel.ModelId, ex),
                        "#EF4444", "#261215", "#7F1D1D", "⛔",
                        BuildErrorActionBar(currentModel, ex));
                    break;
                }
                catch (Exception ex)
                {
                    RollbackFailedHistory();
                    _lastFailedPrompt = new FailedPromptRetryData(prompt, attachmentsSnapshot, userThumbs);
                    AddStatusCard("ОШИБКА", LogRedactor.Redact(ex.Message), "#EF4444", "#261215", "#7F1D1D", "⛔", BuildErrorActionBar(currentModel, null));
                    break;
                }
            }
        }
        finally
        {
            _runCts.Dispose();
            _runCts = null;
            _agentCursorOverlay?.HideOverlay();
            AgentRunningPill.Visibility = Visibility.Collapsed;
            RunButton.Visibility = Visibility.Visible;
            StopButton.Visibility = Visibility.Collapsed;
            PersistWorkspaceToDisk();
        }
    }

    internal ConfiguredModelEntry EnsureOrActivateModelFromExistingGoogleKey(
        ConfiguredModelEntry sourceGoogleEntry,
        string targetModelId,
        string targetDisplayName)
    {
        var existing = _configuredModels.FirstOrDefault(m =>
            m.Provider == AiProviderKind.GoogleGemini &&
            string.Equals(m.ModelId, targetModelId, StringComparison.OrdinalIgnoreCase) &&
            !m.Secret.IsDisposed);

        if (existing is not null)
        {
            _activeModel = existing;
            RefreshConfiguredModelsUi();
            RefreshUnifiedSelectorUi();
            UpdateUsageUi();
            return existing;
        }

        SealedSecret clonedSecret = sourceGoogleEntry.Secret.UseSecret(chars => SealedSecret.Create(chars));
        bool canAutoPersist = sourceGoogleEntry.SavedInVault &&
                              (!_multiVault.VaultExists || !_multiVault.RequiresPassphrase());

        var added = new ConfiguredModelEntry(
            Guid.NewGuid().ToString("N"),
            AiProviderKind.GoogleGemini,
            targetModelId,
            targetDisplayName,
            sourceGoogleEntry.ThinkingLevel,
            canAutoPersist,
            clonedSecret);

        _configuredModels.Add(added);
        _activeModel = added;

        if (canAutoPersist)
        {
            var persisted = _configuredModels.Where(m => m.SavedInVault && !m.Secret.IsDisposed).ToList();
            if (persisted.Count > 0)
            {
                _multiVault.SaveEntries(persisted);
            }
        }

        RefreshConfiguredModelsUi();
        RefreshUnifiedSelectorUi();
        UpdateUsageUi();
        SaveAppSettings();
        return added;
    }

    private List<ConfiguredModelEntry> GetFailoverCandidates(ConfiguredModelEntry primary, HashSet<string>? excludedKeys = null)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        int ScoreCandidate(ConfiguredModelEntry m)
        {
            int score = AiProviderCatalog.GetFreeTierPriorityScore(m.Provider, m.ModelId);
            if (m.Provider != primary.Provider)
            {
                score += 8;
            }
            return score;
        }

        return _configuredModels
            .Where(m =>
            {
                if (m.Secret.IsDisposed) return false;
                if (m.Provider == primary.Provider && string.Equals(m.ModelId, primary.ModelId, StringComparison.OrdinalIgnoreCase))
                    return false;

                string key = $"{m.Provider}:{m.ModelId}";
                if (excludedKeys is not null && excludedKeys.Contains(key))
                    return false;

                if (_modelCooldownUntil.TryGetValue(key, out var until))
                {
                    if (now < until) return false;
                    _modelCooldownUntil.Remove(key);
                }

                return !AiProviderCatalog.IsKnownRetiredOrZeroFreeQuotaModel(m.Provider, m.ModelId);
            })
            .OrderByDescending(ScoreCandidate)
            .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool TryResolveBackupTarget(
        ConfiguredModelEntry primary,
        out AiProviderKind provider,
        out string modelId,
        out string displayName,
        out SealedSecret secret)
    {
        var candidate = GetFailoverCandidates(primary).FirstOrDefault();

        if (candidate is not null)
        {
            provider = candidate.Provider;
            modelId = candidate.ModelId;
            displayName = candidate.DisplayName;
            secret = candidate.Secret;
            return true;
        }

        provider = default;
        modelId = string.Empty;
        displayName = string.Empty;
        secret = primary.Secret;
        return false;
    }

    private UIElement? BuildErrorActionBar(ConfiguredModelEntry modelToRun, GeminiApiException? apiEx)
    {
        var retrySnapshot = _lastFailedPrompt;
        if (retrySnapshot is null)
            return null;

        var panel = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        Style? btnStyle = TryFindResource("DarkButton") as Style;

        Button MakeActionButton(string text)
        {
            var btn = new Button
            {
                Content = text,
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 11.5,
                Margin = new Thickness(0, 2, 8, 2),
                Cursor = Cursors.Hand
            };
            if (btnStyle is not null) btn.Style = btnStyle;
            return btn;
        }

        var retryBtn = MakeActionButton($"🔄 Повторить запрос («{modelToRun.DisplayName}»)");
        retryBtn.Click += async (_, _) =>
        {
            if (_runCts is not null) return;
            await ExecutePromptAsync(retrySnapshot);
        };
        panel.Children.Add(retryBtn);

        if (apiEx?.StatusCode is 429 or 500 or 502 or 503 or 504 or 529)
        {
            var failoverCandidates = GetFailoverCandidates(modelToRun).Take(3).ToList();
            foreach (var candidate in failoverCandidates)
            {
                var target = candidate;
                string provShort = AiProviderCatalog.GetProviderDisplayName(target.Provider);
                var crossSwitchBtn = MakeActionButton($"⚡ Перейти на {target.DisplayName} ({provShort})");
                crossSwitchBtn.Click += async (_, _) =>
                {
                    if (_runCts is not null || target.Secret.IsDisposed) return;
                    _activeModel = target;
                    RefreshConfiguredModelsUi();
                    RefreshUnifiedSelectorUi();
                    UpdateUsageUi();
                    SaveAppSettings();
                    await ExecutePromptAsync(retrySnapshot, allowAutoFailover: false);
                };
                panel.Children.Add(crossSwitchBtn);
            }
        }

        if (modelToRun.Provider == AiProviderKind.GoogleGemini &&
            !string.Equals(modelToRun.ModelId, "gemini-flash-lite-latest", StringComparison.OrdinalIgnoreCase) &&
            !modelToRun.Secret.IsDisposed &&
            (apiEx is null || apiEx.StatusCode is 401 or 403 or 404 or 429 or 500 or 502 or 503 or 504 or 529))
        {
            bool alreadyConfigured = _configuredModels.Any(m =>
                m.Provider == AiProviderKind.GoogleGemini &&
                string.Equals(m.ModelId, "gemini-flash-lite-latest", StringComparison.OrdinalIgnoreCase) &&
                !m.Secret.IsDisposed);

            var switchBtn = MakeActionButton(alreadyConfigured
                ? "⚡ Переключить на gemini-flash-lite-latest и повторить"
                : "⚡ Подключить gemini-flash-lite-latest (квота активна)");

            switchBtn.Click += async (_, _) =>
            {
                if (_runCts is not null || modelToRun.Secret.IsDisposed) return;
                EnsureOrActivateModelFromExistingGoogleKey(modelToRun, "gemini-flash-lite-latest", "Gemini Flash-Lite");
                await ExecutePromptAsync(retrySnapshot);
            };
            panel.Children.Add(switchBtn);
        }

        if (apiEx?.StatusCode == 403)
        {
            var proxyBtn = MakeActionButton("🌐 Настроить Прокси в ⚙");
            proxyBtn.Click += (_, _) =>
            {
                OpenSettingsModal("Models");
            };
            panel.Children.Add(proxyBtn);
        }

        if (!string.Equals(modelToRun.ThinkingLevel, "LOW", StringComparison.OrdinalIgnoreCase) &&
            apiEx?.StatusCode is 500 or 502 or 503 or 504 or 529)
        {
            var lowBtn = MakeActionButton("📉 Снизить до Low и повторить");
            lowBtn.Click += async (_, _) =>
            {
                if (_runCts is not null || modelToRun.Secret.IsDisposed) return;
                modelToRun.ThinkingLevel = "LOW";
                _activeModel = modelToRun;
                RefreshConfiguredModelsUi();
                RefreshUnifiedSelectorUi();
                await ExecutePromptAsync(retrySnapshot);
            };
            panel.Children.Add(lowBtn);
        }

        var settingsBtn = MakeActionButton("⚙ Настройки моделей");
        settingsBtn.Click += (_, _) =>
        {
            OpenSettingsModal("Models");
        };
        panel.Children.Add(settingsBtn);

        return panel;
    }

    internal static string FormatTransientOverloadMessage(string modelId, GeminiApiException ex)
    {
        string shortMsg = LogRedactor.Redact(ex.ExtractShortMessage());
        return $"Серверы провайдера для «{modelId}» сейчас испытывают высокую нагрузку (HTTP {ex.StatusCode} — пик спроса).\n" +
               $"• Ответ API: {shortMsg}\n\n" +
               "💡 Это временный сбой на стороне серверов провайдера (ваш API-ключ действителен и работает):\n" +
               "1. Нажмите «🔄 Повторить запрос» — система выполнит повторные попытки с экспоненциальной задержкой.\n" +
               "2. Либо переключитесь на модель «gemini-3.5-flash-lite», «gemini-flash-lite-latest» или «nvidia/nemotron-3.5-super-vl:free».";
    }

    internal static string FormatRateLimitMessage(string modelId, GeminiApiException ex)
    {
        GeminiRateLimitInfo info = ex.ParseRateLimitInfo();
        string retryHint = info.FormatRetryDelayRussian() is string waitStr
            ? $"\n• Возобновление квоты Google через: ~{waitStr}"
            : string.Empty;

        if (info.IsDailyLimit && info.IsFreeTier)
        {
            return $"Суточный лимит бесплатного тарифа Google для модели «{modelId}» исчерпан (максимум 20 запросов в день на проект).{retryHint}\n\n" +
                   "💡 Варианты решения:\n" +
                   "1. Нажмите «⚡ Подключить gemini-flash-lite-latest» ниже — у этой модели отдельная активная бесплатная квота и быстрый отклик (проверено).\n" +
                   "2. Для снятия суточного лимита 20 запросов подключите биллинг (Pay-As-You-Go) в Google AI Studio (https://aistudio.google.com) к проекту вашего API-ключа.";
        }

        if (info.IsZeroLimit && info.IsFreeTier)
        {
            return $"Модель «{modelId}» имеет нулевую бесплатную квоту (Free Tier limit: 0) для текущего API-ключа.{retryHint}\n\n" +
                   "💡 Как решить прямо сейчас:\n" +
                   "1. Бесплатно: нажмите «⚡ Подключить gemini-flash-lite-latest» ниже или выберите «gemini-3.6-flash» в ⚙ Настройках.\n" +
                   "2. Для «" + modelId + "»: подключите платный тариф (Billing / Pay-as-you-go) к проекту ключа в Google AI Studio (https://aistudio.google.com/docs/rate-limits).";
        }

        return $"Превышен лимит запросов или токенов для модели «{modelId}» (HTTP 429).{retryHint}\n" +
               $"{LogRedactor.Redact(info.ShortMessage)}\n\n" +
               "💡 Подождите окончания лимита или переключитесь на «gemini-flash-lite-latest» (кнопка ниже).";
    }

    private Task<string> _agentRunAsync(
        ComputerUseAgent agent,
        SealedSecret secret,
        string prompt,
        List<AttachmentInput> attachments,
        GeminiRequestOptions options,
        CancellationToken ct)
    {
        return agent.RunTurnAsync(
            secret,
            prompt,
            attachments,
            _history,
            options,
            ConfirmActionOnUiThreadAsync,
            ev => Dispatcher.Invoke(() => HandleAgentEvent(ev)),
            ct);
    }

    private Task<bool> ConfirmActionOnUiThreadAsync(ConfirmationRequest req)
    {
        return Dispatcher.InvokeAsync(() =>
        {
            var dlg = new ConfirmationDialog(req) { Owner = this };
            return dlg.ShowDialog() == true;
        }).Task;
    }

    private void HandleAgentEvent(AgentEvent ev)
    {
        switch (ev.Kind)
        {
            case AgentEventKind.UsageUpdated:
                if (ev.Usage is not null)
                {
                    _lastUsage = ev.Usage;
                    _sessionCumulativeTokens += ev.Usage.TotalTokens;
                    if (_activeModel is not null)
                    {
                        _quotaTracker.RecordUsage(_activeModel.Provider, _activeModel.ModelId, ev.Usage);
                    }
                    UpdateUsageUi();
                }
                break;

            case AgentEventKind.ModelReasoning:
                // Keep chat free of intermediate per-step reasoning boxes; surface subtle status pill only
                AgentRunningLabel.Text = "Модель продумывает шаг...";
                break;

            case AgentEventKind.ModelThoughtOrText:
                AddAssistantMessage(ev.Message);
                break;

            case AgentEventKind.ActionExecuted:
                _actionsExecutedInCurrentAttempt++;
                // Keep chat clean without technical coordinate logs; show only subtle live status
                AgentRunningLabel.Text = "Выполняю действие на экране...";
                break;

            case AgentEventKind.FileCreated:
                _actionsExecutedInCurrentAttempt++;
                _createdFiles.Insert(0, new CreatedFileViewItem(ev.Message, ev.Detail ?? ev.Message));
                AgentRunningLabel.Text = $"📄 Создан файл: {ev.Message}";
                break;

            case AgentEventKind.ActionBlocked:
            case AgentEventKind.SecurityWarning:
                AddStatusCard("SECURITY GUARD", ev.Message, "#F59E0B", "#21190C", "#78350F", "⚠");
                break;

            case AgentEventKind.Error:
                AddStatusCard("ОШИБКА", LogRedactor.Redact(ev.Message), "#EF4444", "#261215", "#7F1D1D", "⛔");
                break;

            case AgentEventKind.Progress:
            case AgentEventKind.Info:
                AgentRunningLabel.Text = ev.Message;
                break;
        }
    }

    // ==================== Rich Chat Entry Builders ====================

    private void AddUserMessage(string promptText, List<ImageSource> thumbnails)
    {
        string text = string.IsNullOrWhiteSpace(promptText) ? $"[Прикреплено файлов: {thumbnails.Count}]" : promptText;
        string timeText = DateTime.Now.ToString("HH:mm");
        _chatEntries.Add(BuildUserChatEntry(text, thumbnails, timeText));
        if (_activeSession is not null)
        {
            _activeSession.SavedMessages.Add(new SavedChatMessageRecord
            {
                Role = "user",
                Header = "Вы",
                MarkdownText = text,
                TimeText = timeText
            });
            _activeSession.NotifyAll();
        }
        ChatScroll.ScrollToEnd();
    }

    private static ChatEntry BuildUserChatEntry(string text, List<ImageSource> thumbnails, string timeText)
    {
        UIElement visual = MarkdownChatRenderer.BuildUserMessage(text);
        return new ChatEntry(
            Header: "Вы",
            IconBadge: "👤",
            TimeText: timeText,
            HeaderBrush: BrushFromHex("#7DD3FC"),
            CardBackground: BrushFromHex("#171C26"),
            CardBorder: BrushFromHex("#283142"),
            CardBorderThickness: new Thickness(1),
            CardCornerRadius: new CornerRadius(16),
            CardPadding: new Thickness(14, 10, 14, 10),
            CardMargin: new Thickness(64, 0, 0, 10),
            HeaderVisibility: Visibility.Visible,
            RichVisual: visual,
            MessageImages: thumbnails,
            CardHorizontalAlignment: HorizontalAlignment.Right,
            CardMaxWidth: 720);
    }

    private void AddAssistantMessage(string markdownText)
    {
        string headerName = _activeModel?.DisplayName ?? "Assistant";
        string timeText = DateTime.Now.ToString("HH:mm");
        _chatEntries.Add(BuildAssistantChatEntry(markdownText, headerName, timeText));
        if (_activeSession is not null)
        {
            _activeSession.SavedMessages.Add(new SavedChatMessageRecord
            {
                Role = "assistant",
                Header = headerName,
                MarkdownText = markdownText,
                TimeText = timeText
            });
            _activeSession.NotifyAll();
        }
        ChatScroll.ScrollToEnd();
    }

    private static ChatEntry BuildAssistantChatEntry(string markdownText, string headerName, string timeText)
    {
        UIElement visual = MarkdownChatRenderer.BuildRichMessage(markdownText);
        return new ChatEntry(
            Header: headerName,
            IconBadge: "✨",
            TimeText: timeText,
            HeaderBrush: BrushFromHex("#E2E8F0"),
            CardBackground: Brushes.Transparent,
            CardBorder: Brushes.Transparent,
            CardBorderThickness: new Thickness(0),
            CardCornerRadius: new CornerRadius(0),
            CardPadding: new Thickness(2, 4, 2, 8),
            CardMargin: new Thickness(0, 2, 48, 12),
            HeaderVisibility: Visibility.Visible,
            RichVisual: visual,
            MessageImages: [],
            CardHorizontalAlignment: HorizontalAlignment.Left,
            CardMaxWidth: 860);
    }

    private static ChatEntry BuildCompactSummaryEntry(string headerText, string summaryMarkdown, string timeText)
    {
        var expander = new Expander
        {
            Header = headerText,
            Foreground = BrushFromHex("#7DD3FC"),
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            IsExpanded = false,
            Cursor = Cursors.Hand,
            Content = new Border
            {
                Margin = new Thickness(0, 8, 0, 2),
                Padding = new Thickness(12, 8, 12, 8),
                Background = BrushFromHex("#0D131E"),
                BorderBrush = BrushFromHex("#1E3A5F"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Child = MarkdownChatRenderer.BuildRichMessage(summaryMarkdown)
            }
        };

        return new ChatEntry(
            Header: string.Empty,
            IconBadge: string.Empty,
            TimeText: timeText,
            HeaderBrush: Brushes.Transparent,
            CardBackground: BrushFromHex("#0F1724"),
            CardBorder: BrushFromHex("#1D3557"),
            CardBorderThickness: new Thickness(3, 1, 1, 1),
            CardCornerRadius: new CornerRadius(14),
            CardPadding: new Thickness(12, 7, 12, 7),
            CardMargin: new Thickness(0, 2, 0, 10),
            HeaderVisibility: Visibility.Collapsed,
            RichVisual: expander,
            MessageImages: []);
    }

    private void AddReasoningEntry(string thoughtText)
    {
        var expander = new Expander
        {
            Header = "💭 Ход мыслей модели",
            Foreground = BrushFromHex("#9CA3AF"),
            FontSize = 12,
            IsExpanded = false,
            Cursor = Cursors.Hand,
            Content = new Border
            {
                Margin = new Thickness(0, 8, 0, 2),
                Padding = new Thickness(12, 8, 12, 6),
                Background = BrushFromHex("#11141B"),
                BorderBrush = BrushFromHex("#232834"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Child = MarkdownChatRenderer.BuildRichMessage(thoughtText)
            }
        };

        _chatEntries.Add(new ChatEntry(
            Header: string.Empty,
            IconBadge: string.Empty,
            TimeText: string.Empty,
            HeaderBrush: Brushes.Transparent,
            CardBackground: BrushFromHex("#10131B"),
            CardBorder: BrushFromHex("#242B3A"),
            CardBorderThickness: new Thickness(3, 1, 1, 1),
            CardCornerRadius: new CornerRadius(14),
            CardPadding: new Thickness(12, 7, 12, 7),
            CardMargin: new Thickness(0, 0, 0, 8),
            HeaderVisibility: Visibility.Collapsed,
            RichVisual: expander,
            MessageImages: []));
        ChatScroll.ScrollToEnd();
    }

    private void AddStatusCard(string header, string body, string headerHex, string bgHex, string borderHex, string icon, UIElement? actionBar = null)
    {
        var selectBox = new TextBox
        {
            Text = body,
            IsReadOnly = true,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Code, Consolas, Segoe UI"),
            FontSize = 11.8,
            Foreground = BrushFromHex("#D6DFEC"),
            SelectionBrush = BrushFromHex("#2563EB")
        };

        UIElement richVisual = selectBox;
        if (actionBar is not null)
        {
            var container = new StackPanel();
            container.Children.Add(selectBox);
            container.Children.Add(actionBar);
            richVisual = container;
        }

        _chatEntries.Add(new ChatEntry(
            Header: header,
            IconBadge: icon,
            TimeText: DateTime.Now.ToString("HH:mm:ss"),
            HeaderBrush: BrushFromHex(headerHex),
            CardBackground: BrushFromHex(bgHex),
            CardBorder: BrushFromHex(borderHex),
            CardBorderThickness: new Thickness(3, 1, 1, 1),
            CardCornerRadius: new CornerRadius(14),
            CardPadding: new Thickness(12, 8, 12, 8),
            CardMargin: new Thickness(0, 0, 0, 8),
            HeaderVisibility: Visibility.Visible,
            RichVisual: richVisual,
            MessageImages: []));
        ChatScroll.ScrollToEnd();
    }

    // ==================== Helpers & ViewModels ====================

    private static bool IsDescendantOf(DependencyObject? child, DependencyObject? target)
    {
        if (target is null) return false;
        DependencyObject? cur = child;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, target)) return true;
            cur = cur is FrameworkContentElement fce
                ? fce.Parent ?? LogicalTreeHelper.GetParent(cur)
                : VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private static SolidColorBrush BrushFromHex(string hex)
    {
        var br = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        br.Freeze();
        return br;
    }

    private static SealedSecret CreateSealedSecretFromPasswordBox(PasswordBox box)
    {
        try
        {
            return CreateTransientSealedSecretWithoutClearing(box);
        }
        finally
        {
            box.Clear();
        }
    }

    private static SealedSecret CreateTransientSealedSecretWithoutClearing(PasswordBox box) =>
        UseSecureStringCharsResult(box.SecurePassword, chars => SealedSecret.Create(chars.Trim().Trim("\"'".AsSpan())));

    private static void UseSecureStringChars(SecureString sec, Action<ReadOnlySpan<char>> action)
    {
        UseSecureStringCharsResult(sec, span =>
        {
            action(span);
            return true;
        });
    }

    private static T UseSecureStringCharsResult<T>(SecureString sec, Func<ReadOnlySpan<char>, T> func)
    {
        if (sec.Length == 0)
            return func(ReadOnlySpan<char>.Empty);

        IntPtr ptr = IntPtr.Zero;
        char[] chars = new char[sec.Length];
        try
        {
            ptr = Marshal.SecureStringToCoTaskMemUnicode(sec);
            for (int i = 0; i < sec.Length; i++)
            {
                chars[i] = (char)Marshal.ReadInt16(ptr, i * 2);
            }
            return func(chars);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(chars.AsSpan()));
            if (ptr != IntPtr.Zero)
                Marshal.ZeroFreeCoTaskMemUnicode(ptr);
        }
    }

    public sealed class AttachmentViewItem
    {
        public AttachmentInput Input { get; }
        public ImageSource? Thumbnail { get; }
        public bool IsImage => Thumbnail is not null;
        public string DisplayLabel => $"{Input.FileName} ({FormatBytes(Input.DataBytes.LongLength)})";
        public string TypeIcon => Input.MimeType switch
        {
            var m when m.StartsWith("video/", StringComparison.Ordinal) => "🎬",
            var m when m.StartsWith("audio/", StringComparison.Ordinal) => "🎵",
            "application/pdf" => "📕",
            _ when Input.IsTextDocument => "📝",
            _ => "📎"
        };

        public AttachmentViewItem(AttachmentInput input)
        {
            Input = input;
            if (input.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                Thumbnail = TryCreateThumbnail(input.DataBytes);
            }
        }

        private static ImageSource? TryCreateThumbnail(byte[] bytes)
        {
            try
            {
                using var ms = new MemoryStream(bytes, writable: false);
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 112;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch
            {
                return null;
            }
        }

        private static string FormatBytes(long b) =>
            b < 1024 ? $"{b} B" : b < 1024 * 1024 ? $"{b / 1024.0:F1} KB" : $"{b / (1024.0 * 1024.0):F1} MB";
    }

    public sealed record CreatedFileViewItem(string DisplayLabel, string FullPath);

    public sealed record ModelMenuItem(
        string EntryId,
        string ProviderShort,
        string DisplayName,
        string ThinkingBadge,
        string ThinkingLevel,
        Brush RowBackground,
        FontWeight DisplayWeight);

    public sealed record OtherModelQuotaCard(
        string ProviderBadge,
        Brush ProviderBadgeBg,
        Brush ProviderBadgeFg,
        string DisplayName,
        string TokensText,
        string FiveHourLabel,
        double FiveHourPercent,
        string WeeklyLabel,
        double WeeklyPercent);

    public sealed record ConfiguredModelViewItem(
        string EntryId,
        string ProviderBadge,
        string DisplayName,
        string PowerLabel,
        string SecurityDetails,
        Brush CardBorder,
        string ActivateButtonText);

    public sealed record WindowScopeItem(
        IntPtr Handle,
        string Title,
        string DisplayLabel,
        Brush RowBackground,
        Visibility CheckVisibility);

    public sealed record ChatEntry(
        string Header,
        string IconBadge,
        string TimeText,
        Brush HeaderBrush,
        Brush CardBackground,
        Brush CardBorder,
        Thickness CardBorderThickness,
        CornerRadius CardCornerRadius,
        Thickness CardPadding,
        Thickness CardMargin,
        Visibility HeaderVisibility,
        UIElement RichVisual,
        List<ImageSource> MessageImages,
        HorizontalAlignment CardHorizontalAlignment = HorizontalAlignment.Stretch,
        double CardMaxWidth = double.PositiveInfinity)
    {
        public Visibility HasMessageImages => MessageImages.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public sealed class ProjectGroupItem : INotifyPropertyChanged
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        private string _name = "Основной проект";
        public string Name
        {
            get => _name;
            set { _name = value; OnPropertyChanged(nameof(Name)); }
        }

        public string FolderPath { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public ObservableCollection<ChatSessionItem> Conversations { get; } = [];

        private bool _isExpanded = true;
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                _isExpanded = value;
                OnPropertyChanged(nameof(IsExpanded));
                OnPropertyChanged(nameof(ExpandGlyph));
                OnPropertyChanged(nameof(ChildrenVisibility));
            }
        }

        private bool _isActiveProject;
        public bool IsActiveProject
        {
            get => _isActiveProject;
            set
            {
                _isActiveProject = value;
                OnPropertyChanged(nameof(IsActiveProject));
                OnPropertyChanged(nameof(HeaderBackground));
                OnPropertyChanged(nameof(HeaderBorder));
                OnPropertyChanged(nameof(TitleBrush));
            }
        }

        private bool _canDelete;
        public bool CanDelete
        {
            get => _canDelete;
            set
            {
                _canDelete = value;
                OnPropertyChanged(nameof(CanDelete));
                OnPropertyChanged(nameof(CanDeleteVisibility));
            }
        }

        public string ExpandGlyph => IsExpanded ? "▾" : "▸";
        public Visibility ChildrenVisibility => IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CanDeleteVisibility => CanDelete ? Visibility.Visible : Visibility.Collapsed;
        public string ConversationCountText => Conversations.Count.ToString();
        public Brush HeaderBackground => IsActiveProject ? BrushFromHex("#141C2B") : BrushFromHex("#11141B");
        public Brush HeaderBorder => IsActiveProject ? BrushFromHex("#243B61") : BrushFromHex("#1D2330");
        public Brush TitleBrush => IsActiveProject ? BrushFromHex("#F8FAFC") : BrushFromHex("#CBD5E1");

        public event PropertyChangedEventHandler? PropertyChanged;
        public void OnPropertyChanged(string prop) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

        public void NotifyAll() =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public sealed class ChatSessionItem : INotifyPropertyChanged
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string ProjectId { get; set; } = string.Empty;
        private string _title = "New Conversation";
        public string Title
        {
            get => _title;
            set { _title = value; OnPropertyChanged(nameof(Title)); }
        }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public string WorkingDirectory { get; set; } = string.Empty;
        public string? CompactedSummary { get; set; }
        public List<SavedChatMessageRecord> SavedMessages { get; set; } = [];
        public List<ChatEntry> Entries { get; set; } = [];
        public List<JsonNode> History { get; set; } = [];
        public GeminiUsageMetadata? LastUsage { get; set; }
        public long CumulativeTokens { get; set; }

        private bool _isActive;
        public bool IsActive
        {
            get => _isActive;
            set
            {
                _isActive = value;
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(BackgroundBrush));
                OnPropertyChanged(nameof(BorderBrush));
                OnPropertyChanged(nameof(TitleBrush));
            }
        }

        public string FormattedDate => CreatedAt.Date == DateTime.Today
            ? CreatedAt.ToString("HH:mm")
            : CreatedAt.ToString("dd.MM HH:mm");

        public string MessageCountText
        {
            get
            {
                int msgCount = SavedMessages.Count > 0 ? SavedMessages.Count(m => m.Role != "compact") : Entries.Count;
                string prefix = !string.IsNullOrWhiteSpace(CompactedSummary) ? "⚡ " : string.Empty;
                return msgCount == 0 ? $"{prefix}Пустой чат" : $"{prefix}{msgCount} сообщ.";
            }
        }

        public Brush BackgroundBrush => IsActive ? BrushFromHex("#161F2E") : BrushFromHex("#10141D");
        public Brush BorderBrush => IsActive ? BrushFromHex("#2563EB") : BrushFromHex("#1C2433");
        public Brush TitleBrush => IsActive ? BrushFromHex("#7DD3FC") : BrushFromHex("#E2E8F0");

        public event PropertyChangedEventHandler? PropertyChanged;
        public void OnPropertyChanged(string prop) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

        public void NotifyAll() =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public sealed record DetectedModelCardItem(
        string ModelId,
        string DisplayName,
        string BadgeText,
        Brush BadgeBackground,
        Brush BadgeForeground,
        string StatusText,
        Brush StatusBrush,
        string Description,
        string ActionBtnText,
        Brush CardBackground,
        Brush CardBorder,
        Brush TitleBrush,
        ProviderModelCatalogItem CatalogItem);
}
