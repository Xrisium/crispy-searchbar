using System.ComponentModel;
using System.Runtime.CompilerServices;
using CrispySearchbar.Core.Configuration;
using CrispySearchbar.Core.Dictionary;
using CrispySearchbar.Core.History;
using CrispySearchbar.Core.Localization;
using CrispySearchbar.Core.Modes;
using CrispySearchbar.Core.Search;
using CrispySearchbar.Dictionary;

namespace CrispySearchbar.ViewModels;

/// <summary>主窗口视图模型：负责当前模式、查询文本与执行动作。</summary>
public sealed partial class MainWindowViewModel : INotifyPropertyChanged
{
    private AppStrings _strings;

    private IReadOnlyList<SearchMode> _modes;
    private readonly Action<string> _openUrl;
    private bool _clearQueryOnHide;

    private int _modeIndex;
    private (string ModeKey, string Query)? _beforeEmoji;
    private bool _isSearchBarVisible;
    private bool _isModeWheelOpen;
    private int _modeWheelSelectedIndex;
    private string _query = string.Empty;

    public MainWindowViewModel(
        AppStrings strings,
        IReadOnlyList<SearchMode> modes,
        Action<string> openUrl,
        bool clearQueryOnHide = true,
        string? dictionaryEmptyHint = null,
        Func<Task<DictionaryLoadResult>>? loadDictionary = null,
        EmojiModeViewModel? emoji = null,
        Func<DictionaryQueryDirection, Task<DictionaryLoadResult>>? loadDirection = null,
        DictionaryNotebook? dictionaryNotebook = null,
        bool rememberDictionaryHistory = false)
    {
        ArgumentNullException.ThrowIfNull(strings);
        _strings = strings;
        Emoji = emoji;
        _modes = modes;
        _openUrl = openUrl;
        _clearQueryOnHide = clearQueryOnHide;
        _dictionaryEmptyHint = dictionaryEmptyHint ?? strings.DictionaryEmptyHint;
        _loadDictionary = loadDictionary;
        _loadDirection = loadDirection;
        _dictionaryNotebook = dictionaryNotebook;
        ConfigureDictionaryHistory(rememberDictionaryHistory);
        _dictionaryHint = _dictionaryEmptyHint;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string ApplicationWarning { get; private set; } = "";
    public bool HasApplicationWarning => IsSearchBarVisible && !IsModeWheelOpen && !string.IsNullOrEmpty(ApplicationWarning);
    public void SetApplicationWarning(string text)
    { ApplicationWarning = text; OnPropertyChanged(nameof(ApplicationWarning)); OnPropertyChanged(nameof(HasApplicationWarning)); }


    /// <summary>设置保存后由 App 调用，运行期切换语言/模式/隐藏行为，不重建窗口。</summary>
    public void ApplyConfiguration(
        AppStrings strings,
        IReadOnlyList<SearchMode> modes,
        bool clearQueryOnHide,
        string? dictionaryEmptyHint = null,
        bool? rememberDictionaryHistory = null)
    {
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(modes);

        var previousModeKey = _modes.Count > 0 ? _modes[_modeIndex].Key : null;
        _strings = strings;
        OnPropertyChanged(nameof(DictionaryTexts));
        OnPropertyChanged(nameof(DictionaryWebDefinitionText));
        if (rememberDictionaryHistory is { } remember)
            ConfigureDictionaryHistory(remember);
        _modes = modes;
        _clearQueryOnHide = clearQueryOnHide;
        _dictionaryEmptyHint = dictionaryEmptyHint ?? strings.DictionaryEmptyHint;
        if (_modes.Count > 0)
        {
            var preservedIndex = previousModeKey is null
                ? -1
                : FindModeIndexByKey(previousModeKey);
            _modeIndex = preservedIndex >= 0 ? preservedIndex : 0;
        }

        OnPropertyChanged(nameof(CurrentMode));
        OnPropertyChanged(nameof(Modes));
        OnPropertyChanged(nameof(IsEmojiMode));
        OnPropertyChanged(nameof(IsEmojiPopupOpen));
        Emoji?.Update(Query, IsSearchBarVisible && IsEmojiMode);

        RefreshDictionary();
    }

    public SearchMode CurrentMode => _modes[_modeIndex];

    public IReadOnlyList<SearchMode> Modes => _modes;

    public bool IsModeWheelOpen
    {
        get => _isModeWheelOpen;
        private set
        {
            if (_isModeWheelOpen == value)
            {
                return;
            }

            _isModeWheelOpen = value;
            if (value)
                _pendingLookup = PendingLookup.None;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDictionaryPopupOpen));
            OnPropertyChanged(nameof(IsEmojiPopupOpen));
            OnPropertyChanged(nameof(HasApplicationWarning));
        }
    }

    public int ModeWheelSelectedIndex
    {
        get => _modeWheelSelectedIndex;
        set
        {
            if (_modeWheelSelectedIndex == value)
            {
                return;
            }

            _modeWheelSelectedIndex = value;
            OnPropertyChanged();
        }
    }

    public EmojiModeViewModel? Emoji { get; private set; }

    internal void SetEmoji(EmojiModeViewModel? emoji)
    {
        if (ReferenceEquals(Emoji, emoji))
            return;
        Emoji = emoji;
        OnPropertyChanged(nameof(Emoji));
        OnPropertyChanged(nameof(IsEmojiPopupOpen));
    }
    public bool IsEmojiMode => CurrentMode.Key == "emoji";
    public bool IsEmojiPopupOpen => IsSearchBarVisible && IsEmojiMode && !IsModeWheelOpen && Emoji is not null;
    public bool SelectMode(string key)
    {
        var index = FindModeIndexByKey(key);
        if (index < 0) return false;
        SetMode(index); return true;
    }

    /// <summary>只有全局直达 Emoji 是临时切换。Tab 和轮盘仍会记住用户明确选中的模式。</summary>
    public bool SelectTemporaryEmojiMode()
    {
        if (IsEmojiMode)
            return true;
        var previous = (CurrentMode.Key, Query);
        if (!SelectMode(ModePreferenceDefaults.Emoji))
            return false;
        _beforeEmoji = previous;
        Query = string.Empty;
        return true;
    }

    /// <summary>搜索框窗口当前是否显示；由主窗口在显示/隐藏时同步。</summary>
    public bool IsSearchBarVisible
    {
        get => _isSearchBarVisible;
        private set
        {
            if (_isSearchBarVisible == value)
            {
                return;
            }

            _isSearchBarVisible = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDictionaryPopupOpen));
            OnPropertyChanged(nameof(IsEmojiPopupOpen));
            OnPropertyChanged(nameof(HasApplicationWarning));
        }
    }

    public string Query
    {
        get => _query;
        set
        {
            if (_query == value)
            {
                return;
            }

            _query = value;
            OnPropertyChanged();
            Emoji?.Update(value, IsSearchBarVisible && IsEmojiMode);

            if (IsDictionaryMode && IsSearchBarVisible)
            {
                _ = SearchDictionaryAsync();
            }
        }
    }

    /// <summary>轻按切换模式，按住 Shift 时按相反方向循环。</summary>
    public void CycleMode(bool reverse = false)
        => SetMode((_modeIndex + (reverse ? _modes.Count - 1 : 1)) % _modes.Count);

    /// <summary>长按 Tab 打开模式轮盘，高亮当前模式。</summary>
    public void OpenModeWheel()
    {
        if (IsModeWheelOpen || _modes.Count == 0)
        {
            return;
        }

        IsModeWheelOpen = true;
        ModeWheelSelectedIndex = _modeIndex;
    }

    /// <summary>在轮盘内移动高亮，支持首尾循环。</summary>
    public void MoveModeWheelSelection(int delta)
    {
        var count = _modes.Count;
        if (!IsModeWheelOpen || count == 0)
        {
            return;
        }

        var current = ModeWheelSelectedIndex >= 0 ? ModeWheelSelectedIndex : _modeIndex;
        ModeWheelSelectedIndex = ((current + delta) % count + count) % count;
    }

    /// <summary>松开 Tab / Enter / 点击：切换到指定（或高亮）模式并关闭轮盘。</summary>
    public void CommitModeWheel(SearchMode? mode = null)
    {
        if (!IsModeWheelOpen)
        {
            return;
        }

        IsModeWheelOpen = false;
        var index = mode is null ? ModeWheelSelectedIndex : FindModeIndex(mode);
        if (index >= 0 && index < _modes.Count)
        {
            SetMode(index);
        }
    }

    /// <summary>Esc：关闭轮盘，保持当前模式。</summary>
    public void CancelModeWheel() => IsModeWheelOpen = false;

    private int FindModeIndex(SearchMode mode)
    {
        for (var i = 0; i < _modes.Count; i++)
        {
            if (_modes[i] == mode)
            {
                return i;
            }
        }

        return -1;
    }

    private int FindModeIndexByKey(string key)
    {
        for (var i = 0; i < _modes.Count; i++)
        {
            if (string.Equals(_modes[i].Key, key, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private void SetMode(int index)
    {
        if (index < 0 || index >= _modes.Count || index == _modeIndex)
        {
            return;
        }

        _beforeEmoji = null;
        _modeIndex = index;
        OnPropertyChanged(nameof(CurrentMode));
        OnModeChanged();
    }

    /// <summary>
    /// Enter 键执行当前动作。网页/询问 DeepSeek 模式在浏览器打开结果；
    /// 词典模式打开详情。返回是否应隐藏搜索框。
    /// </summary>
    public bool ExecuteCurrent()
    {
        var mode = CurrentMode;
        if (mode.Key == DictionaryModeKey)
        {
            OpenSelectedDictionaryEntry();
            return false;
        }

        if (mode.UrlTemplate is null)
        {
            return false;
        }

        var query = Query.Trim();
        if (query.Length == 0)
        {
            return false;
        }

        _openUrl(OpenUrlBuilder.Build(mode.UrlTemplate, query));
        return true;
    }

    /// <summary>窗口隐藏时按配置决定是否清空已输入内容。</summary>
    public void OnWindowHidden()
    {
        IsSearchBarVisible = false;
        Emoji?.Update(Query, false);
        if (_beforeEmoji is { } previous && IsEmojiMode)
        {
            _beforeEmoji = null;
            if (SelectMode(previous.ModeKey) && !_clearQueryOnHide)
                Query = previous.Query;
        }
        if (_clearQueryOnHide)
            Query = string.Empty;
        if (IsDictionaryMode)
            ClearDictionaryState();
    }

    /// <summary>窗口重新显示时刷新词典状态，避免残留详情或过期候选。</summary>
    public void OnWindowShown()
    {
        IsSearchBarVisible = true;
        Emoji?.Update(Query, IsEmojiMode);
        if (IsDictionaryMode)
            RefreshDictionary();
    }

    private void OnModeChanged()
    {
        OnPropertyChanged(nameof(IsEmojiMode));
        OnPropertyChanged(nameof(IsEmojiPopupOpen));
        Emoji?.Update(Query, IsSearchBarVisible && IsEmojiMode);
        RefreshDictionary();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
