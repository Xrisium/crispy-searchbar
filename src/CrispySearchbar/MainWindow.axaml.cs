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
    private SearchBarScreen _searchBarScreen = SearchBarScreen.Primary;
    private bool? _overlaysAbove;
    private EmojiInputCoordinator _emojiInput;
    private bool _allowClose;
    private bool _hideOnEscape = true;
    private string? _heldModeKey;
    private bool _reverseModeSwitch;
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
        AddHandler(PointerReleasedEvent, OnWindowPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        ModeWheelList.AddHandler(PointerReleasedEvent, OnModeWheelItemPointerReleased,
            RoutingStrategies.Bubble, handledEventsToo: true);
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
        ScreenOffset searchBarOffset,
        SearchBarScreen searchBarScreen = SearchBarScreen.Primary)
    {
        ArgumentNullException.ThrowIfNull(shortcuts);

        if (!ReferenceEquals(_shortcuts, shortcuts))
        {
            _shortcuts = shortcuts;
        }

        _hideOnEscape = hideOnEscape;
        _searchBarOffset = searchBarOffset;
        _searchBarScreen = searchBarScreen;
        CancelModeKeyHold();
        ViewModel.CancelModeWheel();

        // 位置改动立即生效：搜索框可见时当场移动，隐藏时下次呼出使用新位置。
        if (IsVisible)
        {
            ApplySearchBarPosition(SearchBarScreenSelector.Resolve(Screens, _searchBarScreen));
        }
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
        CancelModeKeyHold();
        ViewModel.CancelModeWheel();
        // 必须在 Show/Activate 前取得原前台窗口的屏幕，两次摆放都使用同一屏幕。
        var screen = SearchBarScreenSelector.Resolve(Screens, _searchBarScreen);
        // 先摆好位置再显示，避免启动瞬间出现在系统默认位置后跳动；
        // 显示后再应用一次，覆盖平台窗口刚创建时可能忽略初始坐标的情况。
        ApplySearchBarPosition(screen);

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        ApplySearchBarPosition(screen);
        Activate();
        QueryBox.Focus();
        QueryBox.CaretIndex = QueryBox.Text?.Length ?? 0;
        ViewModel.OnWindowShown();
        DictionaryPopup.IsOpen = ViewModel.IsDictionaryPopupOpen;
        EmojiPopup.IsOpen = ViewModel.IsEmojiPopupOpen;
    }

    /// <summary>
    /// 在目标显示器工作区居中，叠加配置的 DIP 偏移，最后整体夹回工作区内。
    /// 无可用显示器时保持系统默认位置。
    /// </summary>
    private void ApplySearchBarPosition(Avalonia.Platform.Screen? screen)
    {
        if (screen is null)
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

        var target = new PixelPoint(placement.X, placement.Y);
        if (Position != target)
            Position = target;
        if (_overlaysAbove != placement.OverlaysAbove)
        {
            _overlaysAbove = placement.OverlaysAbove;
            ApplyOverlayDirection(placement.OverlaysAbove);
        }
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
        // 即使在刚呼出的宽限期内失焦，也不能继续拦截其它窗口的滚轮。
        CancelModeKeyHold();
        ViewModel.CancelModeWheel();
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

    private void OnCandidateSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { IsVisible: true, SelectedItem: { } selected } list)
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
            && (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is { DataContext: DictionaryCandidateViewModel candidate })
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

    private void OnDictionaryFavoriteClick(object? sender, RoutedEventArgs e) => ViewModel.ToggleDictionaryFavorite();

    private void OnClearDictionaryHistoryClick(object? sender, RoutedEventArgs e) => ViewModel.ClearDictionaryHistory();

    private void OnDictionaryBackClick(object? sender, RoutedEventArgs e)
    {
        ViewModel.CloseDictionaryDetail();
        QueryBox.Focus();
    }

    private void OnDictionaryWordClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string word })
        {
            ViewModel.LookupDictionaryWord(word);
            QueryBox.Focus();
            QueryBox.CaretIndex = word.Length;
        }
    }

    private void OnDictionaryPopupPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // 释义需保留拖选和 Ctrl+C 的焦点。
        if (e.Source is SelectableTextBlock
            || e.Source is Visual source && source.FindAncestorOfType<SelectableTextBlock>() is not null)
            return;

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
        if (_heldModeKey is null || _suppressModeKeyRelease)
        {
            return;
        }

        ViewModel.OpenModeWheel();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (e.KeyModifiers == KeyModifiers.None
            || (ViewModel.IsModeWheelOpen && _reverseModeSwitch && e.KeyModifiers == KeyModifiers.Shift)))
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

            if (ViewModel.IsDictionaryMode && ViewModel.CloseDictionaryDetail())
            {
                QueryBox.Focus();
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

        if (ShortcutInputMapper.TryCreate(e.Key, e.KeyModifiers, out var pressed)
            && TryHandleShortcut(pressed, e))
        {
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
        => ReleaseModeKey(ShortcutInputMapper.ToKeyToken(e.Key), e);

    private void ReleaseModeKey(string? key, RoutedEventArgs e)
    {
        // 仅配对主键，允许 Shift 在主键之前松开，或在按下之后才被按住。
        if (_heldModeKey is null || _heldModeKey != key)
        {
            return;
        }

        e.Handled = true;
        var reverse = _reverseModeSwitch;
        var suppress = _suppressModeKeyRelease;
        CancelModeKeyHold();

        if (suppress)
        {
            return;
        }

        if (ViewModel.IsModeWheelOpen)
        {
            ViewModel.CommitModeWheel();
        }
        else
        {
            ViewModel.CycleMode(reverse);
        }
    }

    private bool TryHandleShortcut(ShortcutBinding pressed, RoutedEventArgs e)
    {
        if (_heldModeKey == pressed.Key)
        {
            // 系统自动重复不能重启长按计时或触发其它组合键。
            e.Handled = true;
            return true;
        }

        var action = _shortcuts.FindAction(pressed);
        // 长按 Shift+模式键时，不必先松开 Shift 才能用方向键和执行键。
        if (action is null && ViewModel.IsModeWheelOpen && _reverseModeSwitch
            && pressed.Modifiers == ShortcutModifiers.Shift)
        {
            var unshifted = _shortcuts.FindAction(pressed with { Modifiers = ShortcutModifiers.None });
            if (unshifted is ShortcutAction.SelectPrevious or ShortcutAction.SelectNext or ShortcutAction.Execute)
                action = unshifted;
        }

        // 显式绑定具有优先权，例如用户把 Shift+Tab 设为另一项操作。
        var reverse = action is null && pressed.Modifiers == ShortcutModifiers.Shift
            && _shortcuts.TryGetBinding(ShortcutAction.CycleMode, out var modeKey)
            && modeKey.Modifiers == ShortcutModifiers.None && modeKey.Key == pressed.Key;
        if (action == ShortcutAction.CycleMode || reverse)
        {
            _emojiInput.Cancel();
            e.Handled = true;
            _heldModeKey = pressed.Key;
            _reverseModeSwitch = reverse;
            _suppressModeKeyRelease = ViewModel.IsModeWheelOpen;
            if (ViewModel.IsModeWheelOpen)
                ViewModel.MoveModeWheelSelection(reverse ? -1 : 1);
            else
                _modeKeyHoldTimer.Start();
            return true;
        }

        if (action is null || ShortcutDefaults.IsGlobal(action.Value))
            return false;

        HandleShortcutAction(action.Value, e);
        return true;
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
                _suppressModeKeyRelease = _heldModeKey is not null;
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void CancelModeKeyHold()
    {
        _modeKeyHoldTimer.Stop();
        _heldModeKey = null;
        _reverseModeSwitch = false;
        _suppressModeKeyRelease = false;
    }

    private void CancelModeWheelAndSuppressModeKeyRelease()
    {
        ViewModel.CancelModeWheel();
        _suppressModeKeyRelease = _heldModeKey is not null;
    }

    private void OnModeButtonClick(object? sender, RoutedEventArgs e)
    {
        QueryBox.Focus();
        if (ViewModel.IsModeWheelOpen)
            CancelModeWheelAndSuppressModeKeyRelease();
        else
        {
            _emojiInput.Cancel();
            ViewModel.OpenModeWheel();
        }
    }

    private void OnModeWheelItemPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left && e.Source is Visual source
            && (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is { DataContext: SearchMode mode })
        {
            ViewModel.CommitModeWheel(mode);
            _suppressModeKeyRelease = _heldModeKey is not null;
            QueryBox.Focus();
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
        if (properties.IsLeftButtonPressed && ViewModel.IsModeWheelOpen && e.Source is Visual source
            && source != ModeButton && !ModeButton.IsVisualAncestorOf(source)
            && source != ModeWheelList && !ModeWheelList.IsVisualAncestorOf(source))
        {
            CancelModeWheelAndSuppressModeKeyRelease();
        }

        if (properties.PointerUpdateKind is PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed
            && ShortcutInputMapper.TryCreatePointer(e.KeyModifiers, properties, out var pressed))
        {
            TryHandleShortcut(pressed, e);
        }
    }

    private void OnWindowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton is MouseButton.XButton1 or MouseButton.XButton2)
            ReleaseModeKey(e.InitialPressMouseButton.ToString(), e);
    }

    private void OnCapsulePointerWheelChanged(object? sender, PointerWheelEventArgs e) => OnModeWheelScrolled(e);

    private void OnModeWheelPointerWheelChanged(object? sender, PointerWheelEventArgs e) => OnModeWheelScrolled(e);

    private void OnModeWheelScrolled(PointerWheelEventArgs e)
    {
        if (!ViewModel.IsModeWheelOpen)
        {
            // 模式键按住期间滚动：立即呼出轮盘，并把这次滚动用于移动高亮。
            if (_heldModeKey is not null && !_suppressModeKeyRelease)
            {
                _modeKeyHoldTimer.Stop();
                ViewModel.OpenModeWheel();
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
