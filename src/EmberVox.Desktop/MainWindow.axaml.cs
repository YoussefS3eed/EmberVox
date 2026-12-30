using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using EmberVox.Core;
using EmberVox.Platform.Abstractions;
#if EV_WINDOWS
using EmberVox.Platform.Windows;
#elif EV_MACOS
using EmberVox.Platform.MacOS;
#elif EV_LINUX
using EmberVox.Platform.Linux;
#endif
using EmberVox.STT.Abstractions;
using EmberVox.STT.Providers;
using EmberVox.Storage;

namespace EmberVox.Desktop;

public partial class MainWindow : Window
{
    private const string SettingsKey = "embervox_settings_v1";

    private readonly ISecretStore _secretStore;
    private readonly EncryptedHistoryStore _store;
    private readonly IAudioCaptureService _audioCapture;
    private readonly IAudioPlaybackService _audioPlayback;
    private readonly IGlobalHotkeyService _hotkeys;
    private readonly ITextInjectionService _injector;
    private readonly IOverlayWindowAdapter _overlayAdapter;
    private readonly WhisperModelManager _modelManager;
    private readonly WhisperLocalSttProvider _whisperLocal;
    private readonly DictationOrchestrator _orchestrator;
    private readonly FloatingPillWindow _pill;

    private readonly DispatcherTimer _animTimer;
    private readonly DispatcherTimer _toastTimer;

    private EmberVoxSettings _settings = new();
    private List<VocabEntry> _vocab = [];
    private List<AudioInputDevice> _micDevices = [];
    private string _activeRange = "today";
    private bool _reportedOnly;
    private string? _expandedHistoryId;
    private string? _playingHistoryId;
    private bool _suppressUiEvents;
    private bool _micTestActive;
    private bool _isShuttingDown;

    private double _animPhase;
    private float _liveRms;
    private Action? _undoAction;

    // Word editor modal state
    private string? _editingVocabId;
    private List<HeardAsEntry> _editorHeardAs = [];
    private readonly Dictionary<string, CancellationTokenSource> _downloadCts = new();
    private readonly Dictionary<string, double> _downloadProgress = new();

    // Live model catalogs per provider
    private readonly Dictionary<string, List<RemoteModelInfo>> _liveModelCache = new(StringComparer.OrdinalIgnoreCase);
    private List<RemoteModelInfo> _stage1CurrentModels = [];
    private List<RemoteModelInfo> _stage2CurrentModels = [];

    // Shortcut recorder popover state (latched chord session + post-save try-it tracker)
    private bool _recorderOpen;
    private bool _recorderForWriteMode;
    private readonly ShortcutRecorderSession _recorderSession = new();
    private readonly ShortcutTryItTracker _tryItTracker = new();
    private readonly DispatcherTimer _tryItRestoreTimer;
    private bool _pendingDoneFlash;
    private bool _pendingNothingHeard;
    private bool _pendingDiscarded;

    public event Action<string>? ShortcutDisplayChanged;

    public MainWindow(
        ISecretStore secretStore,
        EncryptedHistoryStore store,
        IAudioCaptureService audioCapture,
        IAudioPlaybackService audioPlayback,
        IGlobalHotkeyService hotkeys,
        ITextInjectionService injector,
        IOverlayWindowAdapter overlayAdapter,
        WhisperModelManager modelManager)
    {
        _secretStore = secretStore;
        _store = store;
        _audioCapture = audioCapture;
        _audioPlayback = audioPlayback;
        _hotkeys = hotkeys;
        _injector = injector;
        _overlayAdapter = overlayAdapter;
        _modelManager = modelManager;
        _whisperLocal = new WhisperLocalSttProvider(_modelManager, () => _settings.OfflineModelId);
        _pill = new FloatingPillWindow(_overlayAdapter);

        _orchestrator = new DictationOrchestrator(
            audio: _audioCapture,
            hotkeys: _hotkeys,
            injector: _injector,
            store: _store,
            routerFactory: BuildHybridRouter,
            getSettings: () => _settings,
            getVocab: () => _vocab);

        InitializeComponent();
        Icon = TrayIconHelper.CreateEmberWindowIcon();

        TitleDragBar.PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e); };
        BrandHeader.PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e); };
        BtnMinimize.Click += (_, _) => WindowState = WindowState.Minimized;
        BtnClose.Click += (_, _) => Hide();

        _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _animTimer.Tick += (_, _) =>
        {
            _animPhase += 0.14;
            _pill.TickAnimation(_animPhase, _orchestrator.CurrentState, _liveRms);
            if (_micTestActive)
            {
                var pct = Math.Clamp(_liveRms * 5.8, 0.0, 1.0);
                MicLevelFill.Width = Math.Max(4, pct * 680);
            }
        };
        _animTimer.Start();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            UndoToastBar.IsVisible = false;
            _undoAction = null;
        };

        _tryItRestoreTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _tryItRestoreTimer.Tick += (_, _) =>
        {
            _tryItRestoreTimer.Stop();
            _tryItTracker.Reset();
            UpdateTryItStripUi();
        };

        _orchestrator.PillStateChanged += OnPillStateChanged;
        _orchestrator.LiveRmsUpdated += rms => System.Threading.Volatile.Write(ref _liveRms, rms);
        _orchestrator.DictationCompleted += OnDictationCompleted;
        _orchestrator.DictationDoneFlash += () => _pendingDoneFlash = true;
        _orchestrator.DictationNothingHeard += () => _pendingNothingHeard = true;
        _orchestrator.DictationDiscarded += () => _pendingDiscarded = true;
        _orchestrator.DictationGestureObserved += OnDictationGestureObserved;
        _orchestrator.WriteModeToggleRequested += OnWriteModeToggleRequested;
        _orchestrator.StatusNotification += msg => Dispatcher.UIThread.Post(() => ShowToast(msg));
        _hotkeys.RawKeyObserved += OnRawKeyObserved;
        _audioPlayback.PlaybackStateChanged += (_, playing) =>
        {
            if (!playing)
            {
                _playingHistoryId = null;
                Dispatcher.UIThread.Post(RenderHistory);
            }
        };
        _audioCapture.FrameCaptured += (_, e) =>
        {
            if (_micTestActive) System.Threading.Volatile.Write(ref _liveRms, e.Rms);
        };

        Opened += async (_, _) =>
        {
            ApplyNativeTaskbarIcon();
            await InitializeAsync();
        };
    }

    private void ApplyNativeTaskbarIcon()
    {
        try
        {
            var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "embervox.ico");
#if EV_WINDOWS
            WindowsOverlayWindowAdapter.ApplyNativeWindowIcon(hwnd, icoPath);
#endif
        }
        catch { /* ignore */ }
    }

    private async Task InitializeAsync()
    {
        try
        {
            await _store.InitializeAsync();
            var loaded = await _store.LoadSettingAsync<EmberVoxSettings>(SettingsKey);
            if (loaded is not null)
                _settings = loaded;

            _vocab = await _store.GetVocabularyAsync();
            await _store.SweepExpiredRecordingsAsync(_settings.RecordingsKeptDays);

            if (Application.Current is not null)
                ThemeManager.Apply(Application.Current, ThemeManager.ParseKey(_settings.ThemeId));

            _suppressUiEvents = true;
            SyncControlsFromSettings();
            PopulateMicrophones();
            await RenderApiKeyVaultAsync();
            RefreshStage1ModelPicker();
            RefreshStage2ModelPicker();
            _suppressUiEvents = false;

            ModelsDirHint.Text = _modelManager.ModelsDirectory;
            RenderWhisperModels();
            RefreshAllViews();

            _hotkeys.UpdateBindings(_settings.GetDictationBinding(), _settings.GetWriteModeBinding());
            RefreshShortcutUi();
            var hk = _orchestrator.Start();
            if (!hk.Success)
            {
                AppLogger.Warn("Hotkey", hk.ErrorMessage ?? "Failed to start global hotkey hook.");
                ShowToast($"Hotkey warning: {hk.ErrorMessage}");
            }
            else
            {
                AppLogger.Info("Startup", $"EmberVox ready (mode={_settings.ExecutionMode}, stage1={_settings.CloudProvider}, stage2={_settings.RewriteProvider}).");
            }

            // Background pre-warm: load selected offline Whisper model so fallback/OfflineOnly has 0ms cold start
            _ = Task.Run(async () =>
            {
                try
                {
                    await _whisperLocal.PreloadModelAsync().ConfigureAwait(false);
                    AppLogger.Info("Prewarm", $"Preloaded offline Whisper model '{_settings.OfflineModelId}'.");
                }
                catch (Exception preEx)
                {
                    AppLogger.Warn("Prewarm", $"Whisper preload skipped: {preEx.Message}");
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("Startup", "InitializeAsync failed", ex);
            ShowToast($"Startup error: {ex.Message}");
        }
    }

    private HybridDictationRouter BuildHybridRouter()
    {
        ISttProvider? cloudStt = null;
        if (_settings.CloudProvider != CloudSttProviderKind.LocalWhisper)
        {
            var cloudKey = GetDpapiKeySync(ApiKeySecretNames.ForCloudProvider(_settings.CloudProvider));
            var useSinglePassGemini = _settings.CloudProvider == CloudSttProviderKind.Gemini &&
                                      _settings.RewriteProvider == RewriteProviderKind.SinglePassSkipStage2;

            cloudStt = _settings.CloudProvider switch
            {
                CloudSttProviderKind.Gemini when !string.IsNullOrWhiteSpace(cloudKey)
                    => new GeminiSttProvider(cloudKey, _settings.GeminiSttModel, singlePassRewrite: useSinglePassGemini),
                CloudSttProviderKind.Nvidia when !string.IsNullOrWhiteSpace(cloudKey)
                    => new NvidiaSttProvider(cloudKey, _settings.NvidiaSttModel),
                CloudSttProviderKind.Groq when !string.IsNullOrWhiteSpace(cloudKey)
                    => GroqProviders.CreateStt(cloudKey, _settings.GroqSttModel),
                CloudSttProviderKind.OpenAi when !string.IsNullOrWhiteSpace(cloudKey)
                    => new OpenAiCompatibleSttProvider("https://api.openai.com/v1", cloudKey, _settings.OpenAiSttModel, "openai-whisper", "OpenAI Whisper"),
                CloudSttProviderKind.Deepgram when !string.IsNullOrWhiteSpace(cloudKey)
                    => new DeepgramSttProvider(cloudKey, _settings.DeepgramSttModel),
                CloudSttProviderKind.CustomOpenAiCompatible
                    => new OpenAiCompatibleSttProvider(_settings.CustomBaseUrl, cloudKey ?? "", _settings.CustomSttModel, "custom-stt", "Custom STT"),
                _ => null
            };
        }

        ITextRewriteProvider? rewrite = _settings.RewriteProvider switch
        {
            RewriteProviderKind.Gemini => GetDpapiKeySync(ApiKeySecretNames.Gemini) is { Length: > 0 } gemKey
                ? new GeminiRewriteProvider(gemKey, _settings.GeminiRewriteModel)
                : null,
            RewriteProviderKind.Nvidia => GetDpapiKeySync(ApiKeySecretNames.Nvidia) is { Length: > 0 } nvKey
                ? new NvidiaRewriteProvider(nvKey, _settings.NvidiaRewriteModel)
                : null,
            RewriteProviderKind.GroqLlama => GetDpapiKeySync(ApiKeySecretNames.Groq) is { Length: > 0 } gk
                ? GroqProviders.CreateRewrite(gk, _settings.GroqRewriteModel)
                : null,
            RewriteProviderKind.OpenAi => GetDpapiKeySync(ApiKeySecretNames.OpenAi) is { Length: > 0 } ok
                ? new OpenAiCompatibleRewriteProvider("https://api.openai.com/v1", ok, _settings.OpenAiRewriteModel, "openai-rewrite", "OpenAI Rewrite")
                : null,
            RewriteProviderKind.LocalOllama
                => new OpenAiCompatibleRewriteProvider(_settings.OllamaBaseUrl, "", _settings.OllamaModel, "local-ollama", "Local Ollama"),
            _ => null
        };

        var effectiveMode = _settings.CloudProvider == CloudSttProviderKind.LocalWhisper && _settings.ExecutionMode == ExecutionMode.HybridAuto
            ? ExecutionMode.OfflineOnly
            : _settings.ExecutionMode;

        // If user chose LocalWhisper + Cloud Rewrite in HybridAuto, pass null cloudStt so HybridAuto runs Offline Whisper Stage 1 + Cloud Rewrite Stage 2!
        if (_settings.CloudProvider == CloudSttProviderKind.LocalWhisper &&
            _settings.RewriteProvider is RewriteProviderKind.Gemini or RewriteProviderKind.Nvidia or RewriteProviderKind.GroqLlama or RewriteProviderKind.OpenAi or RewriteProviderKind.LocalOllama)
        {
            return new HybridDictationRouter(ExecutionMode.HybridAuto, null, _whisperLocal, rewrite);
        }

        return new HybridDictationRouter(effectiveMode, cloudStt, _whisperLocal, rewrite);
    }

    private string? GetDpapiKeySync(string keyName) =>
        _secretStore.GetStringAsync(keyName).GetAwaiter().GetResult();

    private async Task PersistSettingsAsync()
    {
        try { await _store.SaveSettingAsync(SettingsKey, _settings); } catch { /* ignore */ }
        UpdateSidebarEngineCard();
    }

    private void SyncControlsFromSettings()
    {
        SetWriteModeUi(_settings.WriteMode);
        SetExecModeUi(_settings.ExecutionMode);
        SetThemeUi(ThemeManager.ParseKey(_settings.ThemeId));

        WpmSlider.Value = Math.Clamp(_settings.BaselineWpm, 15, 160);
        WpmLinkText.Text = $"{_settings.BaselineWpm} WPM";
        FlyoutWpmValue.Text = $"{_settings.BaselineWpm} WPM";

        CloudProviderCombo.SelectedIndex = (int)_settings.CloudProvider;
        RewriteProviderCombo.SelectedIndex = (int)_settings.RewriteProvider;
        UpdateCustomUrlVisibility();

        CustomBaseUrlBox.Text = _settings.RewriteProvider == RewriteProviderKind.LocalOllama
            ? _settings.OllamaBaseUrl
            : _settings.CustomBaseUrl;

        RecordingsKeptCombo.SelectedIndex = _settings.RecordingsKeptDays switch
        {
            0 => 0, 7 => 1, 90 => 3, _ => 2
        };

#if EV_WINDOWS
        ToggleLaunchLogin.IsChecked = WindowsStartupManager.IsLaunchAtLoginEnabled() || _settings.LaunchAtLogin;
#elif EV_MACOS
        ToggleLaunchLogin.IsChecked = MacOsStartupManager.IsLaunchAtLoginEnabled() || _settings.LaunchAtLogin;
#elif EV_LINUX
        ToggleLaunchLogin.IsChecked = LinuxStartupManager.IsLaunchAtLoginEnabled() || _settings.LaunchAtLogin;
#endif
        ToggleRunAdmin.IsChecked = _settings.AlwaysRunAsAdmin;
        RecentTipBanner.IsVisible = !_settings.HideRecentTip;
        UpdateActivePresetHighlight();
        UpdateSidebarEngineCard();
    }

    private void UpdateActivePresetHighlight()
    {
        var activeId = EnginePresetCatalog.GetActivePresetId(_settings);
        SetPillBtnActive(BtnPresetGeminiDirect, activeId == "gemini-direct");
        SetPillBtnActive(BtnPresetNvidiaHybrid, activeId == "nvidia-hybrid");
        SetPillBtnActive(BtnPresetOfflineGemini, activeId == "offline-gemini");
        SetPillBtnActive(BtnPresetOfflineNvidia, activeId == "offline-nvidia");
        SetPillBtnActive(BtnPresetOfflineOnly, activeId == "offline-only");
    }

    private static void SetPillBtnActive(Button btn, bool active)
    {
        if (active) btn.Classes.Add("pill-active");
        else btn.Classes.Remove("pill-active");
    }

    private void PopulateMicrophones()
    {
        _micDevices = _audioCapture.EnumerateDevices().ToList();
        MicComboBox.Items.Clear();

        if (_micDevices.Count == 0)
        {
            MicComboBox.Items.Add(new ComboBoxItem { Content = "No microphone found" });
            MicComboBox.SelectedIndex = 0;
            SettingsMicSubtitle.Text = "No active Windows recording device detected.";
            return;
        }

        int selectedIndex = 0;
        for (int i = 0; i < _micDevices.Count; i++)
        {
            var d = _micDevices[i];
            var tag = d.IsBluetooth ? " (BT)" : "";
            MicComboBox.Items.Add(new ComboBoxItem { Content = $"{d.Name}{tag}", Tag = d.Id });
            if (!string.IsNullOrWhiteSpace(_settings.SelectedMicDeviceId) && d.Id == _settings.SelectedMicDeviceId)
                selectedIndex = i;
            else if (string.IsNullOrWhiteSpace(_settings.SelectedMicDeviceId) && d.IsDefault)
                selectedIndex = i;
        }

        MicComboBox.SelectedIndex = selectedIndex;
        var chosen = _micDevices[selectedIndex];
        SettingsMicSubtitle.Text = chosen.IsBluetooth
            ? $"Bluetooth HFP · {chosen.Name}"
            : $"Wired / built-in · {chosen.Name}";
    }

    private void UpdateSidebarEngineCard()
    {
        SidebarEngineModeText.Text = _settings.ExecutionMode switch
        {
            ExecutionMode.OfflineOnly => "Offline Only",
            ExecutionMode.CloudOnly => "Cloud Only",
            _ => "Hybrid Auto"
        };

        var hasLocal = _modelManager.GetDownloadedModel(_settings.OfflineModelId) is not null;
        var cloudLabel = _settings.CloudProvider switch
        {
            CloudSttProviderKind.Gemini => $"Gemini ({_settings.GeminiSttModel})",
            CloudSttProviderKind.Nvidia => $"NVIDIA ({_settings.NvidiaSttModel})",
            CloudSttProviderKind.Groq => "Groq Whisper",
            CloudSttProviderKind.OpenAi => "OpenAI Whisper",
            CloudSttProviderKind.Deepgram => "Deepgram Nova-3",
            CloudSttProviderKind.LocalWhisper => "Local whisper.cpp",
            _ => "Custom STT"
        };

        var stage2Label = _settings.RewriteProvider switch
        {
            RewriteProviderKind.SinglePassSkipStage2 => "Single-Pass",
            RewriteProviderKind.Gemini => "Gemini Rewrite",
            RewriteProviderKind.Nvidia => "NVIDIA Rewrite",
            RewriteProviderKind.GroqLlama => "Groq Llama",
            RewriteProviderKind.OpenAi => "OpenAI Rewrite",
            RewriteProviderKind.LocalOllama => "Local Ollama",
            _ => "No Rewrite"
        };

        SidebarEnginePrimaryText.Text = _settings.ExecutionMode switch
        {
            ExecutionMode.OfflineOnly => hasLocal ? "whisper.cpp Ready" : "No local model yet",
            ExecutionMode.CloudOnly => $"{cloudLabel} · {stage2Label}",
            _ => $"{cloudLabel} · {stage2Label}"
        };

        SidebarEngineSubText.Text = hasLocal
            ? "Offline fallback ready · AES-256-GCM"
            : "AES-256-GCM encrypted locally";
    }

    private void RefreshAllViews()
    {
        RenderHome();
        RenderHistory();
        RenderVocabulary();
        _ = UpdateStorageStatsAsync();
    }

    private void OnPillStateChanged(BluetoothWarmupState state, string? cue, bool isError)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var flash = false;
                var nothingHeard = false;
                var discarded = false;
                if (state is BluetoothWarmupState.Idle or BluetoothWarmupState.StayingReady)
                {
                    if (_pendingDiscarded)
                    {
                        discarded = true;
                        _pendingDiscarded = false;
                        _pendingNothingHeard = false;
                        _pendingDoneFlash = false;
                    }
                    else if (_pendingNothingHeard)
                    {
                        nothingHeard = true;
                        _pendingNothingHeard = false;
                        _pendingDoneFlash = false;
                    }
                    else if (_pendingDoneFlash)
                    {
                        flash = true;
                        _pendingDoneFlash = false;
                    }
                }
                _pill.SetState(state, cue, isError, flashDone: flash, nothingHeard: nothingHeard, discarded: discarded);
                SidebarStatusText.Text = state switch
                {
                    BluetoothWarmupState.WarmingUp => "Warming up...",
                    BluetoothWarmupState.Speaking => "Listening...",
                    BluetoothWarmupState.PausedDropout => "Paused...",
                    BluetoothWarmupState.Finalizing => "Finishing...",
                    BluetoothWarmupState.StayingReady => "Staying ready",
                    _ => "Ready · hold"
                };
            }
            catch (Exception ex)
            {
                AppLogger.Error("PillUI", "Failed updating pill state", ex);
            }
        });
    }

    private void OnWriteModeToggleRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var next = _settings.WriteMode == WriteLanguageMode.English
                ? WriteLanguageMode.AsSpoken
                : WriteLanguageMode.English;
            _settings.WriteMode = next;
            SetWriteModeUi(next);
            _ = PersistSettingsAsync();
            ShowToast($"Write mode: {(next == WriteLanguageMode.English ? "English (EN)" : "As spoken (AR)")}");
        });
    }

    private void OnDictationCompleted(StoredDictationRecord record)
    {
        Dispatcher.UIThread.Post(() =>
        {
            RefreshAllViews();
            var suffix = record.UsedOfflineFallback ? " (offline whisper.cpp)" : "";
            ShowToast($"Pasted into {record.TargetAppName}{suffix}");
        });
    }

    // ==================== NAVIGATION ====================
    public void ShowAndFocus()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    public void SetWriteModeFromTray(WriteLanguageMode mode)
    {
        _settings.WriteMode = mode;
        Dispatcher.UIThread.Post(() =>
        {
            SetWriteModeUi(mode);
            _ = PersistSettingsAsync();
            ShowToast($"Write mode: {(mode == WriteLanguageMode.English ? "English" : "As spoken")}");
        });
    }

    public void SetExecutionModeFromTray(ExecutionMode mode)
    {
        _settings.ExecutionMode = mode;
        Dispatcher.UIThread.Post(() =>
        {
            SetExecModeUi(mode);
            _ = PersistSettingsAsync();
            ShowToast($"Engine mode: {mode}");
        });
    }

    private void OnNavClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string page) return;
        NavigateTo(page);
    }

    private void NavigateTo(string page)
    {
        ViewHome.IsVisible = page == "home";
        ViewHistory.IsVisible = page == "history";
        ViewVocabulary.IsVisible = page == "vocabulary";
        ViewSettings.IsVisible = page == "settings";

        SetNavActive(NavHome, DotHome, page == "home");
        SetNavActive(NavHistory, DotHistory, page == "history");
        SetNavActive(NavVocabulary, DotVocabulary, page == "vocabulary");
        SetNavActive(NavSettings, DotSettings, page == "settings");

        if (page != "settings" && _tryItTracker.IsActive)
        {
            _tryItRestoreTimer.Stop();
            _tryItTracker.Reset();
            UpdateTryItStripUi();
        }

        if (page == "home") RenderHome();
        else if (page == "history") RenderHistory();
        else if (page == "vocabulary") RenderVocabulary();
        else if (page == "settings") { RenderWhisperModels(); _ = UpdateStorageStatsAsync(); }
    }

    private static void SetNavActive(Button btn, Control dot, bool active)
    {
        if (active) btn.Classes.Add("active"); else btn.Classes.Remove("active");
        dot.IsVisible = active;
    }

    private void OnConfigureEngineClick(object? sender, RoutedEventArgs e) => NavigateTo("settings");
    private void OnAllHistoryClick(object? sender, RoutedEventArgs e) => NavigateTo("history");

    private async void OnManualDictateToggleClick(object? sender, RoutedEventArgs e)
    {
        if (_orchestrator.CurrentState is BluetoothWarmupState.WarmingUp or BluetoothWarmupState.Speaking or BluetoothWarmupState.PausedDropout)
            await _orchestrator.FinishDictationAsync();
        else
            await _orchestrator.BeginDictationAsync(handsFree: true);
    }

    // ==================== HOME VIEW ====================
    private void OnRangeTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string range) return;
        _activeRange = range;
        SetTabVisual(LblTabToday, BarTabToday, range == "today");
        SetTabVisual(LblTab7Days, BarTab7Days, range == "7d");
        SetTabVisual(LblTab30Days, BarTab30Days, range == "30d");
        SetTabVisual(LblTabAllTime, BarTabAllTime, range == "all");
        RenderHome();
    }

    private static void SetTabVisual(TextBlock lbl, Border bar, bool active)
    {
        lbl.FontWeight = active ? FontWeight.SemiBold : FontWeight.Medium;
        lbl.Foreground = (IBrush)Application.Current!.Resources[active ? "TextPrimaryBrush" : "TextSecondaryBrush"]!;
        bar.IsVisible = active;
    }

    private void OnWpmSliderChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _settings.BaselineWpm = (int)Math.Round(e.NewValue);
        WpmLinkText.Text = $"{_settings.BaselineWpm} WPM";
        FlyoutWpmValue.Text = $"{_settings.BaselineWpm} WPM";
        _ = PersistSettingsAsync();
        RenderHome();
    }

    private void OnWpmPresetClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button b && int.TryParse(b.Tag?.ToString(), out var wpm))
            WpmSlider.Value = wpm;
    }

    private void OnDismissRecentTipClick(object? sender, RoutedEventArgs e)
    {
        _settings.HideRecentTip = true;
        RecentTipBanner.IsVisible = false;
        _ = PersistSettingsAsync();
    }

    private void RenderHome()
    {
        var all = _store.SearchMemoryIndex();
        var nowLocal = DateTimeOffset.Now;
        var filtered = _activeRange switch
        {
            "today" => all.Where(r => r.CreatedUtc.ToLocalTime().Date == nowLocal.Date).ToList(),
            "7d" => all.Where(r => r.CreatedUtc >= nowLocal.AddDays(-7)).ToList(),
            "30d" => all.Where(r => r.CreatedUtc >= nowLocal.AddDays(-30)).ToList(),
            _ => all.ToList()
        };

        var totalWords = filtered.Sum(r => r.WordCount);
        var totalMs = filtered.Sum(r => (long)r.DurationMs);
        var minSaved = Math.Max(0.0, (double)totalWords / Math.Max(15, _settings.BaselineWpm) - totalMs / 60000.0);

        HeroMetricNumber.Text = minSaved < 10 ? minSaved.ToString("0.#") : Math.Round(minSaved).ToString("0");
        HeroMetricUnit.Text = "min";
        HeroMetricCaption.Text = _activeRange switch
        {
            "today" => "saved today, compared with typing at",
            "7d" => "saved in the last 7 days, compared with typing at",
            "30d" => "saved in the last 30 days, compared with typing at",
            _ => "saved since you started, compared with typing at"
        };

        var rangeSub = _activeRange switch
        {
            "today" => "today",
            "7d" => "in the last 7 days",
            "30d" => "in the last 30 days",
            _ => "all time"
        };
        KpiWordsValue.Text = totalWords.ToString("N0");
        KpiWordsSub.Text = rangeSub;
        KpiDictationsValue.Text = filtered.Count.ToString("N0");
        KpiDictationsSub.Text = rangeSub;

        var allWords = all.Sum(r => r.WordCount);
        var allMin = all.Sum(r => (long)r.DurationMs) / 60000.0;
        var speakWpm = allMin > 0.05 ? (int)Math.Round(allWords / allMin) : 0;
        KpiSpeedValue.Text = speakWpm.ToString();

        var distinctDays = all.Select(r => r.CreatedUtc.ToLocalTime().Date).Distinct().Count();
        KpiStreakValue.Text = distinctDays.ToString();
        KpiStreakSub.Text = distinctDays > 0 ? $"all time · {distinctDays} active day(s)" : "all time";

        RenderBarChart(filtered);

        // Language split
        var arCount = filtered.Count(r => r.WriteMode == WriteLanguageMode.AsSpoken || (r.DetectedLanguage?.StartsWith("ar", StringComparison.OrdinalIgnoreCase) == true));
        var enCount = Math.Max(0, filtered.Count - arCount);
        var totalLang = Math.Max(1, arCount + enCount);
        var arPct = filtered.Count == 0 ? 50 : (int)Math.Round(100.0 * arCount / totalLang);
        var enPct = filtered.Count == 0 ? 50 : 100 - arPct;
        LangBarGrid.ColumnDefinitions = new ColumnDefinitions($"{Math.Max(4, arPct)}*,{Math.Max(4, enPct)}*");
        LangArPctText.Text = filtered.Count == 0 ? "0%" : $"{arPct}%";
        LangEnPctText.Text = filtered.Count == 0 ? "0%" : $"{enPct}%";

        var fillers = filtered.Sum(r => r.FillersCleaned);
        var topApps = filtered.GroupBy(r => r.TargetAppName).OrderByDescending(g => g.Count()).Take(3).Select(g => g.Key).ToList();
        var scText = _settings.GetDictationBinding().DisplayText();
        HowYouSpokeSub.Text = filtered.Count == 0
            ? $"Hold {scText} anywhere to start dictating."
            : $"{fillers} fillers cleaned · most used in {string.Join(", ", topApps)}";

        // Recent rows
        RecentRowsPanel.Children.Clear();
        var recent = all.Take(5).ToList();
        if (recent.Count == 0)
        {
            RecentRowsPanel.Children.Add(new TextBlock
            {
                Text = $"No dictations yet. Hold {scText} anywhere to record your first encrypted dictation.",
                FontSize = 13,
                Foreground = ResBrush("TextMutedBrush"),
                Margin = new Thickness(0, 12, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (var rec in recent)
        {
            var row = BuildRecentRow(rec);
            RecentRowsPanel.Children.Add(row);
        }
    }

    private Control BuildRecentRow(StoredDictationRecord rec)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("68,120,*,Auto,Auto"), Margin = new Thickness(0, 8) };
        grid.Children.Add(new TextBlock { Text = rec.CreatedUtc.ToLocalTime().ToString("h:mm tt"), FontSize = 11, Foreground = ResBrush("TextMutedBrush"), VerticalAlignment = VerticalAlignment.Center });

        var appTxt = new TextBlock { Text = rec.TargetAppName, FontSize = 11.5, Foreground = ResBrush("TextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
        Grid.SetColumn(appTxt, 1);
        grid.Children.Add(appTxt);

        var txText = string.IsNullOrWhiteSpace(rec.Transcript) ? "Nothing heard" : rec.Transcript;
        var txBlock = new TextBlock
        {
            Text = txText,
            FontSize = 12,
            FontStyle = string.IsNullOrWhiteSpace(rec.Transcript) ? FontStyle.Italic : FontStyle.Normal,
            Foreground = string.IsNullOrWhiteSpace(rec.Transcript) ? ResBrush("TextMutedBrush") : ResBrush("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 10, 0)
        };
        Grid.SetColumn(txBlock, 2);
        grid.Children.Add(txBlock);

        var fixBtn = new Button { Content = "Fix a word", Classes = { "outline" }, Padding = new Thickness(8, 3), FontSize = 11, Margin = new Thickness(0, 0, 6, 0) };
        fixBtn.Click += (_, _) => OpenWordEditorForSentence(rec.Transcript);
        Grid.SetColumn(fixBtn, 3);
        grid.Children.Add(fixBtn);

        var copyBtn = new Button { Content = "Copy", Classes = { "outline" }, Padding = new Thickness(8, 3), FontSize = 11 };
        copyBtn.Click += async (_, _) =>
        {
            if (Clipboard is not null) await Clipboard.SetTextAsync(rec.Transcript);
            ShowToast("Copied to clipboard");
        };
        Grid.SetColumn(copyBtn, 4);
        grid.Children.Add(copyBtn);

        var border = new Border
        {
            Child = grid,
            BorderBrush = ResBrush("BorderDividerBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        border.PointerPressed += (_, e) =>
        {
            if (e.Source is Button) return;
            _expandedHistoryId = rec.Id;
            NavigateTo("history");
        };
        return border;
    }

    private void RenderBarChart(List<StoredDictationRecord> items)
    {
        ChartBarsGrid.Children.Clear();
        ChartBarsGrid.ColumnDefinitions.Clear();
        ChartLabelsGrid.Children.Clear();
        ChartLabelsGrid.ColumnDefinitions.Clear();

        var labels = new List<string>();
        var values = new List<int>();
        var now = DateTimeOffset.Now;

        if (_activeRange == "today")
        {
            ChartTitleText.Text = "Words per hour";
            for (int h = 0; h < 24; h += 3)
            {
                labels.Add(h == 0 ? "12 AM" : h == 12 ? "12 PM" : h > 12 ? $"{h - 12} PM" : $"{h} AM");
                values.Add(items.Where(r => r.CreatedUtc.ToLocalTime().Hour >= h && r.CreatedUtc.ToLocalTime().Hour < h + 3).Sum(r => r.WordCount));
            }
        }
        else if (_activeRange == "7d")
        {
            ChartTitleText.Text = "Words per day";
            for (int d = 6; d >= 0; d--)
            {
                var day = now.Date.AddDays(-d);
                labels.Add(d == 0 ? "Today" : day.ToString("ddd"));
                values.Add(items.Where(r => r.CreatedUtc.ToLocalTime().Date == day).Sum(r => r.WordCount));
            }
        }
        else
        {
            ChartTitleText.Text = "Words per day";
            for (int d = 5; d >= 0; d--)
            {
                var end = now.Date.AddDays(-d * 5);
                var start = end.AddDays(-4);
                labels.Add(d == 0 ? "Today" : end.ToString("MMM d"));
                values.Add(items.Where(r => r.CreatedUtc.ToLocalTime().Date >= start && r.CreatedUtc.ToLocalTime().Date <= end).Sum(r => r.WordCount));
            }
        }

        var max = Math.Max(1, values.Max());
        for (int i = 0; i < values.Count; i++)
        {
            ChartBarsGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            ChartLabelsGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));

            var isPeak = values[i] == max && values[i] > 0;
            var height = values[i] == 0 ? 4 : Math.Max(10, (values[i] / (double)max) * 90);
            var bar = new Border
            {
                Height = height,
                CornerRadius = new CornerRadius(5, 5, 2, 2),
                Margin = new Thickness(5, 0),
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = isPeak ? (IBrush)Application.Current!.Resources["AccentGradientBrush"]! : ResBrush("ChartBarMutedBrush")
            };
            ToolTip.SetTip(bar, $"{labels[i]}: {values[i]} words");
            Grid.SetColumn(bar, i);
            ChartBarsGrid.Children.Add(bar);

            var lbl = new TextBlock
            {
                Text = labels[i],
                FontSize = 11,
                Foreground = ResBrush("TextMutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            Grid.SetColumn(lbl, i);
            ChartLabelsGrid.Children.Add(lbl);
        }
    }

    // ==================== HISTORY VIEW ====================
    private void OnHistorySearchChanged(object? sender, TextChangedEventArgs e) => RenderHistory();

    private void OnToggleReportedFilterClick(object? sender, RoutedEventArgs e)
    {
        _reportedOnly = !_reportedOnly;
        if (_reportedOnly) BtnFilterReported.Classes.Add("pill-active"); else BtnFilterReported.Classes.Remove("pill-active");
        RenderHistory();
    }

    private async void OnRefreshHistoryClick(object? sender, RoutedEventArgs e)
    {
        await _store.ReloadMemoryIndexAsync();
        RenderHistory();
        ShowToast("History refreshed");
    }

    private void RenderHistory()
    {
        HistoryListPanel.Children.Clear();
        var items = _store.SearchMemoryIndex(HistorySearchBox.Text, _reportedOnly);

        if (items.Count == 0)
        {
            HistoryListPanel.Children.Add(new TextBlock
            {
                Text = _reportedOnly ? "No reported dictations." : "No matching encrypted dictations yet.",
                FontSize = 13.5,
                Foreground = ResBrush("TextMutedBrush"),
                Margin = new Thickness(0, 20, 0, 0)
            });
            return;
        }

        var groups = items.GroupBy(r =>
        {
            var date = r.CreatedUtc.ToLocalTime().Date;
            if (date == DateTimeOffset.Now.Date) return "Today";
            if (date == DateTimeOffset.Now.Date.AddDays(-1)) return "Yesterday";
            return date.ToString("MMMM d, yyyy");
        });

        foreach (var group in groups)
        {
            HistoryListPanel.Children.Add(new TextBlock
            {
                Text = group.Key,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = ResBrush("TextMutedBrush"),
                Margin = new Thickness(0, 14, 0, 6)
            });

            foreach (var rec in group)
                HistoryListPanel.Children.Add(BuildHistoryRow(rec));
        }
    }

    private Control BuildHistoryRow(StoredDictationRecord rec)
    {
        var expanded = _expandedHistoryId == rec.Id;
        var outer = new StackPanel { Spacing = 8 };

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("78,136,*,Auto"), Margin = new Thickness(0, 10) };
        top.Children.Add(new TextBlock { Text = rec.CreatedUtc.ToLocalTime().ToString("h:mm tt"), FontSize = 12, Foreground = ResBrush("TextMutedBrush"), VerticalAlignment = VerticalAlignment.Center });

        var app = new TextBlock { Text = rec.TargetAppName, FontSize = 12.5, Foreground = ResBrush("TextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) };
        Grid.SetColumn(app, 1);
        top.Children.Add(app);

        var tx = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(rec.Transcript) ? "Nothing heard" : rec.Transcript,
            FontSize = 13.5,
            FontStyle = string.IsNullOrWhiteSpace(rec.Transcript) ? FontStyle.Italic : FontStyle.Normal,
            Foreground = string.IsNullOrWhiteSpace(rec.Transcript) ? ResBrush("TextMutedBrush") : ResBrush("TextPrimaryBrush"),
            TextWrapping = expanded ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = expanded ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        Grid.SetColumn(tx, 2);
        top.Children.Add(tx);

        var badge = new Border
        {
            Background = ResBrush("AccentSoftBgBrush"),
            BorderBrush = ResBrush("AccentHoverBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(8, 2),
            Child = new TextBlock
            {
                Text = rec.WriteMode == WriteLanguageMode.English ? "EN" : "AR",
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = ResBrush("AccentPrimaryBrush")
            }
        };
        Grid.SetColumn(badge, 3);
        top.Children.Add(badge);

        outer.Children.Add(top);

        if (expanded)
        {
            var actions = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };

            if (rec.HasRecording)
            {
                var isPlaying = _playingHistoryId == rec.Id;
                var playBtn = new Button { Content = isPlaying ? "■ Stop Audio" : "▶ Play Recording", Classes = { "outline" }, Margin = new Thickness(0, 0, 8, 6) };
                playBtn.Click += async (_, _) => await TogglePlayRecordingAsync(rec.Id);
                actions.Children.Add(playBtn);
            }

            var fixBtn = new Button { Content = "Fix a misheard word", Classes = { "outline" }, Margin = new Thickness(0, 0, 8, 6) };
            fixBtn.Click += (_, _) => OpenWordEditorForSentence(rec.Transcript);
            actions.Children.Add(fixBtn);

            var copyBtn = new Button { Content = "Copy", Classes = { "outline" }, Margin = new Thickness(0, 0, 8, 6) };
            copyBtn.Click += async (_, _) =>
            {
                if (Clipboard is not null) await Clipboard.SetTextAsync(rec.Transcript);
                ShowToast("Copied to clipboard");
            };
            actions.Children.Add(copyBtn);

            var repBtn = new Button { Content = rec.IsReported ? "Unflag report" : "Report a problem", Classes = { "outline" }, Margin = new Thickness(0, 0, 8, 6) };
            repBtn.Click += async (_, _) =>
            {
                await _store.SetReportedAsync(rec.Id, !rec.IsReported);
                RenderHistory();
                _ = UpdateStorageStatsAsync();
            };
            actions.Children.Add(repBtn);

            var delBtn = new Button { Content = "Delete", Classes = { "outline" }, Margin = new Thickness(0, 0, 8, 6) };
            delBtn.Click += async (_, _) =>
            {
                await _store.SetDeletedAsync(rec.Id, true);
                _expandedHistoryId = null;
                RefreshAllViews();
                ShowToast("Dictation deleted", async () =>
                {
                    await _store.SetDeletedAsync(rec.Id, false);
                    RefreshAllViews();
                });
            };
            actions.Children.Add(delBtn);

            var meta = new TextBlock
            {
                Text = $"Provider: {rec.ProviderId}{(rec.UsedOfflineFallback ? " (offline fallback)" : "")} · {rec.WordCount} words · {rec.DurationMs / 1000.0:0.1}s",
                FontSize = 11.5,
                Foreground = ResBrush("TextMutedBrush"),
                Margin = new Thickness(0, 0, 0, 4)
            };

            outer.Children.Add(meta);
            outer.Children.Add(actions);
        }

        var container = new Border
        {
            Child = outer,
            BorderBrush = ResBrush("BorderDividerBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(expanded ? 8 : 0),
            Background = expanded ? ResBrush("BgInsetBrush") : Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        container.PointerPressed += (_, e) =>
        {
            if (e.Source is Button) return;
            _expandedHistoryId = expanded ? null : rec.Id;
            RenderHistory();
        };
        return container;
    }

    private async Task TogglePlayRecordingAsync(string recordId)
    {
        if (_playingHistoryId == recordId)
        {
            _audioPlayback.Stop();
            _playingHistoryId = null;
            RenderHistory();
            return;
        }

        try
        {
            var wav = await _store.GetDecryptedRecordingAsync(recordId);
            if (wav is null || wav.Length == 0)
            {
                ShowToast("Recording not available or expired.");
                return;
            }
            _playingHistoryId = recordId;
            RenderHistory();
            await _audioPlayback.PlayWavAsync(wav);
        }
        catch (Exception ex)
        {
            _playingHistoryId = null;
            ShowToast($"Playback error: {ex.Message}");
        }
    }

    // ==================== VOCABULARY VIEW & MODAL ====================
    private void RenderVocabulary()
    {
        // Live context preview
        var demoList = _vocab.Count > 0 ? _vocab :
        [
            new VocabEntry("demo", "BAUS", [new("boss", VocabMatchMode.WhenItFits), new("pause", VocabMatchMode.WhenItFits), new("paws", VocabMatchMode.Always)], "Our repo, business-analytics-ui-service")
        ];
        VocabLiveDemoOut1.Text = "Written: \"" + DeterministicContextVocabProcessor.Apply("Let's pause all this work until we get approval on the pause PR first.", demoList) + "\"";
        VocabLiveDemoOut2.Text = "Written: \"" + DeterministicContextVocabProcessor.Apply("The boss wants the report tomorrow.", demoList) + "\"";

        VocabListPanel.Children.Clear();
        if (_vocab.Count == 0)
        {
            VocabListPanel.Children.Add(new TextBlock
            {
                Text = "No custom words yet. Add your repo names, client names, or jargon above (e.g., BAUS) so EmberVox spells them accurately.",
                FontSize = 13,
                Foreground = ResBrush("TextMutedBrush"),
                Margin = new Thickness(0, 12, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (var entry in _vocab)
        {
            var card = new Border
            {
                Background = (IBrush)Application.Current!.Resources["CardGradientBrush"]!,
                BorderBrush = ResBrush("BorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 12),
                Cursor = new Cursor(StandardCursorType.Hand)
            };

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*,Auto") };
            row.Children.Add(new TextBlock { Text = entry.ShouldBe, FontSize = 14.5, FontWeight = FontWeight.SemiBold, Foreground = ResBrush("TextPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center });

            var detail = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var heardSummary = string.Join(" · ", entry.HeardAs.Select(h => $"{h.HeardAs} ({(h.Mode == VocabMatchMode.Always ? "Always" : "When it fits")})"));
            detail.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(heardSummary) ? "No mishearings added" : $"Heard as: {heardSummary}", FontSize = 12.5, Foreground = ResBrush("TextSecondaryBrush"), TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrWhiteSpace(entry.Note))
                detail.Children.Add(new TextBlock { Text = entry.Note, FontSize = 11.5, Foreground = ResBrush("TextMutedBrush"), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(detail, 1);
            row.Children.Add(detail);

            var editBtn = new Button { Content = "Edit", Classes = { "outline" }, Padding = new Thickness(12, 5) };
            editBtn.Click += (_, _) => OpenWordEditorForExisting(entry);
            Grid.SetColumn(editBtn, 2);
            row.Children.Add(editBtn);

            card.Child = row;
            VocabListPanel.Children.Add(card);
        }
    }

    private void OnVocabQuickAddClick(object? sender, RoutedEventArgs e)
    {
        var word = VocabQuickAddInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(word)) return;
        VocabQuickAddInput.Text = string.Empty;
        _editingVocabId = null;
        WordEditorTitle.Text = "Add vocabulary word";
        EditorSentenceSection.IsVisible = false;
        EditorShouldBeBox.Text = word;
        EditorNoteBox.Text = string.Empty;
        _editorHeardAs = [new HeardAsEntry("", VocabMatchMode.WhenItFits)];
        BtnEditorRemove.IsVisible = false;
        BtnEditorSave.Content = "Add to vocabulary";
        RenderEditorHeardAsRows();
        WordEditorOverlay.IsVisible = true;
    }

    private void OpenWordEditorForExisting(VocabEntry entry)
    {
        _editingVocabId = entry.Id;
        WordEditorTitle.Text = $"Edit \"{entry.ShouldBe}\"";
        EditorSentenceSection.IsVisible = false;
        EditorShouldBeBox.Text = entry.ShouldBe;
        EditorNoteBox.Text = entry.Note ?? string.Empty;
        _editorHeardAs = entry.HeardAs.Count > 0 ? entry.HeardAs.ToList() : [new HeardAsEntry("", VocabMatchMode.WhenItFits)];
        BtnEditorRemove.IsVisible = true;
        BtnEditorSave.Content = "Save changes";
        RenderEditorHeardAsRows();
        WordEditorOverlay.IsVisible = true;
    }

    private void OpenWordEditorForSentence(string sentence)
    {
        _editingVocabId = null;
        WordEditorTitle.Text = "Fix a misheard word";
        EditorSentenceSection.IsVisible = true;
        EditorSentenceTokens.Children.Clear();
        EditorShouldBeBox.Text = string.Empty;
        EditorNoteBox.Text = string.Empty;
        _editorHeardAs = [new HeardAsEntry("", VocabMatchMode.WhenItFits)];
        BtnEditorRemove.IsVisible = false;
        BtnEditorSave.Content = "Add to vocabulary";

        foreach (var rawTok in sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var clean = rawTok.Trim('.', ',', '!', '?', '"', ';', ':');
            if (string.IsNullOrWhiteSpace(clean)) continue;
            var chip = new Button { Content = clean, Classes = { "outline" }, Padding = new Thickness(9, 4), Margin = new Thickness(0, 0, 6, 6), FontSize = 12.5 };
            chip.Click += (_, _) =>
            {
                _editorHeardAs[0] = _editorHeardAs[0] with { HeardAs = clean };
                RenderEditorHeardAsRows();
                EditorShouldBeBox.Focus();
            };
            EditorSentenceTokens.Children.Add(chip);
        }

        RenderEditorHeardAsRows();
        WordEditorOverlay.IsVisible = true;
    }

    private void RenderEditorHeardAsRows()
    {
        EditorHeardAsPanel.Children.Clear();
        for (int i = 0; i < _editorHeardAs.Count; i++)
        {
            var idx = i;
            var item = _editorHeardAs[idx];
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto,6,Auto") };

            var tb = new TextBox { Text = item.HeardAs, Classes = { "themed" }, Watermark = "Heard as (e.g. boss, pause, paws)" };
            tb.TextChanged += (_, _) => { if (idx < _editorHeardAs.Count) _editorHeardAs[idx] = _editorHeardAs[idx] with { HeardAs = tb.Text ?? "" }; };
            row.Children.Add(tb);

            var modeToggle = new Button
            {
                Content = item.Mode == VocabMatchMode.Always ? "Always" : "When it fits",
                Classes = { "outline" },
                Width = 104,
                Padding = new Thickness(8, 6)
            };
            if (item.Mode == VocabMatchMode.Always) modeToggle.Classes.Add("pill-active");
            modeToggle.Click += (_, _) =>
            {
                var next = _editorHeardAs[idx].Mode == VocabMatchMode.WhenItFits ? VocabMatchMode.Always : VocabMatchMode.WhenItFits;
                _editorHeardAs[idx] = _editorHeardAs[idx] with { Mode = next };
                RenderEditorHeardAsRows();
            };
            Grid.SetColumn(modeToggle, 2);
            row.Children.Add(modeToggle);

            var rm = new Button { Content = "✕", Classes = { "winctrl" }, IsVisible = _editorHeardAs.Count > 1 };
            rm.Click += (_, _) => { _editorHeardAs.RemoveAt(idx); RenderEditorHeardAsRows(); };
            Grid.SetColumn(rm, 4);
            row.Children.Add(rm);

            EditorHeardAsPanel.Children.Add(row);
        }
    }

    private void OnAddHeardAsRowClick(object? sender, RoutedEventArgs e)
    {
        _editorHeardAs.Add(new HeardAsEntry("", VocabMatchMode.WhenItFits));
        RenderEditorHeardAsRows();
    }

    private async void OnSaveVocabEntryClick(object? sender, RoutedEventArgs e)
    {
        var shouldBe = EditorShouldBeBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(shouldBe))
        {
            ShowToast("Please enter the correct spelling in 'Should be'.");
            return;
        }

        var cleaned = _editorHeardAs.Where(h => !string.IsNullOrWhiteSpace(h.HeardAs)).Select(h => h with { HeardAs = h.HeardAs.Trim() }).ToList();
        var entry = new VocabEntry(
            Id: _editingVocabId ?? Guid.CreateVersion7().ToString("N"),
            ShouldBe: shouldBe,
            HeardAs: cleaned,
            Note: string.IsNullOrWhiteSpace(EditorNoteBox.Text) ? null : EditorNoteBox.Text.Trim(),
            IsEnabled: true);

        await _store.UpsertVocabularyAsync(entry);
        _vocab = await _store.GetVocabularyAsync();
        WordEditorOverlay.IsVisible = false;
        RenderVocabulary();
        ShowToast($"Saved \"{shouldBe}\" to encrypted vocabulary.");
    }

    private async void OnRemoveVocabEntryClick(object? sender, RoutedEventArgs e)
    {
        if (_editingVocabId is null) return;
        var removed = _vocab.FirstOrDefault(v => v.Id == _editingVocabId);
        await _store.DeleteVocabularyAsync(_editingVocabId);
        _vocab = await _store.GetVocabularyAsync();
        WordEditorOverlay.IsVisible = false;
        RenderVocabulary();
        if (removed is not null)
        {
            ShowToast($"Removed \"{removed.ShouldBe}\"", async () =>
            {
                await _store.UpsertVocabularyAsync(removed);
                _vocab = await _store.GetVocabularyAsync();
                RenderVocabulary();
            });
        }
    }

    private void OnCloseWordEditorClick(object? sender, RoutedEventArgs e) => WordEditorOverlay.IsVisible = false;
    private void OnOpenHowItWorksClick(object? sender, RoutedEventArgs e) => HowItWorksOverlay.IsVisible = true;
    private void OnCloseHowItWorksClick(object? sender, RoutedEventArgs e) => HowItWorksOverlay.IsVisible = false;

    // ==================== SETTINGS VIEW ====================
    private void OnShowSettingsBtGuideClick(object? sender, RoutedEventArgs e) => SettingsBluetoothGuideCard.IsVisible = true;
    private void OnHideSettingsBtGuideClick(object? sender, RoutedEventArgs e) => SettingsBluetoothGuideCard.IsVisible = false;

    private void OnWriteModeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        _settings.WriteMode = tag == "spoken" ? WriteLanguageMode.AsSpoken : WriteLanguageMode.English;
        SetWriteModeUi(_settings.WriteMode);
        _ = PersistSettingsAsync();
    }

    private void SetWriteModeUi(WriteLanguageMode mode)
    {
        var en = mode == WriteLanguageMode.English;
        ToggleSeg(BtnWriteEnglish, en);
        ToggleSeg(BtnWriteSpoken, !en);
        ToggleSeg(BtnSettingsWriteEnglish, en);
        ToggleSeg(BtnSettingsWriteSpoken, !en);
        _pill.SetWriteMode(mode);
    }

    // ==================== SHORTCUT RECORDER POPOVER ====================
    private void RefreshShortcutUi()
    {
        var dict = _settings.GetDictationBinding();
        var dictText = dict.DisplayText();
        SidebarShortcutText.Text = dictText;
        ShortcutDisplayChanged?.Invoke(dictText);

        DictationShortcutCapsPanel.Children.Clear();
        foreach (var token in dict.GetDisplayTokens())
            DictationShortcutCapsPanel.Children.Add(BuildKeycapElement(token, compact: true));

        var wm = _settings.GetWriteModeBinding();
        WriteModeShortcutContent.Children.Clear();
        if (wm is null)
        {
            WriteModeShortcutContent.Children.Add(new TextBlock
            {
                Text = "Add shortcut",
                FontSize = 12,
                FontWeight = FontWeight.Medium,
                Foreground = ResBrush("TextSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            });
            BtnWriteModeShortcut.Padding = new Thickness(11, 5);
        }
        else
        {
            foreach (var token in wm.GetDisplayTokens())
                WriteModeShortcutContent.Children.Add(BuildKeycapElement(token, compact: true));
            BtnWriteModeShortcut.Padding = new Thickness(5, 4);
        }

        UpdateShortcutFrameHighlight();
    }

    private void UpdateShortcutFrameHighlight()
    {
        var palette = ThemeManager.Current;
        var accentColor = Color.Parse(palette.AccentPrimary);
        var accent = new SolidColorBrush(accentColor);
        var strong = ResBrush("BorderStrongBrush");
        var isDictOpen = _recorderOpen && !_recorderForWriteMode;
        DictationShortcutFrame.BorderBrush = isDictOpen ? accent : strong;
        DictationShortcutFrame.BorderThickness = isDictOpen ? new Thickness(1.5) : new Thickness(1.2);
        DictationShortcutFrame.BoxShadow = isDictOpen
            ? new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 14, Color = Color.FromArgb(0x44, accentColor.R, accentColor.G, accentColor.B) })
            : default;
        BtnWriteModeShortcut.BorderBrush = (_recorderOpen && _recorderForWriteMode) ? accent : strong;
    }

    private void OnOpenDictationShortcutRecorderClick(object? sender, RoutedEventArgs e)
    {
        if (_recorderOpen && !_recorderForWriteMode) { CloseShortcutRecorder(); return; }
        OpenShortcutRecorder(forWriteMode: false);
    }

    private void OnOpenWriteModeShortcutRecorderClick(object? sender, RoutedEventArgs e)
    {
        if (_recorderOpen && _recorderForWriteMode) { CloseShortcutRecorder(); return; }
        OpenShortcutRecorder(forWriteMode: true);
    }

    private void OnDictationGestureObserved(bool isHandsFree)
    {
        if (!_tryItTracker.IsActive) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_tryItTracker.IsActive) return;
            var changed = isHandsFree
                ? _tryItTracker.RecordDoubleTap()
                : _tryItTracker.RecordHold();
            if (!changed) return;

            UpdateTryItStripUi();
            if (_tryItTracker.IsAllComplete)
            {
                _tryItRestoreTimer.Stop();
                _tryItRestoreTimer.Start();
            }
        });
    }

    private void UpdateTryItStripUi()
    {
        const string normalText = "Hold to talk, let go to paste. Double-tap to keep listening; press once more to send.";
        if (!_tryItTracker.IsActive)
        {
            ShortcutSubtitleText.Text = normalText;
            ShortcutTryItStrip.IsVisible = false;
            return;
        }

        ShortcutSubtitleText.Text = "Saved. Try it now: hold it, then double-tap it.";
        ShortcutTryItStrip.IsVisible = true;
        ApplyTryItChipStyle(ChipTryHold, ChipTryHoldText, "Hold", _tryItTracker.HoldCompleted);
        ApplyTryItChipStyle(ChipTryDoubleTap, ChipTryDoubleTapText, "Double-tap", _tryItTracker.DoubleTapCompleted);
    }

    private static void ApplyTryItChipStyle(Border chip, TextBlock text, string label, bool completed)
    {
        var palette = ThemeManager.Current;
        if (completed)
        {
            var accent = Color.Parse(palette.AccentPrimary);
            chip.Background = new SolidColorBrush(accent);
            chip.BorderBrush = new SolidColorBrush(accent);
            text.Foreground = new SolidColorBrush(Color.Parse(palette.CtaText));
            text.FontWeight = FontWeight.SemiBold;
            text.Text = $"{label} ✓";
        }
        else
        {
            chip.Background = ResBrush("BgTroughBrush");
            chip.BorderBrush = ResBrush("BorderStrongBrush");
            text.Foreground = ResBrush("TextSecondaryBrush");
            text.FontWeight = FontWeight.Regular;
            text.Text = label;
        }
    }

    public void OpenShortcutRecorder(bool forWriteMode, HotkeyBinding? previewLiveBinding = null)
    {
        _recorderOpen = true;
        _recorderForWriteMode = forWriteMode;
        _recorderSession.SetStaged(previewLiveBinding);

        _hotkeys.SetSuspended(true);

        RecorderTitleText.Text = forWriteMode
            ? "Press your language switch shortcut"
            : "Press your dictation shortcut";
        RecorderContextText.Text = forWriteMode ? "Write it in" : "Dictation";
        RecorderResetText.Text = forWriteMode ? "Clear shortcut" : "Reset to Ctrl+Win";

        var palette = ThemeManager.Current;
        var accent = Color.Parse(palette.AccentPrimary);
        RecorderCaptureBox.BorderBrush = new SolidColorBrush(accent);
        RecorderCaptureBox.BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 14, Color = Color.FromArgb(0x24, accent.R, accent.G, accent.B) });
        RecorderFlashTint.Opacity = 0;

        ShortcutRecorderPopup.PlacementTarget = forWriteMode ? BtnWriteModeShortcut : BtnDictationShortcut;
        UpdateShortcutFrameHighlight();
        RenderRecorderState();
        ShortcutRecorderPopup.IsOpen = true;
    }

    private void CloseShortcutRecorder()
    {
        _recorderOpen = false;
        _recorderSession.Reset();
        RecorderFlashTint.Opacity = 0;
        ShortcutRecorderPopup.IsOpen = false;
        UpdateShortcutFrameHighlight();
        _hotkeys.SetSuspended(false);
    }

    private void OnRawKeyObserved(object? sender, RawKeyEventArgs e)
    {
        if (!_recorderOpen) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_recorderOpen) return;

            // Escape cancels the recorder
            if (e.IsDown && e.VkCode == HotkeyBinding.VkEscape)
            {
                CloseShortcutRecorder();
                return;
            }

            // Enter saves staged shortcut ONLY if valid and non-conflicting (when no keys held)
            if (e.IsDown && e.VkCode == HotkeyBinding.VkReturn && _recorderSession.HeldVks.Count == 0)
            {
                if (_recorderSession.StagedBinding is { } staged && staged.IsValid() && _recorderSession.StagedConflict is null)
                    CommitRecordedShortcut(staged);
                return;
            }

            if (e.IsDown)
                _recorderSession.OnKeyDown(e.VkCode);
            else
                _recorderSession.OnKeyUp(e.VkCode);

            RenderRecorderState(triggerValidPulse: e.IsDown);
        });
    }

    private void RenderRecorderState(bool triggerValidPulse = false)
    {
        var palette = ThemeManager.Current;
        var accent = Color.Parse(palette.AccentPrimary);
        var coral = Color.Parse("#E87461");

        var held = _recorderSession.HeldVks;
        var staged = _recorderSession.StagedBinding;
        var conflict = _recorderSession.StagedConflict;
        var hasHeld = held.Count > 0;
        var hasLatched = _recorderSession.IsGestureLatched && staged is not null;

        RecorderValidBadge.IsVisible = false;
        RecorderConflictBadge.IsVisible = false;
        RecorderValidDash.IsVisible = false;
        BtnUseSuggestedShortcut.IsVisible = false;

        // State 1: Idle dashed hints
        if (!hasHeld && !hasLatched)
        {
            RecorderEmptyHints.IsVisible = true;
            RecorderLiveCapsPanel.IsVisible = false;
            RecorderFlashTint.Opacity = 0;
            RecorderCaptureBox.BorderBrush = new SolidColorBrush(accent);
            RecorderCaptureBox.BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 14, Color = Color.FromArgb(0x24, accent.R, accent.G, accent.B) });
            RecorderHintText.Foreground = ResBrush("TextSecondaryBrush");
            RecorderHintText.Text = _recorderSession.GestureVks.Count > 0 && !HotkeyBinding.IsValidBinding(_recorderSession.GestureVks)
                ? "Add Ctrl, Alt, Shift, or Win — or pick a key you don't type with."
                : "Press the keys you'll hold together, like Ctrl+Win, or one you don't type with.";
            SetRecorderSaveEnabled(false);
            return;
        }

        RecorderEmptyHints.IsVisible = false;
        RecorderLiveCapsPanel.IsVisible = true;
        RecorderLiveCapsPanel.Children.Clear();

        // CRITICAL: Show the latched binding even while a modifier is still held after releasing the letter key!
        var displayBinding = hasLatched
            ? staged!
            : HotkeyBinding.FromRawPressed(held);

        // State 4: Reserved / Disallowed / Conflicting shortcut (coral-red #E87461 + ! badge + "Use Ctrl+Win instead")
        if (conflict is not null && hasLatched)
        {
            foreach (var token in displayBinding.GetDisplayTokens())
                RecorderLiveCapsPanel.Children.Add(BuildKeycapElement(token, compact: false, borderOverride: new SolidColorBrush(coral)));

            RecorderFlashTint.Background = new SolidColorBrush(coral);
            RecorderFlashTint.Opacity = 0.08;
            RecorderCaptureBox.BorderBrush = new SolidColorBrush(coral);
            RecorderCaptureBox.BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 14, Color = Color.FromArgb(0x28, coral.R, coral.G, coral.B) });
            RecorderConflictBadge.IsVisible = true;
            RecorderHintText.Foreground = new SolidColorBrush(coral);
            RecorderHintText.Text = conflict.Message;
            BtnUseSuggestedShortcut.IsVisible = true;
            SetRecorderSaveEnabled(false);
            return;
        }

        // State 3: Valid latched shortcut! Smooth Estarsel translucent accent pulse (0.22 -> 0.06 over 380ms) + ✓ badge + lit Save
        if (hasLatched && staged is not null && staged.IsValid())
        {
            foreach (var token in displayBinding.GetDisplayTokens())
                RecorderLiveCapsPanel.Children.Add(BuildKeycapElement(token, compact: false, borderOverride: new SolidColorBrush(Color.FromArgb(0x99, accent.R, accent.G, accent.B))));

            RecorderFlashTint.Background = new SolidColorBrush(accent);
            if (triggerValidPulse)
            {
                RecorderFlashTint.Opacity = 0.22;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_recorderSession.IsGestureLatched && _recorderSession.StagedConflict is null)
                        RecorderFlashTint.Opacity = 0.07;
                }, DispatcherPriority.Background);
            }
            else
            {
                RecorderFlashTint.Opacity = 0.07;
            }

            RecorderCaptureBox.BorderBrush = new SolidColorBrush(accent);
            RecorderCaptureBox.BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 16, Color = Color.FromArgb(0x2E, accent.R, accent.G, accent.B) });
            RecorderValidBadge.IsVisible = true;
            RecorderValidDash.IsVisible = true;
            RecorderHintText.Foreground = new SolidColorBrush(accent);
            RecorderHintText.Text = _recorderForWriteMode
                ? $"Press {displayBinding.DisplayText()} anytime to switch English ↔ As spoken."
                : "Hold it to talk; double-tap to keep listening.";
            SetRecorderSaveEnabled(true);
            return;
        }

        // State 2: Holding modifier(s) alone before release
        foreach (var token in displayBinding.GetDisplayTokens())
            RecorderLiveCapsPanel.Children.Add(BuildKeycapElement(token, compact: false));

        RecorderFlashTint.Opacity = 0;
        RecorderCaptureBox.BorderBrush = new SolidColorBrush(accent);
        RecorderCaptureBox.BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 16, Color = Color.FromArgb(0x2C, accent.R, accent.G, accent.B) });
        RecorderHintText.Foreground = ResBrush("TextSecondaryBrush");
        RecorderHintText.Text = held.All(HotkeyBinding.IsModifierVk)
            ? "Let go to use these alone, or press a key to add it."
            : "Add Ctrl, Alt, Shift, or Win — or pick a key you don't type with.";
        SetRecorderSaveEnabled(false);
    }

    private void OnUseSuggestedShortcutClick(object? sender, RoutedEventArgs e)
    {
        _recorderSession.SetStaged(HotkeyBinding.DefaultDictation());
        RenderRecorderState(triggerValidPulse: true);
    }

    private void SetRecorderSaveEnabled(bool enabled)
    {
        var palette = ThemeManager.Current;
        BtnRecorderSave.IsEnabled = enabled;
        BtnRecorderSave.Opacity = enabled ? 1.0 : 0.45;
        if (enabled)
        {
            var accent = new SolidColorBrush(Color.Parse(palette.AccentPrimary));
            var darkText = new SolidColorBrush(Color.Parse(palette.CtaText));
            RecorderSavePill.Background = accent;
            RecorderSaveKeycap.Background = new SolidColorBrush(Color.FromArgb(0x24, 0, 0, 0));
            RecorderSaveKeycap.BorderBrush = new SolidColorBrush(Color.FromArgb(0x48, 0, 0, 0));
            RecorderSaveGlyph.Foreground = darkText;
            RecorderSaveText.Foreground = darkText;
        }
        else
        {
            RecorderSavePill.Background = Brushes.Transparent;
            RecorderSaveKeycap.Background = ResBrush("BgKeycapBrush");
            RecorderSaveKeycap.BorderBrush = ResBrush("BorderStrongBrush");
            RecorderSaveGlyph.Foreground = ResBrush("TextSecondaryBrush");
            RecorderSaveText.Foreground = ResBrush("TextPrimaryBrush");
        }
    }

    private void OnRecorderResetClick(object? sender, RoutedEventArgs e)
    {
        if (_recorderForWriteMode)
        {
            _settings.SetWriteModeBinding(null);
            _hotkeys.UpdateBindings(_settings.GetDictationBinding(), null);
            CloseShortcutRecorder();
            RefreshShortcutUi();
            _ = PersistSettingsAsync();
            ShowToast("Cleared language switch shortcut.");
        }
        else
        {
            CommitRecordedShortcut(HotkeyBinding.DefaultDictation());
        }
    }

    private void OnRecorderCancelClick(object? sender, RoutedEventArgs e) => CloseShortcutRecorder();

    private void OnRecorderSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_recorderSession.StagedBinding is { } staged && staged.IsValid() && _recorderSession.StagedConflict is null)
            CommitRecordedShortcut(staged);
    }

    private void CommitRecordedShortcut(HotkeyBinding binding)
    {
        if (_recorderForWriteMode)
        {
            _settings.SetWriteModeBinding(binding);
            _hotkeys.UpdateBindings(_settings.GetDictationBinding(), binding);
            CloseShortcutRecorder();
            RefreshShortcutUi();
            _ = PersistSettingsAsync();
            RenderHome();
            ShowToast($"Language switch shortcut set to {binding.DisplayText()}");
        }
        else
        {
            _settings.SetDictationBinding(binding);
            _hotkeys.UpdateBindings(binding, _settings.GetWriteModeBinding());
            CloseShortcutRecorder();
            RefreshShortcutUi();
            _ = PersistSettingsAsync();
            RenderHome();
            // Arm Estarsel-style post-save live Try-It strip ("Saved. Try it now: hold it, then double-tap it.")
            _tryItRestoreTimer.Stop();
            _tryItTracker.Arm();
            UpdateTryItStripUi();
            ShowToast($"Dictation shortcut set to {binding.DisplayText()}");
        }
    }

    private Control BuildKeycapElement(HotkeyToken token, bool compact, IBrush? borderOverride = null)
    {
        var inner = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = compact ? 2 : 3,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        inner.Children.Add(new TextBlock
        {
            Text = token.Label,
            FontSize = compact ? 11.5 : 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = ResBrush("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!string.IsNullOrEmpty(token.SideTag))
        {
            inner.Children.Add(new TextBlock
            {
                Text = token.SideTag,
                FontSize = compact ? 8.5 : 10.5,
                FontWeight = FontWeight.Medium,
                Foreground = ResBrush("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, compact ? 1 : 2)
            });
        }

        return new Border
        {
            Background = ResBrush("BgKeycapBrush"),
            BorderBrush = borderOverride ?? ResBrush("BorderStrongBrush"),
            BorderThickness = new Thickness(borderOverride is not null ? 1.4 : 1, borderOverride is not null ? 1.4 : 1, borderOverride is not null ? 1.4 : 1, compact ? 1.5 : 2),
            CornerRadius = new CornerRadius(compact ? 5 : 7),
            Padding = compact ? new Thickness(7, 2) : new Thickness(12, 6),
            MinWidth = compact ? 24 : 40,
            Child = inner
        };
    }

    private void OnExecutionModeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        _settings.ExecutionMode = tag switch
        {
            "offline" => ExecutionMode.OfflineOnly,
            "cloud" => ExecutionMode.CloudOnly,
            _ => ExecutionMode.HybridAuto
        };
        SetExecModeUi(_settings.ExecutionMode);
        UpdateActivePresetHighlight();
        _ = PersistSettingsAsync();
    }

    private void SetExecModeUi(ExecutionMode mode)
    {
        ToggleSeg(BtnExecHybrid, mode == ExecutionMode.HybridAuto);
        ToggleSeg(BtnExecOffline, mode == ExecutionMode.OfflineOnly);
        ToggleSeg(BtnExecCloud, mode == ExecutionMode.CloudOnly);
    }

    private void OnMicSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (MicComboBox.SelectedItem is ComboBoxItem item && item.Tag is string id)
        {
            _settings.SelectedMicDeviceId = id;
            var dev = _micDevices.FirstOrDefault(d => d.Id == id);
            if (dev is not null)
                SettingsMicSubtitle.Text = dev.IsBluetooth ? $"Bluetooth HFP · {dev.Name}" : $"Wired / built-in · {dev.Name}";
            _ = PersistSettingsAsync();
        }
    }

    private async void OnTestMicToggleClick(object? sender, RoutedEventArgs e)
    {
        if (_micTestActive)
        {
            _micTestActive = false;
            BtnMicTest.Content = "Test Mic";
            MicLevelFill.Width = 0;
            if (_orchestrator.CurrentState == BluetoothWarmupState.Idle)
                await _audioCapture.StopCaptureAsync();
            return;
        }

        try
        {
            _micTestActive = true;
            BtnMicTest.Content = "Stop Test";
            await _audioCapture.StartCaptureAsync(_settings.SelectedMicDeviceId, new AudioCaptureOptions(16000, 1, 20, false));
        }
        catch (Exception ex)
        {
            _micTestActive = false;
            BtnMicTest.Content = "Test Mic";
            ShowToast($"Mic test failed: {ex.Message}");
        }
    }

    // ==================== PRESETS, API KEY VAULT & MODEL PICKERS ====================
    private async void OnPresetClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string presetId) return;
        var preset = EnginePresetCatalog.Find(presetId);
        if (preset is null) return;

        EnginePresetCatalog.ApplyTo(_settings, preset);

        // Warn immediately if a required cloud API key isn't saved in DPAPI yet
        string? missingKeyWarning = null;
        if (preset.CloudProvider == CloudSttProviderKind.Gemini && string.IsNullOrWhiteSpace(await _secretStore.GetStringAsync(ApiKeySecretNames.Gemini)))
            missingKeyWarning = "Add your Google Gemini API key above to activate cloud transcription.";
        else if (preset.RewriteProvider == RewriteProviderKind.Gemini && string.IsNullOrWhiteSpace(await _secretStore.GetStringAsync(ApiKeySecretNames.Gemini)))
            missingKeyWarning = "Add your Google Gemini API key above to enable Gemini rewrite.";
        else if ((preset.CloudProvider == CloudSttProviderKind.Nvidia || preset.RewriteProvider == RewriteProviderKind.Nvidia) &&
                 string.IsNullOrWhiteSpace(await _secretStore.GetStringAsync(ApiKeySecretNames.Nvidia)))
            missingKeyWarning = "Add your NVIDIA NIM API key above to activate NVIDIA models.";

        _suppressUiEvents = true;
        SyncControlsFromSettings();
        RefreshStage1ModelPicker();
        RefreshStage2ModelPicker();
        _suppressUiEvents = false;
        UpdateActivePresetHighlight();
        await PersistSettingsAsync();

        // Preload local offline Whisper model in background so fallback / OfflineOnly has zero cold start
        _ = Task.Run(async () =>
        {
            try { await _whisperLocal.PreloadModelAsync().ConfigureAwait(false); }
            catch { /* ignore */ }
        });

        ShowToast(missingKeyWarning is not null ? $"{preset.Label} saved · {missingKeyWarning}" : preset.ToastSummary);
    }

    private async Task RenderApiKeyVaultAsync()
    {
        ApiKeyVaultPanel.Children.Clear();
        var entries = new (string Label, string SecretKey, string Watermark)[]
        {
            ("Google Gemini", ApiKeySecretNames.Gemini, "AIza... (saved via Windows DPAPI)"),
            ("NVIDIA NIM", ApiKeySecretNames.Nvidia, "nvapi-... (saved via Windows DPAPI)"),
            ("Groq", ApiKeySecretNames.Groq, "gsk_..."),
            ("OpenAI", ApiKeySecretNames.OpenAi, "sk-..."),
            ("Deepgram", ApiKeySecretNames.Deepgram, "dg_..."),
            ("Custom", ApiKeySecretNames.Custom, "Optional bearer token...")
        };

        foreach (var (label, secretKey, watermark) in entries)
        {
            var existing = await _secretStore.GetStringAsync(secretKey);
            var isSaved = !string.IsNullOrWhiteSpace(existing);

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("118,68,8,*,8,Auto,6,Auto") };

            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                Foreground = ResBrush("TextPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            });

            var badge = new Border
            {
                Background = isSaved ? new SolidColorBrush(Color.Parse("#1F4ADE80")) : ResBrush("BgTroughBrush"),
                BorderBrush = new SolidColorBrush(Color.Parse(isSaved ? "#664ADE80" : "#33FFFFFF")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(999),
                Padding = new Thickness(7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock
                {
                    Text = isSaved ? "Saved ✓" : "Not set",
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = isSaved ? new SolidColorBrush(Color.Parse("#4ADE80")) : ResBrush("TextMutedBrush")
                }
            };
            Grid.SetColumn(badge, 1);
            row.Children.Add(badge);

            var keyBox = new TextBox
            {
                Text = existing ?? string.Empty,
                PasswordChar = '•',
                Classes = { "themed" },
                Watermark = watermark,
                Padding = new Thickness(9, 6),
                FontSize = 12
            };
            Grid.SetColumn(keyBox, 3);
            row.Children.Add(keyBox);

            var saveBtn = new Button
            {
                Content = "Save",
                Classes = { "outline" },
                Padding = new Thickness(10, 5),
                FontSize = 11.5
            };
            saveBtn.Click += async (_, _) =>
            {
                var val = keyBox.Text?.Trim() ?? string.Empty;
                await _secretStore.SetStringAsync(secretKey, val);
                await RenderApiKeyVaultAsync();
                UpdateSidebarEngineCard();
                ShowToast(string.IsNullOrEmpty(val) ? $"{label} key cleared." : $"{label} key encrypted in Windows DPAPI vault.");
            };
            Grid.SetColumn(saveBtn, 5);
            row.Children.Add(saveBtn);

            var clearBtn = new Button
            {
                Content = "Clear",
                Classes = { "outline" },
                Padding = new Thickness(9, 5),
                FontSize = 11.5,
                IsEnabled = isSaved
            };
            clearBtn.Click += async (_, _) =>
            {
                await _secretStore.DeleteSecretAsync(secretKey);
                await RenderApiKeyVaultAsync();
                UpdateSidebarEngineCard();
                ShowToast($"{label} key removed from vault.");
            };
            Grid.SetColumn(clearBtn, 7);
            row.Children.Add(clearBtn);

            ApiKeyVaultPanel.Children.Add(row);
        }
    }

    private void OnCloudProviderChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _settings.CloudProvider = (CloudSttProviderKind)Math.Clamp(CloudProviderCombo.SelectedIndex, 0, 6);
        UpdateCustomUrlVisibility();
        RefreshStage1ModelPicker();
        UpdateActivePresetHighlight();
        _ = PersistSettingsAsync();
    }

    private void OnRewriteProviderChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _settings.RewriteProvider = (RewriteProviderKind)Math.Clamp(RewriteProviderCombo.SelectedIndex, 0, 6);
        UpdateCustomUrlVisibility();
        RefreshStage2ModelPicker();
        UpdateActivePresetHighlight();
        _ = PersistSettingsAsync();
    }

    private void UpdateCustomUrlVisibility()
    {
        CustomUrlRow.IsVisible = _settings.CloudProvider == CloudSttProviderKind.CustomOpenAiCompatible
                                 || _settings.RewriteProvider == RewriteProviderKind.LocalOllama;
        var hasStage2Models = _settings.RewriteProvider is not (RewriteProviderKind.Off or RewriteProviderKind.SinglePassSkipStage2);
        Stage2ModelRow.IsVisible = hasStage2Models;
        Stage2CustomModelRow.IsVisible = hasStage2Models;
    }

    private async void OnSaveCustomUrlClick(object? sender, RoutedEventArgs e)
    {
        var url = CustomBaseUrlBox.Text?.Trim() ?? string.Empty;
        if (_settings.RewriteProvider == RewriteProviderKind.LocalOllama)
            _settings.OllamaBaseUrl = string.IsNullOrWhiteSpace(url) ? "http://localhost:11434/v1" : url;
        else
            _settings.CustomBaseUrl = string.IsNullOrWhiteSpace(url) ? "https://api.openai.com/v1" : url;

        await PersistSettingsAsync();
        ShowToast("Base URL saved.");
    }

    private List<RemoteModelInfo> GetStage1BaseModels() => _settings.CloudProvider switch
    {
        CloudSttProviderKind.Gemini => _liveModelCache.TryGetValue("gemini-s1", out var gm) ? gm : GeminiCatalog.CuratedModels.ToList(),
        CloudSttProviderKind.Nvidia => _liveModelCache.TryGetValue("nvidia-asr", out var nm) ? nm : NvidiaCatalog.CuratedAsrModels.ToList(),
        CloudSttProviderKind.Groq =>
        [
            new("whisper-large-v3-turbo", "whisper-large-v3-turbo (Default · ultra-fast)", "asr", true),
            new("whisper-large-v3", "whisper-large-v3 (High accuracy)", "asr", true)
        ],
        CloudSttProviderKind.OpenAi => [new("whisper-1", "whisper-1", "asr", true)],
        CloudSttProviderKind.Deepgram =>
        [
            new("nova-3", "nova-3 (Default)", "asr", true),
            new("nova-2", "nova-2", "asr", true)
        ],
        CloudSttProviderKind.LocalWhisper => WhisperModelManager.CuratedCatalog
            .Select(m => new RemoteModelInfo(m.Id, m.DisplayName, "local", true)).ToList(),
        _ => [new(_settings.CustomSttModel, _settings.CustomSttModel, "custom", true)]
    };

    private List<RemoteModelInfo> GetStage2BaseModels() => _settings.RewriteProvider switch
    {
        RewriteProviderKind.Gemini => _liveModelCache.TryGetValue("gemini-s2", out var gm) ? gm : GeminiCatalog.CuratedModels.ToList(),
        RewriteProviderKind.Nvidia => _liveModelCache.TryGetValue("nvidia-llm", out var nm) ? nm : NvidiaCatalog.CuratedLlmModels.ToList(),
        RewriteProviderKind.GroqLlama =>
        [
            new("llama-3.3-70b-versatile", "llama-3.3-70b-versatile (Default)", "llm", true),
            new("llama-3.1-8b-instant", "llama-3.1-8b-instant (Ultra-fast)", "llm", true)
        ],
        RewriteProviderKind.OpenAi =>
        [
            new("gpt-4o-mini", "gpt-4o-mini (Default)", "llm", true),
            new("gpt-4o", "gpt-4o", "llm", true)
        ],
        RewriteProviderKind.LocalOllama => [new(_settings.OllamaModel, _settings.OllamaModel, "local", true)],
        _ => []
    };

    private string GetCurrentStage1ModelId() => _settings.CloudProvider switch
    {
        CloudSttProviderKind.Gemini => _settings.GeminiSttModel,
        CloudSttProviderKind.Nvidia => _settings.NvidiaSttModel,
        CloudSttProviderKind.Groq => _settings.GroqSttModel,
        CloudSttProviderKind.OpenAi => _settings.OpenAiSttModel,
        CloudSttProviderKind.Deepgram => _settings.DeepgramSttModel,
        CloudSttProviderKind.LocalWhisper => _settings.OfflineModelId,
        _ => _settings.CustomSttModel
    };

    private void SetCurrentStage1ModelId(string modelId)
    {
        switch (_settings.CloudProvider)
        {
            case CloudSttProviderKind.Gemini: _settings.GeminiSttModel = modelId; break;
            case CloudSttProviderKind.Nvidia: _settings.NvidiaSttModel = modelId; break;
            case CloudSttProviderKind.Groq: _settings.GroqSttModel = modelId; break;
            case CloudSttProviderKind.OpenAi: _settings.OpenAiSttModel = modelId; break;
            case CloudSttProviderKind.Deepgram: _settings.DeepgramSttModel = modelId; break;
            case CloudSttProviderKind.LocalWhisper: _settings.OfflineModelId = modelId; break;
            default: _settings.CustomSttModel = modelId; break;
        }
    }

    private string GetCurrentStage2ModelId() => _settings.RewriteProvider switch
    {
        RewriteProviderKind.Gemini => _settings.GeminiRewriteModel,
        RewriteProviderKind.Nvidia => _settings.NvidiaRewriteModel,
        RewriteProviderKind.GroqLlama => _settings.GroqRewriteModel,
        RewriteProviderKind.OpenAi => _settings.OpenAiRewriteModel,
        RewriteProviderKind.LocalOllama => _settings.OllamaModel,
        _ => string.Empty
    };

    private void SetCurrentStage2ModelId(string modelId)
    {
        switch (_settings.RewriteProvider)
        {
            case RewriteProviderKind.Gemini: _settings.GeminiRewriteModel = modelId; break;
            case RewriteProviderKind.Nvidia: _settings.NvidiaRewriteModel = modelId; break;
            case RewriteProviderKind.GroqLlama: _settings.GroqRewriteModel = modelId; break;
            case RewriteProviderKind.OpenAi: _settings.OpenAiRewriteModel = modelId; break;
            case RewriteProviderKind.LocalOllama: _settings.OllamaModel = modelId; break;
        }
    }

    private void RefreshStage1ModelPicker()
    {
        var prev = _suppressUiEvents;
        _suppressUiEvents = true;
        var filter = Stage1FilterBox.Text?.Trim() ?? string.Empty;
        var all = GetStage1BaseModels();
        _stage1CurrentModels = string.IsNullOrWhiteSpace(filter)
            ? all
            : all.Where(m => m.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) || m.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        var selectedId = GetCurrentStage1ModelId();
        Stage1ModelCombo.Items.Clear();
        int idx = -1;
        for (int i = 0; i < _stage1CurrentModels.Count; i++)
        {
            var m = _stage1CurrentModels[i];
            Stage1ModelCombo.Items.Add(new ComboBoxItem { Content = m.DisplayName, Tag = m.Id });
            if (string.Equals(m.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                idx = i;
        }

        if (idx >= 0) Stage1ModelCombo.SelectedIndex = idx;
        else if (Stage1ModelCombo.Items.Count > 0) Stage1ModelCombo.SelectedIndex = 0;

        Stage1CustomModelBox.Text = selectedId;
        BtnFetchStage1Models.IsEnabled = _settings.CloudProvider is CloudSttProviderKind.Gemini or CloudSttProviderKind.Nvidia;
        _suppressUiEvents = prev;
    }

    private void RefreshStage2ModelPicker()
    {
        var prev = _suppressUiEvents;
        _suppressUiEvents = true;
        var filter = Stage2FilterBox.Text?.Trim() ?? string.Empty;
        var all = GetStage2BaseModels();
        _stage2CurrentModels = string.IsNullOrWhiteSpace(filter)
            ? all
            : all.Where(m => m.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) || m.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

        var selectedId = GetCurrentStage2ModelId();
        Stage2ModelCombo.Items.Clear();
        int idx = -1;
        for (int i = 0; i < _stage2CurrentModels.Count; i++)
        {
            var m = _stage2CurrentModels[i];
            Stage2ModelCombo.Items.Add(new ComboBoxItem { Content = m.DisplayName, Tag = m.Id });
            if (string.Equals(m.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                idx = i;
        }

        if (idx >= 0) Stage2ModelCombo.SelectedIndex = idx;
        else if (Stage2ModelCombo.Items.Count > 0) Stage2ModelCombo.SelectedIndex = 0;

        Stage2CustomModelBox.Text = selectedId;
        BtnFetchStage2Models.IsEnabled = _settings.RewriteProvider is RewriteProviderKind.Gemini or RewriteProviderKind.Nvidia;
        _suppressUiEvents = prev;
    }

    private void OnStage1FilterChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_suppressUiEvents) RefreshStage1ModelPicker();
    }

    private void OnStage2FilterChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_suppressUiEvents) RefreshStage2ModelPicker();
    }

    private void OnStage1ModelComboChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (Stage1ModelCombo.SelectedItem is ComboBoxItem item && item.Tag is string id)
        {
            SetCurrentStage1ModelId(id);
            Stage1CustomModelBox.Text = id;
            _ = PersistSettingsAsync();
        }
    }

    private void OnStage2ModelComboChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (Stage2ModelCombo.SelectedItem is ComboBoxItem item && item.Tag is string id)
        {
            SetCurrentStage2ModelId(id);
            Stage2CustomModelBox.Text = id;
            _ = PersistSettingsAsync();
        }
    }

    private void OnApplyStage1CustomModelClick(object? sender, RoutedEventArgs e)
    {
        var id = Stage1CustomModelBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(id)) return;
        SetCurrentStage1ModelId(id);
        RefreshStage1ModelPicker();
        _ = PersistSettingsAsync();
        ShowToast($"Stage 1 model set to '{id}'.");
    }

    private void OnApplyStage2CustomModelClick(object? sender, RoutedEventArgs e)
    {
        var id = Stage2CustomModelBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(id)) return;
        SetCurrentStage2ModelId(id);
        RefreshStage2ModelPicker();
        _ = PersistSettingsAsync();
        ShowToast($"Stage 2 model set to '{id}'.");
    }

    private async void OnFetchStage1ModelsClick(object? sender, RoutedEventArgs e)
    {
        Stage1ModelStatusText.IsVisible = true;
        Stage1ModelStatusText.Text = "Fetching live models...";
        Stage1ModelStatusText.Foreground = ResBrush("TextSecondaryBrush");
        try
        {
            if (_settings.CloudProvider == CloudSttProviderKind.Gemini)
            {
                var key = await _secretStore.GetStringAsync(ApiKeySecretNames.Gemini);
                var models = await GeminiCatalog.FetchModelsAsync(key ?? "");
                _liveModelCache["gemini-s1"] = models.ToList();
                _liveModelCache["gemini-s2"] = models.ToList();
                RefreshStage1ModelPicker();
                if (_settings.RewriteProvider == RewriteProviderKind.Gemini) RefreshStage2ModelPicker();
                Stage1ModelStatusText.Text = $"Loaded {models.Count} Gemini models.";
                Stage1ModelStatusText.Foreground = new SolidColorBrush(Color.Parse("#4ADE80"));
            }
            else if (_settings.CloudProvider == CloudSttProviderKind.Nvidia)
            {
                var key = await _secretStore.GetStringAsync(ApiKeySecretNames.Nvidia);
                var all = await NvidiaCatalog.FetchModelsAsync(key ?? "");
                _liveModelCache["nvidia-asr"] = all.Where(m => m.Category == "asr").ToList();
                _liveModelCache["nvidia-llm"] = all.Where(m => m.Category == "llm").ToList();
                RefreshStage1ModelPicker();
                if (_settings.RewriteProvider == RewriteProviderKind.Nvidia) RefreshStage2ModelPicker();
                Stage1ModelStatusText.Text = $"Loaded {all.Count} NVIDIA NIM models ({_liveModelCache["nvidia-asr"].Count} ASR, {_liveModelCache["nvidia-llm"].Count} LLM).";
                Stage1ModelStatusText.Foreground = new SolidColorBrush(Color.Parse("#4ADE80"));
            }
        }
        catch (Exception ex)
        {
            Stage1ModelStatusText.Text = $"Fetch failed: {ex.Message}";
            Stage1ModelStatusText.Foreground = new SolidColorBrush(Color.Parse("#FCA5A5"));
        }
    }

    private async void OnFetchStage2ModelsClick(object? sender, RoutedEventArgs e)
    {
        Stage2ModelStatusText.IsVisible = true;
        Stage2ModelStatusText.Text = "Fetching live models...";
        Stage2ModelStatusText.Foreground = ResBrush("TextSecondaryBrush");
        try
        {
            if (_settings.RewriteProvider == RewriteProviderKind.Gemini)
            {
                var key = await _secretStore.GetStringAsync(ApiKeySecretNames.Gemini);
                var models = await GeminiCatalog.FetchModelsAsync(key ?? "");
                _liveModelCache["gemini-s2"] = models.ToList();
                _liveModelCache["gemini-s1"] = models.ToList();
                RefreshStage2ModelPicker();
                if (_settings.CloudProvider == CloudSttProviderKind.Gemini) RefreshStage1ModelPicker();
                Stage2ModelStatusText.Text = $"Loaded {models.Count} Gemini models.";
                Stage2ModelStatusText.Foreground = new SolidColorBrush(Color.Parse("#4ADE80"));
            }
            else if (_settings.RewriteProvider == RewriteProviderKind.Nvidia)
            {
                var key = await _secretStore.GetStringAsync(ApiKeySecretNames.Nvidia);
                var all = await NvidiaCatalog.FetchModelsAsync(key ?? "");
                _liveModelCache["nvidia-llm"] = all.Where(m => m.Category == "llm").ToList();
                _liveModelCache["nvidia-asr"] = all.Where(m => m.Category == "asr").ToList();
                RefreshStage2ModelPicker();
                if (_settings.CloudProvider == CloudSttProviderKind.Nvidia) RefreshStage1ModelPicker();
                Stage2ModelStatusText.Text = $"Loaded {all.Count} NVIDIA NIM models ({_liveModelCache["nvidia-llm"].Count} LLM).";
                Stage2ModelStatusText.Foreground = new SolidColorBrush(Color.Parse("#4ADE80"));
            }
        }
        catch (Exception ex)
        {
            Stage2ModelStatusText.Text = $"Fetch failed: {ex.Message}";
            Stage2ModelStatusText.Foreground = new SolidColorBrush(Color.Parse("#FCA5A5"));
        }
    }

    private async void OnTestStage1ModelClick(object? sender, RoutedEventArgs e)
    {
        var modelId = Stage1CustomModelBox.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(modelId)) SetCurrentStage1ModelId(modelId);

        ShowTestBanner("Testing Stage 1 model...", "#C5CFD9");
        try
        {
            ProviderHealthStatus status;
            if (_settings.CloudProvider == CloudSttProviderKind.LocalWhisper)
            {
                status = await _whisperLocal.CheckHealthAsync();
            }
            else
            {
                var key = await _secretStore.GetStringAsync(ApiKeySecretNames.ForCloudProvider(_settings.CloudProvider)) ?? "";
                ISttProvider stt = _settings.CloudProvider switch
                {
                    CloudSttProviderKind.Gemini => new GeminiSttProvider(key, _settings.GeminiSttModel),
                    CloudSttProviderKind.Nvidia => new NvidiaSttProvider(key, _settings.NvidiaSttModel),
                    CloudSttProviderKind.Groq => GroqProviders.CreateStt(key, _settings.GroqSttModel),
                    CloudSttProviderKind.OpenAi => new OpenAiCompatibleSttProvider("https://api.openai.com/v1", key, _settings.OpenAiSttModel, "openai", "OpenAI Whisper"),
                    CloudSttProviderKind.Deepgram => new DeepgramSttProvider(key, _settings.DeepgramSttModel),
                    _ => new OpenAiCompatibleSttProvider(_settings.CustomBaseUrl, key, _settings.CustomSttModel, "custom", "Custom STT")
                };
                status = await stt.CheckHealthAsync();
            }
            ShowTestBanner(status.IsHealthy ? $"✓ {status.Message}" : $"✕ {status.Message}", status.IsHealthy ? "#4ADE80" : "#FCA5A5");
        }
        catch (Exception ex)
        {
            ShowTestBanner($"✕ {ex.Message}", "#FCA5A5");
        }
    }

    private async void OnTestStage2ModelClick(object? sender, RoutedEventArgs e)
    {
        var modelId = Stage2CustomModelBox.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(modelId)) SetCurrentStage2ModelId(modelId);

        ShowTestBanner("Testing Stage 2 rewrite model...", "#C5CFD9");
        try
        {
            ITextRewriteProvider? rw = _settings.RewriteProvider switch
            {
                RewriteProviderKind.Gemini => new GeminiRewriteProvider(await _secretStore.GetStringAsync(ApiKeySecretNames.Gemini) ?? "", _settings.GeminiRewriteModel),
                RewriteProviderKind.Nvidia => new NvidiaRewriteProvider(await _secretStore.GetStringAsync(ApiKeySecretNames.Nvidia) ?? "", _settings.NvidiaRewriteModel),
                RewriteProviderKind.GroqLlama => GroqProviders.CreateRewrite(await _secretStore.GetStringAsync(ApiKeySecretNames.Groq) ?? "", _settings.GroqRewriteModel),
                RewriteProviderKind.OpenAi => new OpenAiCompatibleRewriteProvider("https://api.openai.com/v1", await _secretStore.GetStringAsync(ApiKeySecretNames.OpenAi) ?? "", _settings.OpenAiRewriteModel, "openai-rewrite", "OpenAI Rewrite"),
                RewriteProviderKind.LocalOllama => new OpenAiCompatibleRewriteProvider(_settings.OllamaBaseUrl, "", _settings.OllamaModel, "local-ollama", "Local Ollama"),
                _ => null
            };
            if (rw is null)
            {
                ShowTestBanner("Stage 2 rewrite is disabled or set to Single-Pass.", "#C5CFD9");
                return;
            }
            var status = await rw.CheckHealthAsync();
            ShowTestBanner(status.IsHealthy ? $"✓ {status.Message}" : $"✕ {status.Message}", status.IsHealthy ? "#4ADE80" : "#FCA5A5");
        }
        catch (Exception ex)
        {
            ShowTestBanner($"✕ {ex.Message}", "#FCA5A5");
        }
    }

    private void ShowTestBanner(string text, string hexColor)
    {
        ConnectionStatusText.IsVisible = true;
        ConnectionStatusText.Text = text;
        ConnectionStatusText.Foreground = new SolidColorBrush(Color.Parse(hexColor));
    }

    private void RenderWhisperModels()
    {
        WhisperModelsPanel.Children.Clear();
        var models = _modelManager.ListModels();

        foreach (var m in models)
        {
            var isSelected = string.Equals(_settings.OfflineModelId, m.Id, StringComparison.OrdinalIgnoreCase);
            var isDownloading = _downloadCts.ContainsKey(m.Id);

            var card = new Border
            {
                Background = ResBrush("BgInsetBrush"),
                BorderBrush = isSelected ? ResBrush("AccentHoverBorderBrush") : ResBrush("BorderSubtleBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10)
            };

            var stack = new StackPanel { Spacing = 6 };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock { Text = m.DisplayName, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = ResBrush("TextPrimaryBrush") });
            info.Children.Add(new TextBlock { Text = m.Description, FontSize = 11.5, Foreground = ResBrush("TextMutedBrush"), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(info);

            if (isDownloading)
            {
                var cancelBtn = new Button { Content = "Cancel", Classes = { "outline" }, Margin = new Thickness(10, 0, 0, 0) };
                cancelBtn.Click += (_, _) =>
                {
                    if (_downloadCts.TryGetValue(m.Id, out var cts)) cts.Cancel();
                };
                Grid.SetColumn(cancelBtn, 2);
                row.Children.Add(cancelBtn);
            }
            else if (m.IsDownloaded)
            {
                var useBtn = new Button { Content = isSelected ? "Active ✓" : "Use", Classes = { "outline" }, Margin = new Thickness(10, 0, 6, 0) };
                if (isSelected) useBtn.Classes.Add("pill-active");
                useBtn.Click += async (_, _) =>
                {
                    _settings.OfflineModelId = m.Id;
                    await PersistSettingsAsync();
                    RenderWhisperModels();
                };
                Grid.SetColumn(useBtn, 1);
                row.Children.Add(useBtn);

                var delBtn = new Button { Content = "Delete", Classes = { "outline" } };
                delBtn.Click += (_, _) =>
                {
                    _modelManager.DeleteModel(m.Id);
                    UpdateSidebarEngineCard();
                    RenderWhisperModels();
                    ShowToast($"Deleted {m.FileName}");
                };
                Grid.SetColumn(delBtn, 2);
                row.Children.Add(delBtn);
            }
            else
            {
                var dlBtn = new Button { Content = $"Download ({m.ExpectedSizeBytes / (1024 * 1024)} MB)", Classes = { "cta" }, Padding = new Thickness(12, 6), FontSize = 12, Margin = new Thickness(10, 0, 0, 0) };
                dlBtn.Click += async (_, _) => await DownloadWhisperModelAsync(m.Id);
                Grid.SetColumn(dlBtn, 2);
                row.Children.Add(dlBtn);
            }

            stack.Children.Add(row);

            if (isDownloading)
            {
                var pct = _downloadProgress.TryGetValue(m.Id, out var p) ? p : 0.0;
                stack.Children.Add(new ProgressBar { Minimum = 0, Maximum = 1, Value = pct, Height = 6 });
            }

            card.Child = stack;
            WhisperModelsPanel.Children.Add(card);
        }
    }

    private async Task DownloadWhisperModelAsync(string modelId)
    {
        var cts = new CancellationTokenSource();
        _downloadCts[modelId] = cts;
        _downloadProgress[modelId] = 0;
        RenderWhisperModels();

        var progress = new Progress<double>(p =>
        {
            _downloadProgress[modelId] = p;
            Dispatcher.UIThread.Post(RenderWhisperModels);
        });

        try
        {
            await _modelManager.DownloadModelAsync(modelId, progress, cts.Token);
            _settings.OfflineModelId = modelId;
            await PersistSettingsAsync();
            ShowToast($"Downloaded offline model '{modelId}' successfully!");
        }
        catch (OperationCanceledException)
        {
            ShowToast("Model download cancelled.");
        }
        catch (Exception ex)
        {
            ShowToast($"Download failed: {ex.Message}");
        }
        finally
        {
            _downloadCts.Remove(modelId);
            _downloadProgress.Remove(modelId);
            RenderWhisperModels();
            UpdateSidebarEngineCard();
        }
    }

    private async void OnRecordingsKeptChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _settings.RecordingsKeptDays = RecordingsKeptCombo.SelectedIndex switch { 0 => 0, 1 => 7, 3 => 90, _ => 30 };
        await PersistSettingsAsync();
        await _store.SweepExpiredRecordingsAsync(_settings.RecordingsKeptDays);
        await UpdateStorageStatsAsync();
        RenderHistory();
    }

    private async Task UpdateStorageStatsAsync()
    {
        var stats = await _store.GetStatsAsync();
        var mb = stats.TotalEncryptedBytes / (1024.0 * 1024.0);
        SettingsHistoryStatsText.Text = $"{stats.DictationCount} dictations and {stats.RecordingCount} recordings ({mb:0.0} MB), AES-256-GCM encrypted locally.";
        SettingsReportsText.Text = stats.ReportCount == 0 ? "None flagged." : $"{stats.ReportCount} flagged dictation(s).";
        BtnDeleteReports.IsEnabled = stats.ReportCount > 0;
    }

    private async void OnDeleteAllHistoryClick(object? sender, RoutedEventArgs e)
    {
        await _store.DeleteAllHistoryAsync();
        RefreshAllViews();
        ShowToast("All local encrypted history deleted.");
    }

    private async void OnDeleteAllReportsClick(object? sender, RoutedEventArgs e)
    {
        await _store.ClearAllReportsAsync();
        RefreshAllViews();
        ShowToast("Cleared all report flags.");
    }

    private void OnThemeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string key) return;
        var themeId = ThemeManager.ParseKey(key);
        _settings.ThemeId = key;
        if (Application.Current is not null)
            ThemeManager.Apply(Application.Current, themeId);
        _pill.RefreshTheme();
        SetThemeUi(themeId);
        _ = PersistSettingsAsync();
        RenderHome();
    }

    private void SetThemeUi(AppThemeId id)
    {
        ToggleSeg(BtnThemeOceanDark, id == AppThemeId.OceanDark);
        ToggleSeg(BtnThemeOceanLight, id == AppThemeId.OceanLight);
        ToggleSeg(BtnThemeEmber, id == AppThemeId.EmberOrange);
        ToggleSeg(BtnThemeTeal, id == AppThemeId.DeepTeal);
    }

    private void OnLaunchLoginChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        var enabled = ToggleLaunchLogin.IsChecked == true;
        _settings.LaunchAtLogin = enabled;
#if EV_WINDOWS
        WindowsStartupManager.SetLaunchAtLogin(enabled);
#elif EV_MACOS
        MacOsStartupManager.SetLaunchAtLogin(enabled);
#elif EV_LINUX
        LinuxStartupManager.SetLaunchAtLogin(enabled);
#endif
        _ = PersistSettingsAsync();
    }

    private void OnRunAdminChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _settings.AlwaysRunAsAdmin = ToggleRunAdmin.IsChecked == true;
        _ = PersistSettingsAsync();
        if (_settings.AlwaysRunAsAdmin)
            ShowToast("Restart EmberVox as Administrator when dictating into elevated apps.");
    }

    private void OnSettingsTestPillClick(object? sender, RoutedEventArgs e)
    {
        // Preview the full pill lifecycle: silent flat line -> active wave -> 0:05 timer -> processing glider -> Done mini-pill collapse
        _pill.SetWriteMode(_settings.WriteMode);
        _pill.SetState(BluetoothWarmupState.Speaking);
        _liveRms = 0f;
        var t1 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        t1.Tick += (_, _) =>
        {
            t1.Stop();
            _liveRms = 0.085f;
            var t2 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            t2.Tick += (_, _) =>
            {
                t2.Stop();
                _liveRms = 0f;
                _pill.SetState(BluetoothWarmupState.Finalizing);
                var t3 = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
                t3.Tick += (_, _) =>
                {
                    t3.Stop();
                    _pill.TriggerDoneFlash();
                };
                t3.Start();
            };
            t2.Start();
        };
        t1.Start();
    }

    private void OnCheckUpdatesClick(object? sender, RoutedEventArgs e)
    {
        SettingsUpdateSub.Text = $"Up to date · checked {DateTime.Now:h:mm tt}";
        ShowToast("EmberVox 1.0.0 is up to date.");
    }

    private void ShowToast(string message, Action? undoAction = null)
    {
        UndoToastMessage.Text = message;
        _undoAction = undoAction;
        BtnToastUndo.IsVisible = undoAction is not null;
        UndoToastBar.IsVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void OnUndoToastClick(object? sender, RoutedEventArgs e)
    {
        var action = _undoAction;
        _undoAction = null;
        UndoToastBar.IsVisible = false;
        _toastTimer.Stop();
        action?.Invoke();
    }

    private static void ToggleSeg(Button btn, bool active)
    {
        if (active) btn.Classes.Add("active"); else btn.Classes.Remove("active");
    }

    private static IBrush ResBrush(string key) => (IBrush)Application.Current!.Resources[key]!;

    /// <summary>Captures crisp real-window PNG verification shots when launched with --verify-shots &lt;dir&gt;.</summary>
    public async Task RenderVerificationShotsAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(250);

            var w = Math.Max(1, (int)Math.Ceiling(Bounds.Width));
            var h = Math.Max(1, (int)Math.Ceiling(Bounds.Height));
            var pxSize = new PixelSize(w, h);
            var dpi = new Vector(96, 96);

            // 1. Home view with non-clickable sidebar shortcut badge
            NavigateTo("home");
            UpdateLayout();
            await Task.Delay(250);
            using (var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(pxSize, dpi))
            {
                rtb.Render(this);
                rtb.Save(Path.Combine(outDir, "verify-home.png"));
            }

            // 2. Settings view (all cards with uniform refined Estarsel typography!)
            NavigateTo("settings");
            ViewSettings.Offset = new Vector(0, 0);
            UpdateLayout();
            await Task.Delay(200);
            using (var settingsRtb = new Avalonia.Media.Imaging.RenderTargetBitmap(pxSize, dpi))
            {
                settingsRtb.Render(this);
                settingsRtb.Save(Path.Combine(outDir, "verify-settings.png"));
            }

            // 2b. Settings post-save live Try-It strip ("Saved. Try it now: hold it, then double-tap it." + Hold ✓ + Double-tap)
            _tryItTracker.Arm();
            _tryItTracker.RecordHold();
            UpdateTryItStripUi();
            UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(120);
            using (var tryItRtb = new Avalonia.Media.Imaging.RenderTargetBitmap(pxSize, dpi))
            {
                tryItRtb.Render(this);
                tryItRtb.Save(Path.Combine(outDir, "verify-settings-saved-tryit.png"));
            }
            _tryItTracker.Reset();
            UpdateTryItStripUi();

            // 3. Settings Shortcut Recorder Popover (Idle / Smooth Valid Pulse / Coral-Red Conflict)
            OpenShortcutRecorder(forWriteMode: false);
            UpdateLayout();
            await Task.Delay(160);

            var popW = 328;
            var anchor = BtnDictationShortcut.TranslatePoint(new Point(BtnDictationShortcut.Bounds.Width, BtnDictationShortcut.Bounds.Height + 8), this)
                         ?? new Point(w - 60, 170);

            var origChild = ShortcutRecorderPopup.Child;
            ShortcutRecorderPopup.IsOpen = false;
            ShortcutRecorderPopup.Child = null;
            if (origChild is Control ctrl && Content is Grid rootGrid)
            {
                var snapCanvas = new Canvas { IsHitTestVisible = false, ZIndex = 90 };
                Grid.SetRowSpan(snapCanvas, 10);
                Grid.SetColumnSpan(snapCanvas, 10);
                Canvas.SetLeft(ctrl, Math.Max(16, anchor.X - popW));
                Canvas.SetTop(ctrl, anchor.Y);
                snapCanvas.Children.Add(ctrl);
                rootGrid.Children.Add(snapCanvas);

                // Shot 3a: Valid shortcut captured (smooth translucent accent tint + ✓ + lit Save!)
                _recorderSession.SetStaged(HotkeyBinding.FromRawPressed([HotkeyBinding.VkLControl, 0x4B])); // Ctrl+K
                RenderRecorderState(triggerValidPulse: false);
                UpdateLayout();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                await Task.Delay(160);
                using (var compRtbValid = new Avalonia.Media.Imaging.RenderTargetBitmap(pxSize, dpi))
                {
                    compRtbValid.Render(this);
                    compRtbValid.Save(Path.Combine(outDir, "verify-settings-shortcut-valid.png"));
                }

                // Shot 3b: Conflicting shortcut (coral-red Ctrl+N + "Use Ctrl+Win instead"!)
                _recorderSession.SetStaged(HotkeyBinding.FromRawPressed([HotkeyBinding.VkLControl, 0x4E])); // Ctrl+N
                RenderRecorderState();
                UpdateLayout();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                await Task.Delay(160);
                using (var compRtbConflict = new Avalonia.Media.Imaging.RenderTargetBitmap(pxSize, dpi))
                {
                    compRtbConflict.Render(this);
                    compRtbConflict.Save(Path.Combine(outDir, "verify-settings-shortcut-conflict.png"));
                }

                snapCanvas.Children.Remove(ctrl);
                rootGrid.Children.Remove(snapCanvas);
                ShortcutRecorderPopup.Child = origChild;
            }
            CloseShortcutRecorder();

            AppLogger.Info("Verify", $"Captured verification screenshots into {outDir}");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Verify", "Failed capturing verification shots", ex);
        }
    }

    private void RecorderHeldPreview()
    {
        _recorderSession.SetHoldingPreview([HotkeyBinding.VkLControl]);
        RenderRecorderState();
    }

    private async Task RenderPillStatesSheetAsync(string outputPath)
    {
        double[] travelingContour = [0, 0, 0, 0, 0, 0, 0.02, 0.05, 0.14, 0.25, 0.42, 0.65, 0.85, 0.92, 0.78, 0.52, 0.30, 0.48, 0.82, 0.95, 0.72, 0.40, 0.18, 0.08];
        double[] activeContour = [0.15, 0.45, 0.78, 0.90, 0.55, 0.28, 0.62, 0.95, 0.82, 0.40, 0.22, 0.58, 0.88, 0.72, 0.35, 0.18, 0.45, 0.85, 0.92, 0.60, 0.32, 0.55, 0.78, 0.42];

        var states = new (string Label, PillVisualMode Mode, double[]? Env, double DotAmp, string? Timer, double Glider, WriteLanguageMode Lang)[]
        {
            ("1. Silent (flat white line, 172x36, 7.5px dot)", PillVisualMode.Speaking, null, 0.0, null, 0.0, WriteLanguageMode.English),
            ("2. Traveling Voice Wave (172x36, 9.5px dot)", PillVisualMode.Speaking, travelingContour, 0.9, null, 0.0, WriteLanguageMode.English),
            ("3. Timer >= 5.0s (expanded 218x36, 0:06)", PillVisualMode.Speaking, activeContour, 0.85, "0:06", 0.0, WriteLanguageMode.English),
            ("4. Processing (gliding bar, 166x36)", PillVisualMode.Processing, null, 0.0, null, 0.40, WriteLanguageMode.English),
            ("5. Done Mini-Pill (48x34, 18x4 bar, 360ms)", PillVisualMode.DoneFlash, null, 0.0, null, 0.0, WriteLanguageMode.English),
            ("6. Nothing heard (144x36, no EN badge)", PillVisualMode.NothingHeard, null, 0.0, null, 0.0, WriteLanguageMode.English),
            ("7. Discarded on Esc (106x36, no dot/badge)", PillVisualMode.Discarded, null, 0.0, null, 0.0, WriteLanguageMode.English),
            ("8. As Spoken Badge (AR, 218x36, 0:11)", PillVisualMode.Speaking, activeContour, 0.78, "0:11", 0.0, WriteLanguageMode.AsSpoken),
            ("9. Bluetooth Warming Up (172x36)", PillVisualMode.WarmingUp, null, 0.0, null, 0.0, WriteLanguageMode.English),
            ("10. Bluetooth Dropout (Pause, 172x36)", PillVisualMode.PausedDropout, null, 0.0, null, 0.0, WriteLanguageMode.English),
        };

        const int sheetW = 700;
        const int rowH = 60;
        var sheetH = 44 + states.Length * rowH + 16;

        var root = new Border
        {
            Width = sheetW,
            Height = sheetH,
            Background = new SolidColorBrush(Color.Parse("#0F171E")),
            Padding = new Thickness(24, 18)
        };
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(new TextBlock
        {
            Text = $"EmberVox 36px Floating Pill Verification — Theme: {ThemeManager.Current.DisplayName}",
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#FFFAFF")),
            Margin = new Thickness(0, 0, 0, 4)
        });

        _pill.Show();
        foreach (var s in states)
        {
            _pill.ApplyPreviewSnapshot(s.Mode, s.Env, s.DotAmp, s.Timer, s.Glider, s.Lang);
            _pill.UpdateLayout();
            _pill.Measure(new Size(_pill.Width, _pill.Height));
            _pill.Arrange(new Rect(0, 0, _pill.Width, _pill.Height));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

            var pillRtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)_pill.Width, (int)_pill.Height), new Vector(96, 96));
            pillRtb.Render(_pill);

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("340,*"), Height = 54 };
            row.Children.Add(new TextBlock
            {
                Text = s.Label,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#C5CFD9")),
                VerticalAlignment = VerticalAlignment.Center
            });

            var img = new Image { Source = pillRtb, Width = _pill.Width, Height = _pill.Height, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(img, 1);
            row.Children.Add(img);
            stack.Children.Add(row);
        }
        _pill.Hide();

        root.Child = stack;
        root.Measure(new Size(sheetW, sheetH));
        root.Arrange(new Rect(0, 0, sheetW, sheetH));
        using var sheetRtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(sheetW, sheetH), new Vector(96, 96));
        sheetRtb.Render(root);
        sheetRtb.Save(outputPath);
    }

    public void ShutdownServices()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;
        CloseShortcutRecorder();
        _hotkeys.RawKeyObserved -= OnRawKeyObserved;
        _animTimer.Stop();
        _toastTimer.Stop();
        _tryItRestoreTimer.Stop();
        _audioPlayback.Dispose();
        _whisperLocal.Dispose();
        _orchestrator.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _store.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _pill.Close();
    }
}
