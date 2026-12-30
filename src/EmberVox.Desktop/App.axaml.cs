using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using EmberVox.Core;
using EmberVox.Platform.Windows;
using EmberVox.STT.Abstractions;
using EmberVox.STT.Providers;
using EmberVox.Storage;

namespace EmberVox.Desktop;

public partial class App : Application
{
    private TrayIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private bool _exiting;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                AppLogger.Error("Crash", "Unhandled AppDomain exception", e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                AppLogger.Error("Task", "Unobserved task exception", e.Exception);
                e.SetObserved();
            };

            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var secretStore = new WindowsDpapiSecretStore();
            var historyStore = new EncryptedHistoryStore(secretStore);
            var audioCapture = new WindowsWasapiAudioCaptureService();
            var audioPlayback = new WindowsAudioPlaybackService();
            var hotkeys = new WindowsGlobalHotkeyService();
            var injector = new WindowsTextInjectionService();
            var overlayAdapter = new WindowsOverlayWindowAdapter();
            var modelManager = new WhisperModelManager();

            _mainWindow = new MainWindow(
                secretStore,
                historyStore,
                audioCapture,
                audioPlayback,
                hotkeys,
                injector,
                overlayAdapter,
                modelManager);

            desktop.MainWindow = _mainWindow;
            SetupTrayIcon(desktop, _mainWindow);
            _mainWindow.ShortcutDisplayChanged += txt =>
            {
                if (_trayIcon is not null)
                    _trayIcon.ToolTipText = $"EmberVox — hold {txt} to dictate";
            };

            _mainWindow.Closing += (_, e) =>
            {
                if (!_exiting)
                {
                    e.Cancel = true;
                    _mainWindow.Hide();
                }
            };

            desktop.ShutdownRequested += (_, _) =>
            {
                _exiting = true;
                _trayIcon?.Dispose();
                _mainWindow?.ShutdownServices();
            };

            var startMinimized = desktop.Args?.Contains("--minimized", StringComparer.OrdinalIgnoreCase) == true;
            var verifyIdx = desktop.Args is null ? -1 : Array.FindIndex(desktop.Args, a => string.Equals(a, "--verify-shots", StringComparison.OrdinalIgnoreCase));
            var verifyOutDir = verifyIdx >= 0 && desktop.Args is not null && verifyIdx + 1 < desktop.Args.Length
                ? desktop.Args[verifyIdx + 1]
                : null;

            if (!string.IsNullOrWhiteSpace(verifyOutDir))
            {
                _mainWindow.Opened += async (_, _) =>
                {
                    await Task.Delay(1200);
                    await _mainWindow.RenderVerificationShotsAsync(verifyOutDir);
                    _exiting = true;
                    _mainWindow.ShutdownServices();
                    desktop.Shutdown();
                };
            }

            if (!startMinimized)
                _mainWindow.Show();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window)
    {
        var openItem = new NativeMenuItem("Open EmberVox");
        openItem.Click += (_, _) => window.ShowAndFocus();

        var modeEn = new NativeMenuItem("Write in: English");
        modeEn.Click += (_, _) => window.SetWriteModeFromTray(WriteLanguageMode.English);
        var modeAr = new NativeMenuItem("Write in: As spoken");
        modeAr.Click += (_, _) => window.SetWriteModeFromTray(WriteLanguageMode.AsSpoken);

        var execHybrid = new NativeMenuItem("Mode: Hybrid Auto");
        execHybrid.Click += (_, _) => window.SetExecutionModeFromTray(ExecutionMode.HybridAuto);
        var execOffline = new NativeMenuItem("Mode: Offline Only");
        execOffline.Click += (_, _) => window.SetExecutionModeFromTray(ExecutionMode.OfflineOnly);
        var execCloud = new NativeMenuItem("Mode: Cloud Only");
        execCloud.Click += (_, _) => window.SetExecutionModeFromTray(ExecutionMode.CloudOnly);

        var exitItem = new NativeMenuItem("Exit");
        exitItem.Click += (_, _) =>
        {
            _exiting = true;
            window.ShutdownServices();
            desktop.Shutdown();
        };

        var menu = new NativeMenu();
        menu.Add(openItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(modeEn);
        menu.Add(modeAr);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(execHybrid);
        menu.Add(execOffline);
        menu.Add(execCloud);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(exitItem);

        _trayIcon = new TrayIcon
        {
            Icon = TrayIconHelper.CreateEmberWindowIcon(),
            ToolTipText = "EmberVox — hold Ctrl+Win to dictate",
            Menu = menu
        };
        _trayIcon.Clicked += (_, _) => window.ShowAndFocus();
        _trayIcon.IsVisible = true;
    }
}
