using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.ComponentModel;
using CrispySearchbar.Core.Configuration;
using CrispySearchbar.Core.Modes;
using CrispySearchbar.Input;
using CrispySearchbar.Emoji;
using CrispySearchbar.Platform;
using CrispySearchbar.ViewModels;
using PopupPlacementMode = Avalonia.Controls.PlacementMode;

namespace CrispySearchbar;

public partial class MainWindow : Window
{
    private const int ModeWheelHoldDelayMs = 200;
    private const int DeactivationGraceMs = 250;
    private const int OverlayGap = 10;
    private const int ModeWheelHorizontalOffset = 220;

    private readonly DispatcherTimer _modeKeyHoldTimer;
    private ShortcutCatalog _shortcuts = ShortcutCatalog.Default;
    private ScreenOffset _searchBarOffset = ScreenOffset.Default;
    private EmojiInputCoordinator _emojiInput;
    private bool _allowClose;
    private bool _hideOnEscape = true;
    private bool _modeKeyDown;
    private bool _modeWheelOpened;
    private bool _suppressModeKeyRelease;
    private DateTime _lastActivatedUtc = DateTime.MinValue;
    private IGlobalMouseWheelService? _mouseWheelService;

    public MainWindow()
    {
        _emojiInput = new(new EmojiTextInputService(() =>
            _shortcuts.TryGetBinding(ShortcutAction.Execute, out var binding) ? binding.Key : null));
        InitializeComponent();

        _modeKeyHoldTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(ModeWheelHoldDelayMs),
        };
        _modeKeyHoldTimer.Tick += OnModeKeyHoldTimerTick;

        // 键盘事件用隧道方式拦截，保证模式切换键不会先移动焦点。
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel);
        // 候选词条点击：挂在候选列表上并用 handledEventsToo。
        // 浮层里的指针事件到达行模板（StackPanel）前已被上层标记为已处理，且行模板不在
        // 路由事件路径上，因此 XAML 里订阅模板元素永远不会触发；这里在列表中统一处理。
        DictionaryCandidatesList.AddHandler(
            PointerReleasedEvent,
            OnDictionaryCandidatePointerReleased,
            RoutingStrategies.Bubble,
            handledEventsToo: true);
        EmojiCandidatesList.AddHandler(PointerReleasedEvent, OnEmojiCandidatePointerReleased,
            RoutingStrategies.Bubble, handledEventsToo: true);
        EmojiGridList.AddHandler(PointerReleasedEvent, OnEmojiCandidatePointerReleased,
            RoutingStrategies.Bubble, handledEventsToo: true);
        Closing += OnClosing;
        Activated += OnActivated;
        Deactivated += OnDeactivated;
    }

    private MainWindowViewModel ViewModel => (MainWindowViewModel)DataContext!;

    public void AttachEmojiInput(IEmojiTextInputService service) => _emojiInput = new(service);
    internal bool IsEmojiInputBusy => _emojiInput.IsBusy;

    public void AllowClose()
    {
        _emojiInput.Cancel();
        _allowClose = true;
    }

    /// <summary>
    /// 注入全局滚轮拦截服务；轮盘呼出/关闭时自动启停，确保光标在屏幕任意位置
    /// 滚动都能移动轮盘高亮，且轮盘关闭后立即恢复各窗口的正常滚动。
    /// </summary>
    public void AttachModeWheelCapture(IGlobalMouseWheelService mouseWheelService)
    {
        ArgumentNullException.ThrowIfNull(mouseWheelService);

        if (!ReferenceEquals(_mouseWheelService, mouseWheelService))
        {
            if (_mouseWheelService is not null)
            {
                _mouseWheelService.WheelDelta -= OnGlobalMouseWheelDelta;
            }

            _mouseWheelService = mouseWheelService;
            _mouseWheelService.WheelDelta += OnGlobalMouseWheelDelta;
        }

        if (ViewModel is null)
        {
            return;
        }

        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        SetGlobalWheelCaptureActive(ViewModel.IsModeWheelOpen);
    }

    /// <summary>设置保存后由 App 下发最新键位与 Esc 行为；未完成的长按状态一并取消。</summary>
    public void ApplyConfiguration(
        ShortcutCatalog shortcuts,
        bool hideOnEscape,
        ScreenOffset searchBarOffset)
    {
        ArgumentNullException.ThrowIfNull(shortcuts);

        if (!ReferenceEquals(_shortcuts, shortcuts))
        {
            _shortcuts = shortcuts;
        }

        _hideOnEscape = hideOnEscape;
        _searchBarOffset = searchBarOffset;
        CancelModeKeyHold();

        // 位置改动立即生效：搜索框可见时当场移动，隐藏时下次呼出使用新位置。
        ApplySearchBarPosition();
    }

    /// <summary>隐藏到托盘；应用保持运行，等待全局快捷键或托盘菜单唤回。</summary>
    public void HideToTray()
    {
        _emojiInput.Cancel();
        EmojiPopup.IsOpen = false;
        CancelModeKeyHold();
        ViewModel.CancelModeWheel();
        ViewModel.OnWindowHidden();
        DictionaryPopup.IsOpen = false;
        Hide();
    }

    /// <summary>从托盘/全局快捷键唤出：显示、恢复、激活并聚焦输入框。</summary>
    public void ShowFromTray()
    {
        _emojiInput.Cancel();
        _emojiInput.CaptureTarget(preserveExisting: IsVisible && IsActive);
        // 先摆好位置再显示，避免启动瞬间出现在系统默认位置后跳动；
        // 显示后再应用一次，覆盖平台窗口刚创建时可能忽略初始坐标的情况。
        ApplySearchBarPosition();

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        ApplySearchBarPosition();
        Activate();
        QueryBox.Focus();
        QueryBox.CaretIndex = QueryBox.Text?.Length ?? 0;
        ViewModel.OnWindowShown();
        DictionaryPopup.IsOpen = ViewModel.IsDictionaryPopupOpen;
        EmojiPopup.IsOpen = ViewModel.IsEmojiPopupOpen;
    }

    /// <summary>
    /// 把窗口摆到主显示器工作区：默认居中，叠加配置的 DIP 偏移，最后整体夹回工作区内。
    /// 主显示器不可用（例如无头测试）时保持系统默认位置，行为与改动前一致。
    /// </summary>
    private void ApplySearchBarPosition()
    {
        if (Screens.Primary is not { } screen)
        {
            return;
        }

        var workArea = screen.WorkingArea;
        var placement = SearchBarPlacement.Compute(
            workArea.X,
            workArea.Y,
            workArea.Width,
            workArea.Height,
            Width,
            Height,
            screen.Scaling,
            _searchBarOffset);

        Position = new PixelPoint(placement.X, placement.Y);
        ApplyOverlayDirection(placement.OverlaysAbove);
    }

    /// <summary>
    /// 搜索框落在屏幕下半部时，词典候选浮层与模式轮盘改为向上弹出，避免被屏幕底边裁掉。
    /// </summary>
    private void ApplyOverlayDirection(bool overlaysAbove)
    {
        var placement = overlaysAbove
            ? PopupPlacementMode.Top
            : PopupPlacementMode.Bottom;
        var verticalOffset = overlaysAbove ? -OverlayGap : OverlayGap;

        ApplicationWarningPopup.Placement = overlaysAbove ? PopupPlacementMode.Bottom : PopupPlacementMode.Top;
        ApplicationWarningPopup.VerticalOffset = -verticalOffset;
        EmojiPopup.Placement = placement;
        EmojiPopup.VerticalOffset = verticalOffset;
        DictionaryPopup.Placement = placement;
        DictionaryPopup.VerticalOffset = verticalOffset;
        ModeWheelPopup.Placement = placement;
        ModeWheelPopup.VerticalOffset = verticalOffset;
        ModeWheelPopup.HorizontalOffset = ModeWheelHorizontalOffset;
    }

    private void OnActivated(object? sender, EventArgs e) => _lastActivatedUtc = DateTime.UtcNow;

    /// <summary>鼠标点击其它窗口/桌面使搜索框失焦时，按“点击外部即隐藏”收起。</summary>
    private void OnDeactivated(object? sender, EventArgs e)
    {
        // 短暂宽限期避免窗口刚 Show 时被其它前台窗口抢焦点导致立即隐藏。
        if (IsVisible
            && !_emojiInput.IsBusy
            && _lastActivatedUtc != DateTime.MinValue
            && DateTime.UtcNow - _lastActivatedUtc > TimeSpan.FromMilliseconds(DeactivationGraceMs))
        {
            HideToTray();
        }
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        _emojiInput.Cancel();
        EmojiPopup.IsOpen = false;
        // 托盘常驻应用：关闭请求（Alt+F4 等）一律转为隐藏。
        e.Cancel = true;
        CancelModeKeyHold();
        ViewModel.CancelModeWheel();
        ViewModel.OnWindowHidden();
        DictionaryPopup.IsOpen = false;
        Hide();
    }

    /// <summary>鼠标左键在候选行上释放时打开对应词条详情。</summary>
    private void OnEmojiSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: { } selected } list)
            list.ScrollIntoView(selected);
    }

    private void OnEmojiCategoryPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (EmojiCategoriesList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
        {
            scroll.Offset = scroll.Offset.WithX(Math.Clamp(scroll.Offset.X - (e.Delta.X + e.Delta.Y) * 48,
                0, Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width)));
            e.Handled = true;
        }
    }

    private void OnEmojiCandidatePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left && e.Source is Visual source
            && (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is { DataContext: EmojiCandidateViewModel candidate }
            && ViewModel.Emoji is { } emoji)
        {
            var index = emoji.Candidates.IndexOf(candidate);
            if (index < 0 || _emojiInput.IsBusy)
                return;
            emoji.SelectedIndex = index;
            _ = InsertEmojiAsync();
            e.Handled = true;
        }
    }
    private void OnEmojiVariantsClick(object? sender, RoutedEventArgs e) => ViewModel.Emoji?.OpenVariants();
    private void OnEmojiCopyClick(object? sender, RoutedEventArgs e) => _ = CopyEmojiAsync();
    public async Task CopyEmojiAsync()
    {
        if (_emojiInput.IsBusy || ViewModel.Emoji is not { } emoji || Clipboard is not { } clipboard)
            return;
        try
        {
            if (await emoji.GetSelectionAsync(CancellationToken.None) is not { } selected)
                return;
            await clipboard.SetTextAsync(selected.Entry.Sequence);
            await emoji.RecordAsync(selected.Entry.Sequence);
            emoji.ReportCopied();
        }
        catch (Exception) { emoji.ReportCopyFailed(); }
    }
    public Task InsertEmojiAsync()
    {
        if (!ViewModel.IsEmojiPopupOpen || ViewModel.Emoji is not { } emoji)
            return Task.CompletedTask;
        return _emojiInput.InsertAsync(emoji,
            () => { Activate(); QueryBox.Focus(); EmojiPopup.IsOpen = ViewModel.IsEmojiPopupOpen; },
            HideToTray);
    }

    private void OnDictionaryCandidatePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left
            && e.Source is Visual source
            && source.FindAncestorOfType<ListBoxItem>() is { DataContext: DictionaryCandidateViewModel candidate })
        {
            ViewModel.OpenDictionaryCandidate(candidate);
            e.Handled = true;
        }
    }

    private void OnWebDictionaryLinkClick(object? sender, RoutedEventArgs e)
    {
        ViewModel.OpenWebDictionary();
        e.Handled = true;
    }

    private void OnDictionaryPopupPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // 鼠标只是候补：点击浮层后立即把输入焦点还给搜索框。
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && !_emojiInput.IsBusy)
                QueryBox.Focus();
        }, DispatcherPriority.Input);
    }

    private void OnModeKeyHoldTimerTick(object? sender, EventArgs e)
    {
        _modeKeyHoldTimer.Stop();
        if (!_modeKeyDown || _suppressModeKeyRelease)
        {
            return;
        }

        ViewModel.OpenModeWheel();
        _modeWheelOpened = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            if (ViewModel.IsModeWheelOpen)
            {
                CancelModeWheelAndSuppressModeKeyRelease();
                e.Handled = true;
                return;
            }

            if (ViewModel.IsEmojiMode && ViewModel.Emoji?.CancelVariants() == true)
            {
                e.Handled = true;
                return;
            }

            if (_hideOnEscape)
            {
                HideToTray();
                e.Handled = true;
            }

            return;
        }

        if (IsModeSwitchKey(e.Key, e.KeyModifiers))
        {
            OnModeSwitchKeyDown(e);
            return;
        }

        if (ShortcutInputMapper.TryCreate(e.Key, e.KeyModifiers, out var pressed)
            && _shortcuts.FindAction(pressed) is { } action)
        {
            HandleShortcutAction(action, e);
            return;
        }

        if (!ViewModel.IsModeWheelOpen && ViewModel.Emoji is { IsGrid: true } emoji && ViewModel.IsEmojiMode
            && e.Key is Key.Left or Key.Right)
        {
            var direction = e.Key == Key.Left ? -1 : 1;
            if (e.KeyModifiers == KeyModifiers.Alt)
                emoji.MoveCategory(direction);
            else if (e.KeyModifiers == KeyModifiers.None)
                emoji.MoveSelection(direction);
            else
                return;
            e.Handled = true;
        }
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (!_modeKeyDown || !IsModeSwitchKey(e.Key, e.KeyModifiers))
        {
            return;
        }

        _modeKeyHoldTimer.Stop();
        e.Handled = true;

        var opened = _modeWheelOpened;
        var suppress = _suppressModeKeyRelease;
        _modeKeyDown = false;
        _modeWheelOpened = false;
        _suppressModeKeyRelease = false;

        if (suppress)
        {
            return;
        }

        if (opened)
        {
            ViewModel.CommitModeWheel();
        }
        else
        {
            ViewModel.CycleMode();
        }
    }

    private void OnModeSwitchKeyDown(KeyEventArgs e)
    {
        _emojiInput.Cancel();
        e.Handled = true;
        if (_modeKeyDown)
        {
            // 按住期间的系统自动重复：轮盘打开后忽略，未到阈值时保持计时。
            return;
        }

        _modeKeyDown = true;
        _modeWheelOpened = false;
        _suppressModeKeyRelease = false;
        _modeKeyHoldTimer.Stop();
        _modeKeyHoldTimer.Start();
    }

    private void HandleShortcutAction(ShortcutAction action, RoutedEventArgs e)
    {
        if (ViewModel.IsModeWheelOpen)
        {
            HandleModeWheelAction(action, e);
            return;
        }

        switch (action)
        {
            case ShortcutAction.EmojiVariants when ViewModel.IsEmojiMode:
                ViewModel.Emoji?.OpenVariants();
                e.Handled = true;
                break;
            case ShortcutAction.CopyEmoji when ViewModel.IsEmojiMode:
                _ = CopyEmojiAsync();
                e.Handled = true;
                break;
            case ShortcutAction.SelectPrevious when ViewModel.IsEmojiMode:
                ViewModel.Emoji?.MoveVertical(-1);
                e.Handled = true;
                break;
            case ShortcutAction.SelectNext when ViewModel.IsEmojiMode:
                ViewModel.Emoji?.MoveVertical(1);
                e.Handled = true;
                break;
            case ShortcutAction.Execute when ViewModel.IsEmojiMode:
                _ = InsertEmojiAsync();
                e.Handled = true;
                break;
            case ShortcutAction.Execute:
                if (ViewModel.ExecuteCurrent())
                {
                    // 搜索执行成功后自动隐藏，等待全局快捷键/托盘再次唤出。
                    HideToTray();
                }

                e.Handled = true;
                break;
            case ShortcutAction.SelectPrevious when ViewModel.IsDictionaryMode:
                ViewModel.MoveDictionarySelection(-1);
                e.Handled = true;
                break;
            case ShortcutAction.SelectNext when ViewModel.IsDictionaryMode:
                ViewModel.MoveDictionarySelection(1);
                e.Handled = true;
                break;
        }
    }

    private void HandleModeWheelAction(ShortcutAction action, RoutedEventArgs e)
    {
        switch (action)
        {
            case ShortcutAction.SelectPrevious:
                ViewModel.MoveModeWheelSelection(-1);
                break;
            case ShortcutAction.SelectNext:
                ViewModel.MoveModeWheelSelection(1);
                break;
            case ShortcutAction.Execute:
                ViewModel.CommitModeWheel();
                _modeWheelOpened = false;
                _suppressModeKeyRelease = _modeKeyDown;
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private bool IsModeSwitchKey(Key key, KeyModifiers modifiers)
        => modifiers == KeyModifiers.None
            && _shortcuts.TryGetBinding(ShortcutAction.CycleMode, out var binding)
            && binding.Modifiers == ShortcutModifiers.None
            && string.Equals(
                binding.Key,
                ShortcutInputMapper.ToKeyToken(key),
                StringComparison.Ordinal);

    private void CancelModeKeyHold()
    {
        _modeKeyHoldTimer.Stop();
        _modeKeyDown = false;
        _modeWheelOpened = false;
        _suppressModeKeyRelease = false;
    }

    private void CancelModeWheelAndSuppressModeKeyRelease()
    {
        ViewModel.CancelModeWheel();
        _modeWheelOpened = false;
        _suppressModeKeyRelease = _modeKeyDown;
    }

    private void OnModeWheelItemPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: SearchMode mode }
            && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ViewModel.CommitModeWheel(mode);
            _modeWheelOpened = false;
            _suppressModeKeyRelease = _modeKeyDown;
            e.Handled = true;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(
                e.PropertyName,
                nameof(MainWindowViewModel.IsModeWheelOpen),
                StringComparison.Ordinal))
        {
            SetGlobalWheelCaptureActive(ViewModel.IsModeWheelOpen);
        }
    }

    private void OnGlobalMouseWheelDelta(int delta)
    {
        if (ViewModel.IsModeWheelOpen)
        {
            ViewModel.MoveModeWheelSelection(delta > 0 ? -1 : 1);
        }
    }

    private void SetGlobalWheelCaptureActive(bool active)
    {
        var service = _mouseWheelService;
        if (service is null)
        {
            return;
        }

        if (active)
        {
            service.TryStart();
        }
        else
        {
            service.Stop();
        }
    }

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var properties = e.GetCurrentPoint(this).Properties;
        if (!properties.IsXButton1Pressed && !properties.IsXButton2Pressed)
        {
            return;
        }

        if (ShortcutInputMapper.TryCreatePointer(e.KeyModifiers, properties, out var pressed)
            && _shortcuts.FindAction(pressed) is { } action
            && action is not (ShortcutAction.ToggleVisibility or ShortcutAction.ShowEmoji))
        {
            // 全局呼出/隐藏由系统热键处理；框内动作在这里直接分发。
            HandleShortcutAction(action, e);
        }
    }

    private void OnCapsulePointerWheelChanged(object? sender, PointerWheelEventArgs e) => OnModeWheelScrolled(e);

    private void OnModeWheelPointerWheelChanged(object? sender, PointerWheelEventArgs e) => OnModeWheelScrolled(e);

    private void OnModeWheelScrolled(PointerWheelEventArgs e)
    {
        if (!ViewModel.IsModeWheelOpen)
        {
            // 模式键按住期间滚动：立即呼出轮盘，并把这次滚动用于移动高亮。
            if (_modeKeyDown && !_suppressModeKeyRelease)
            {
                _modeKeyHoldTimer.Stop();
                ViewModel.OpenModeWheel();
                _modeWheelOpened = true;
            }
            else
            {
                return;
            }
        }

        ViewModel.MoveModeWheelSelection(e.Delta.Y > 0 ? -1 : 1);
        e.Handled = true;
    }

    private void OnCapsulePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // 点击胶囊任意位置（含右侧模式标签）都把输入焦点还给输入框。
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            QueryBox.Focus();
        }
    }
}
