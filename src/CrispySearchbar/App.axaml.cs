using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using CrispySearchbar.Core.Configuration;
using CrispySearchbar.Core.History;
using CrispySearchbar.Core.Localization;
using CrispySearchbar.Core.Modes;
using CrispySearchbar.Dictionary;
using CrispySearchbar.Core.Emoji;
using CrispySearchbar.Emoji;
using CrispySearchbar.Platform;
using CrispySearchbar.ViewModels;

namespace CrispySearchbar;

public partial class App : Application
{
    private AppSettings _settings = null!;
    private AppStrings _strings = null!;
    private MainWindow? _mainWindow;
    private MainWindowViewModel? _viewModel;
    private SettingsWindow? _settingsWindow;
    private readonly DictionaryPreload _dictionaries = new();
    private DictionaryNotebook? _notebook;
    private GlobalHotkeys _hotkeys = null!;
    private EmojiModeViewModel? _emojiViewModel;
    private IGlobalMouseWheelService? _mouseWheelService;
    private TrayIconService? _trayIconService;
    private IStartupRegistrationService? _startupRegistrationService;
    private IFullscreenAppDetector? _fullscreenAppDetector;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _settings = AppSettingsStore.LoadOrDefault();
            _strings = TranslationCatalog.Default.Resolve(_settings.Language);
            ApplyTheme(_settings.Theme);

            _startupRegistrationService = StartupRegistrationServiceFactory.Create();
            // 便携版可能被移动过：启用自启时自愈注册项路径，禁用时清理注册项。
            if (!_startupRegistrationService.TryEnsureCurrentPath(_settings.LaunchAtStartup))
            {
                Trace.TraceWarning("启动时同步开机自启设置失败。");
            }

            _fullscreenAppDetector = FullscreenAppDetectorFactory.Create();
            var shortcuts = ShortcutCatalog.Create(_settings);
            var modes = SearchModeCatalog.Create(_settings, _strings);
            ConfigureResources(modes);
            _notebook = new DictionaryNotebook();
            _viewModel = new MainWindowViewModel(
                _strings,
                modes,
                BrowserLauncher.Open,
                clearQueryOnHide: _settings.ClearQueryOnHide,
                dictionaryEmptyHint: ShortcutTextFormatter.Format(
                    _strings.DictionaryEmptyHint,
                    shortcuts,
                    _strings.SettingsTexts.ShortcutUnsetText),
                emoji: _emojiViewModel,
                loadDirection: _dictionaries.Get,
                dictionaryNotebook: _notebook,
                rememberDictionaryHistory: _settings.RememberDictionaryHistory);
            var mainWindow = new MainWindow { DataContext = _viewModel };
            _mainWindow = mainWindow;
            _mouseWheelService = GlobalMouseWheelServiceFactory.Create();
            mainWindow.AttachModeWheelCapture(_mouseWheelService);
            mainWindow.ApplyConfiguration(
                shortcuts,
                _settings.HideOnEscape,
                _settings.SearchBarOffset,
                _settings.SearchBarScreen);

            // 托盘常驻：没有窗口时也不退出，退出由托盘菜单显式触发。
            desktop.MainWindow = mainWindow;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _hotkeys = new GlobalHotkeys(
                action => action == ShortcutAction.ShowEmoji
                    ? new EmojiHotkeyService(ShouldSkipFullscreen)
                    : GlobalHotkeyServiceFactory.Create(),
                OnGlobalHotkey);
            _trayIconService = new TrayIconService(
                _strings,
                ToggleSearchBarFromTray,
                OpenSettingsWindow,
                OpenShortcutSettings,
                ExitApplication);
            ApplyHotkeys(shortcuts, modes);

            // 开机自启只驻留托盘；普通启动仍直接显示并聚焦输入框。
            if (!IsAutostartLaunch())
            {
                mainWindow.ShowFromTray();
            }
            if (AppSettingsStore.LoadWarnings.Count > 0)
                OpenSettingsWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// 设置窗口保存成功后从磁盘重读 settings.json，并让运行中的应用组件按新文件刷新。
    /// 配置文件始终是唯一权威来源，运行中的组件只消费它的快照。
    /// 全局热键注册失败不阻断应用：运行中的组件照常刷新，失败键位由设置界面黄色提醒。
    /// </summary>
    private void ApplyConfiguration(AppSettings settings)
    {
        var shortcuts = ShortcutCatalog.Create(settings);

        _settings = settings;
        _strings = TranslationCatalog.Default.Resolve(settings.Language);
        ApplyTheme(settings.Theme);
        var modes = SearchModeCatalog.Create(settings, _strings);
        ConfigureResources(modes);
        var dictionaryEmptyHint = ShortcutTextFormatter.Format(
            _strings.DictionaryEmptyHint,
            shortcuts,
            _strings.SettingsTexts.ShortcutUnsetText);
        _viewModel?.ApplyConfiguration(
            _strings,
            modes,
            clearQueryOnHide: settings.ClearQueryOnHide,
            dictionaryEmptyHint: dictionaryEmptyHint,
            rememberDictionaryHistory: settings.RememberDictionaryHistory);
        _mainWindow?.ApplyConfiguration(
            shortcuts,
            settings.HideOnEscape,
            settings.SearchBarOffset,
            settings.SearchBarScreen);
        ApplyHotkeys(shortcuts, modes);
    }

    private void OpenShortcutSettings()
    {
        OpenSettingsWindow();
        _settingsWindow?.ShowShortcut(_hotkeys.FirstFailure ?? ShortcutAction.ToggleVisibility);
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow is { } existing)
        {
            if (!existing.IsVisible)
            {
                existing.Show();
            }

            existing.Activate();
            return;
        }

        var probe = GlobalHotkeyProbeFactory.Create();
        var window = new SettingsWindow(
            (action, candidate) => action == ShortcutAction.ShowEmoji
                && ShortcutParser.TryParse(candidate, out var parsed) && EmojiHotkeyService.IsShellEmojiBinding(parsed)
                ? EmojiHotkeyService.CanInstallShellHook() : probe.CanRegister(candidate),
            _hotkeys.IsRegistered,
            enabled => _startupRegistrationService?.TrySetEnabled(enabled) ?? true,
            hotkeyWarning: _hotkeys.GetWarning);
        window.SettingsSaved += OnSettingsSaved;
        window.Closed += (_, _) =>
        {
            _settingsWindow = null;
            probe.Dispose();
        };
        _settingsWindow = window;
        window.Show();
    }

    private void OnSettingsSaved(object? sender, AppSettings saved)
    {
        var fromDisk = AppSettingsStore.LoadOrDefault();
        ApplyConfiguration(fromDisk);
        _settingsWindow?.ReloadFromConfiguration(_settings, _strings);
    }

    private void ConfigureResources(IReadOnlyList<SearchMode> modes)
    {
        _dictionaries.Apply(_strings, _settings, modes.Any(mode => mode.Key == ModePreferenceDefaults.Dictionary));
        if (!modes.Any(mode => mode.Key == ModePreferenceDefaults.Emoji))
        {
            _emojiViewModel?.Dispose();
            _emojiViewModel = null;
        }
        else if (_emojiViewModel is null)
        {
            _emojiViewModel = new EmojiModeViewModel(_strings, _settings,
                Task.Run(EmojiResources.LoadIndex), new EmojiHistoryStore(), new EmojiImageCache());
        }
        else
        {
            _emojiViewModel.ApplyConfiguration(_strings, _settings);
        }
        _viewModel?.SetEmoji(_emojiViewModel);
    }

    private void ApplyTheme(ThemePreference preference)
    {
        RequestedThemeVariant = preference switch
        {
            ThemePreference.Light => ThemeVariant.Light,
            ThemePreference.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    private static bool IsAutostartLaunch()
        => Environment.GetCommandLineArgs()
            .Skip(1)
            .Any(argument => string.Equals(
                argument,
                StartupRegistrationCommand.AutostartArgument,
                StringComparison.OrdinalIgnoreCase));

    private void ApplyHotkeys(ShortcutCatalog shortcuts, IReadOnlyList<SearchMode> modes)
    {
        _hotkeys.Apply(shortcuts, modes, _strings);
        _viewModel?.SetApplicationWarning(_hotkeys.Warning);
        _trayIconService?.UpdateStrings(_strings, _hotkeys.ActiveToggle, _hotkeys.Warning);
    }

    private bool ShouldSkipFullscreen()
        => _settings.SkipWhenFullscreenAppActive && _fullscreenAppDetector?.IsFullscreenAppActive() == true;

    private void OnGlobalHotkey(ShortcutAction action, ShortcutBinding active)
    {
        if (_settingsWindow?.TryCaptureGlobalShortcut(active) == true || _mainWindow is null || _viewModel is null)
            return;
        if (action == ShortcutAction.ToggleVisibility)
        {
            ToggleSearchBar(suppressWhenFullscreen: _settings.SkipWhenFullscreenAppActive);
            return;
        }
        if (ShortcutDefaults.GetModeKey(action) is not { } key || ShouldSkipFullscreen())
            return;
        if (action == ShortcutAction.ShowEmoji && _mainWindow.IsVisible && _mainWindow.IsActive && _viewModel.IsEmojiMode)
        {
            _mainWindow.HideToTray();
            return;
        }
        var selected = action == ShortcutAction.ShowEmoji
            ? _viewModel.SelectTemporaryEmojiMode()
            : _viewModel.SelectMode(key);
        if (selected)
            _mainWindow.ShowFromTray();
    }

    private void ToggleSearchBarFromTray()
        => ToggleSearchBar(suppressWhenFullscreen: false);

    private void ToggleSearchBar(bool suppressWhenFullscreen)
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (_mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)
        {
            _mainWindow.HideToTray();
            return;
        }

        if (suppressWhenFullscreen
            && _fullscreenAppDetector?.IsFullscreenAppActive() == true)
        {
            return;
        }

        _mainWindow.ShowFromTray();
    }

    private void ExitApplication()
    {
        _hotkeys?.Dispose();
        _notebook?.PendingWrite.Wait(TimeSpan.FromSeconds(1));
        _emojiViewModel?.Dispose();
        if (_mouseWheelService is not null)
        {
            _mouseWheelService.Dispose();
            _mouseWheelService = null;
        }

        _trayIconService?.Dispose();
        _trayIconService = null;

        _settingsWindow?.Close();
        _settingsWindow = null;
        _mainWindow?.AllowClose();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }
}
