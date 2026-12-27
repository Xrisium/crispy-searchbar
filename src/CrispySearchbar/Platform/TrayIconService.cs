using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using CrispySearchbar.Core.Configuration;
using CrispySearchbar.Core.Localization;

namespace CrispySearchbar.Platform;

/// <summary>系统托盘图标：单击/菜单显示隐藏，菜单提供设置与退出。</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly TrayIcon _trayIcon;
    private readonly NativeMenuItem _toggleItem;
    private readonly NativeMenuItem _settingsItem;
    private readonly NativeMenuItem _hotkeysItem;
    private readonly NativeMenuItem _exitItem;
    private bool _disposed;

    public TrayIconService(
        AppStrings strings,
        Action toggleWindow,
        Action openSettings,
        Action openShortcutSettings,
        Action exitApplication)
    {
        ArgumentNullException.ThrowIfNull(strings);

        var menu = new NativeMenu();

        var toggleItem = new NativeMenuItem(strings.ShowHideSearchBar);
        toggleItem.Click += (_, _) => toggleWindow();
        menu.Items.Add(toggleItem);

        _hotkeysItem = new NativeMenuItem(strings.ChangeHotkeys);
        _hotkeysItem.Click += (_, _) => openShortcutSettings();
        menu.Items.Add(_hotkeysItem);

        var settingsItem = new NativeMenuItem(strings.OpenSettings);
        settingsItem.Click += (_, _) => openSettings();
        menu.Items.Add(settingsItem);

        menu.Items.Add(new NativeMenuItemSeparator());

        var exitItem = new NativeMenuItem(strings.Exit);
        exitItem.Click += (_, _) => exitApplication();
        menu.Items.Add(exitItem);

        _toggleItem = toggleItem;
        _settingsItem = settingsItem;
        _exitItem = exitItem;

        _trayIcon = new TrayIcon
        {
            Icon = LoadIcon(),
            Menu = menu,
            ToolTipText = strings.TrayToolTip,
            IsVisible = true,
        };

        // 单击托盘图标等同于菜单里的“显示 / 隐藏”。
        _trayIcon.Clicked += (_, _) => toggleWindow();

        TrayIcon.SetIcons(Application.Current!, new TrayIcons { _trayIcon });
    }

    /// <summary>显示实际可用的快捷键，发生冲突时单击菜单直接定位到相应设置行。</summary>
    public void UpdateStrings(AppStrings strings, ShortcutBinding? active, string warning)
    {
        ArgumentNullException.ThrowIfNull(strings);

        _toggleItem.Header = active is null
            ? strings.ShowHideSearchBar
            : $"{strings.ShowHideSearchBar}    {active.ToDisplayString()}";
        _trayIcon.ToolTipText = string.IsNullOrEmpty(warning)
            ? strings.TrayToolTip
            : $"{strings.TrayToolTip}\n{warning}";
        _hotkeysItem.Header = string.IsNullOrEmpty(warning)
            ? strings.ChangeHotkeys
            : $"{warning}  {strings.ChangeHotkeys}";
        _settingsItem.Header = strings.OpenSettings;
        _exitItem.Header = strings.Exit;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _trayIcon.IsVisible = false;
        _trayIcon.Menu = null;
        _trayIcon.Dispose();
    }

    private static WindowIcon LoadIcon()
    {
        var uri = new Uri("avares://CrispySearchbar/Assets/icon.png");
        using var stream = AssetLoader.Open(uri);
        return new WindowIcon(stream);
    }
}
