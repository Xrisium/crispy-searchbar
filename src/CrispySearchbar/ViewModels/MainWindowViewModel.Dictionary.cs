using Avalonia.Collections;
using CrispySearchbar.Core.Dictionary;
using CrispySearchbar.Core.History;
using CrispySearchbar.Core.Localization;
using CrispySearchbar.Core.Search;
using CrispySearchbar.Dictionary;

namespace CrispySearchbar.ViewModels;

public sealed partial class MainWindowViewModel
{
    public const int DictionaryMaxResults = 12;
    private const string DictionaryModeKey = "dictionary";

    private Func<DictionaryQueryDirection, Task<DictionaryLoadResult>>? _loadDirection;
    private Func<Task<DictionaryLoadResult>>? _loadDictionary;
    private Task<DictionaryLoadResult>? _dictionaryLoadTask;
    private CancellationTokenSource? _dictionaryQueryCts;
    private enum PendingLookup { None, Selected, Exact }
    private PendingLookup _pendingLookup;
    private int _dictionarySelectedIndex = -1;
    private string _dictionaryEmptyHint;
    private string _dictionaryHint;
    private readonly DictionaryNotebook? _dictionaryNotebook;
    private bool _rememberDictionaryHistory;

    public DictionaryTexts DictionaryTexts => _strings.Dictionary;

    public bool IsDictionaryMode => CurrentMode.Key == DictionaryModeKey;

    public bool IsDictionaryPanelOpen => IsDictionaryMode && !IsDictionaryDetailOpen;

    /// <summary>
    /// 候选浮层属于搜索框层级：搜索框本身不可见时，任何候选/详情浮层都不允许打开。
    /// </summary>
    public bool IsDictionaryPopupOpen => IsSearchBarVisible && IsDictionaryMode && !IsModeWheelOpen;

    public bool IsDictionaryDetailOpen => DictionaryDetailHit is not null;

    public string DictionaryHint
    {
        get => _dictionaryHint;
        private set
        {
            if (_dictionaryHint == value)
            {
                return;
            }

            _dictionaryHint = value;
            OnPropertyChanged();
        }
    }

    public AvaloniaList<DictionaryCandidateViewModel> DictionaryCandidates { get; } = [];

    public bool HasDictionaryCandidates => DictionaryCandidates.Count > 0;

    public bool ShowDictionaryHint => IsDictionaryPanelOpen && !HasDictionaryCandidates;

    public int DictionarySelectedIndex
    {
        get => _dictionarySelectedIndex;
        set
        {
            if (_dictionarySelectedIndex == value)
            {
                return;
            }

            _dictionarySelectedIndex = value;
            OnPropertyChanged();
        }
    }

    public DictionaryCandidateViewModel? DictionaryDetailHit { get; private set; }

    public string DictionaryDetailTitle => DictionaryDetailHit?.DetailTitle ?? string.Empty;

    public bool DictionaryDetailHasSubtitle => !string.IsNullOrWhiteSpace(DictionaryDetailSubtitle);

    public string DictionaryDetailSubtitle => DictionaryDetailHit?.DetailSubtitle ?? string.Empty;

    /// <summary>释义以“• ”分行预览，避免详情视图引入额外数据模板。</summary>
    public string DictionaryDetailDefinitionText
    {
        get
        {
            var definitions = DictionaryDetailHit?.Definitions;
            if (definitions is null || definitions.Count == 0)
            {
                return string.Empty;
            }

            return string.Join("\n", definitions.Select(definition => "• " + definition));
        }
    }

    public string DictionaryDetailSource => DictionaryDetailHit?.Source ?? string.Empty;

    public string DictionaryWebDefinitionText => _strings.DictionaryWebDefinitionText;

    public IReadOnlyList<string> DictionarySuggestions { get; private set; } = [];
    public bool HasDictionarySuggestions => DictionarySuggestions.Count > 0;
    public IReadOnlyList<DictionaryWordForm> DictionaryForms { get; private set; } = [];
    public bool HasDictionaryForms => DictionaryForms.Count > 0;
    public bool HasDictionaryNotebook => _dictionaryNotebook is not null;
    public bool CanClearDictionaryHistory => string.IsNullOrWhiteSpace(Query)
        && _rememberDictionaryHistory && _dictionaryNotebook?.History.Count > 0;
    public bool DictionaryStorageError { get; private set; }
    public string DictionaryFavoriteAction => _dictionaryNotebook?.Favorites.Contains(DictionaryDetailTitle) == true
        ? DictionaryTexts.Unfavorite : DictionaryTexts.Favorite;

    public void ReloadDictionarySource(Func<DictionaryQueryDirection, Task<DictionaryLoadResult>> loadDirection)
    {
        ArgumentNullException.ThrowIfNull(loadDirection);
        _loadDirection = loadDirection;
        _loadDictionary = null;
        _dictionaryLoadTask = null;
        RefreshDictionary();
    }

    public void ReloadDictionarySource(Func<Task<DictionaryLoadResult>> loadDictionary)
    {
        ArgumentNullException.ThrowIfNull(loadDictionary);
        _loadDirection = null;
        _loadDictionary = loadDictionary;
        _dictionaryLoadTask = null;
        RefreshDictionary();
    }

    private void RefreshDictionary()
    {
        if (IsDictionaryMode && IsSearchBarVisible)
            _ = SearchDictionaryAsync();
        else
            ClearDictionaryState();
    }

    private Task<DictionaryLoadResult> LoadDictionaryAsync(DictionaryQueryDirection direction)
        => _loadDirection?.Invoke(direction)
           ?? (_dictionaryLoadTask ??= _loadDictionary?.Invoke()
                ?? Task.FromResult(DictionaryLoadResult.MissingAll(_strings.DictionaryDataSourceNotConfigured)));

    public void MoveDictionarySelection(int delta)
    {
        if (!IsDictionaryMode || IsDictionaryDetailOpen || !HasDictionaryCandidates)
            return;

        var count = DictionaryCandidates.Count;
        DictionarySelectedIndex = DictionarySelectedIndex < 0
            ? (delta > 0 ? 0 : count - 1)
            : Math.Clamp(DictionarySelectedIndex + delta, 0, count - 1);
    }

    public bool OpenSelectedDictionaryEntry()
    {
        if (!IsDictionaryPopupOpen || IsDictionaryDetailOpen)
            return false;

        if (!HasDictionaryCandidates)
        {
            // 同一次查询只记一次执行意向。改词、切换模式、隐藏和更换词库都会取消。
            if (_dictionaryQueryCts is null)
                return false;
            _pendingLookup = PendingLookup.Selected;
            return true;
        }

        var hit = DictionaryCandidates[DictionarySelectedIndex >= 0 && DictionarySelectedIndex < DictionaryCandidates.Count
            ? DictionarySelectedIndex : 0];
        if (hit is SavedDictionaryWord)
        {
            // 收藏与历史仅保存词头，使用当前词库重查。
            LookupDictionaryWord(hit.DetailTitle);
            return true;
        }

        _pendingLookup = PendingLookup.None;
        DictionaryDetailHit = hit;
        DictionaryForms = hit is EnglishDictionaryCandidateViewModel english
            ? DictionaryWordForm.Parse(english.Entry, DictionaryTexts) : [];
        DictionarySelectedIndex = -1;
        if (_rememberDictionaryHistory && _dictionaryNotebook is not null)
            _ = ObserveSaveAsync(_dictionaryNotebook.RecordAsync(hit.DetailTitle));
        NotifyDictionaryState();
        return true;
    }

    public void LookupDictionaryWord(string word)
    {
        if (!IsDictionaryPopupOpen || string.IsNullOrWhiteSpace(word))
            return;

        Query = word;
        // 词形链接或收藏词条可能在现有词库中缺失，不自动打开其他前缀词。
        _pendingLookup = PendingLookup.Exact;
        if (HasDictionaryCandidates)
            CompletePendingLookup();
    }

    private void CompletePendingLookup()
    {
        var action = _pendingLookup;
        _pendingLookup = PendingLookup.None;
        if (action == PendingLookup.Selected || (action == PendingLookup.Exact
            && string.Equals(DictionaryCandidates[0].DetailTitle, Query, StringComparison.OrdinalIgnoreCase)))
            OpenSelectedDictionaryEntry();
    }

    public bool CloseDictionaryDetail()
    {
        if (DictionaryDetailHit is not { } hit)
            return false;

        // 候选仍属于同一次查询，返回时无需重新查词，保留键盘和滚动位置。
        DictionaryDetailHit = null;
        DictionaryForms = [];
        DictionarySelectedIndex = DictionaryCandidates.IndexOf(hit);
        NotifyDictionaryState();
        return true;
    }

    /// <summary>鼠标单击候选行时直接打开对应词条详情。</summary>
    public bool OpenDictionaryCandidate(DictionaryCandidateViewModel candidate)
    {
        var index = candidate is null ? -1 : DictionaryCandidates.IndexOf(candidate);
        if (index < 0)
        {
            return false;
        }

        DictionarySelectedIndex = index;
        return OpenSelectedDictionaryEntry();
    }

    /// <summary>按当前详情词条的方向与词头，在默认浏览器打开剑桥词典。</summary>
    public void OpenWebDictionary()
    {
        var hit = DictionaryDetailHit;
        var template = hit switch
        {
            ChineseDictionaryCandidateViewModel =>
                "https://dictionary.cambridge.org/dictionary/chinese-simplified-english/{0}",
            EnglishDictionaryCandidateViewModel =>
                "https://dictionary.cambridge.org/dictionary/english-chinese-simplified/{0}",
            _ => null,
        };

        if (template is not null && !string.IsNullOrWhiteSpace(hit?.DetailTitle))
        {
            _openUrl(OpenUrlBuilder.Build(template, hit.DetailTitle));
        }
    }

    private async Task SearchDictionaryAsync()
    {
        bool hadDetail = IsDictionaryDetailOpen;
        bool hadSuggestions = HasDictionarySuggestions;
        ResetDictionaryQuery();
        var query = Query;
        if (string.IsNullOrWhiteSpace(query))
        {
            ShowSavedWords();
            DictionaryHint = _dictionaryEmptyHint;
            NotifyDictionaryState();
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _dictionaryQueryCts = cancellation;
        var token = cancellation.Token;
        DictionaryHint = _strings.DictionaryLoadingHint;
        // Typing normally changes only the list. Avoid rebinding the hidden detail
        // panel and its word-form controls on every keypress.
        NotifyDictionaryState(includeDetails: hadDetail, includeSuggestions: hadSuggestions);

        try
        {
            var direction = DictionaryQueryClassifier.Detect(query);
            var result = await LoadDictionaryAsync(direction).WaitAsync(token);
            token.ThrowIfCancellationRequested();

            if (direction == DictionaryQueryDirection.ChineseToEnglish)
            {
                if (result.CedictIndex is not { } chinese)
                {
                    DictionaryHint = result.CedictMessage ?? _dictionaryEmptyHint;
                    return;
                }

                await SearchInStagesAsync(query,
                    includeSubstrings => chinese.Search(query, DictionaryMaxResults, token, includeSubstrings),
                    entry => new ChineseDictionaryCandidateViewModel(entry), token);
            }
            else
            {
                if (result.EcdictIndex is not { } english)
                {
                    DictionaryHint = result.EcdictMessage ?? _dictionaryEmptyHint;
                    return;
                }

                await SearchInStagesAsync(query,
                    includeSubstrings => english.Search(query, DictionaryMaxResults, token, includeSubstrings),
                    entry => new EnglishDictionaryCandidateViewModel(entry), token);
                if (!IsDictionaryDetailOpen && !string.Equals(DictionaryCandidates.FirstOrDefault()?.DetailTitle,
                        query.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    var suggestions = await Task.Run(() => english.Suggest(query, cancellationToken: token), token);
                    token.ThrowIfCancellationRequested();
                    DictionarySuggestions = suggestions.Select(entry => entry.Word).ToArray();
                    OnPropertyChanged(nameof(DictionarySuggestions));
                    OnPropertyChanged(nameof(HasDictionarySuggestions));
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 只取消当前查询，不影响其他查询复用的索引加载任务。
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !HasDictionaryCandidates)
                DictionaryHint = _strings.FormatDictionaryLoadFailed(ex.Message);
        }
        finally
        {
            if (_dictionaryQueryCts == cancellation)
            {
                _dictionaryQueryCts = null;
                _pendingLookup = PendingLookup.None;
            }
        }
    }

    private async Task SearchInStagesAsync<T>(string query, Func<bool, IReadOnlyList<T>> search,
        Func<T, DictionaryCandidateViewModel> createCandidate, CancellationToken token)
    {
        // 先显示精确、前缀命中。子串补位仅追加，不重建列表，也不改变已选词条。
        var prefix = await Task.Run(() => search(false), token);
        token.ThrowIfCancellationRequested();
        if (prefix.Count > 0)
            AppendMatches(prefix.Select(createCandidate));

        if (prefix.Count < DictionaryMaxResults)
        {
            var all = await Task.Run(() => search(true), token);
            token.ThrowIfCancellationRequested();
            if (all.Count > prefix.Count)
                AppendMatches(all.Skip(prefix.Count).Select(createCandidate));
            else if (all.Count == 0)
                DictionaryHint = _strings.FormatDictionaryNoResults(query);
        }
    }

    private void AppendMatches(IEnumerable<DictionaryCandidateViewModel> matches)
    {
        var firstBatch = !HasDictionaryCandidates;
        DictionaryCandidates.AddRange(matches.ToArray());

        if (!firstBatch)
            return;

        DictionarySelectedIndex = 0;
        DictionaryHint = string.Empty;
        OnPropertyChanged(nameof(HasDictionaryCandidates));
        OnPropertyChanged(nameof(ShowDictionaryHint));
        CompletePendingLookup();
    }

    private void ResetDictionaryQuery()
    {
        _dictionaryQueryCts?.Cancel();
        _dictionaryQueryCts = null;
        _pendingLookup = PendingLookup.None;
        if (HasDictionaryCandidates)
            DictionaryCandidates.Clear();
        DictionarySelectedIndex = -1;
        DictionaryDetailHit = null;
        DictionaryForms = [];
        DictionarySuggestions = [];
    }

    private void ClearDictionaryState()
    {
        ResetDictionaryQuery();
        DictionaryHint = _dictionaryEmptyHint;
        NotifyDictionaryState();
    }

    private void ConfigureDictionaryHistory(bool remember)
    {
        _rememberDictionaryHistory = remember;
        DictionaryStorageError = _dictionaryNotebook is { CanSave: false };
        if (!remember && _dictionaryNotebook is { History.Count: > 0 })
            _ = ObserveSaveAsync(_dictionaryNotebook.ClearHistoryAsync());
    }

    private void ShowSavedWords()
    {
        if (_dictionaryNotebook is null)
            return;

        foreach (var word in _dictionaryNotebook.Favorites)
            DictionaryCandidates.Add(new SavedDictionaryWord(word, DictionaryTexts.Favorites));
        if (_rememberDictionaryHistory)
        {
            foreach (var word in _dictionaryNotebook.History.Except(_dictionaryNotebook.Favorites))
                DictionaryCandidates.Add(new SavedDictionaryWord(word, DictionaryTexts.History));
        }

        if (HasDictionaryCandidates)
            DictionarySelectedIndex = 0;
    }

    public void ToggleDictionaryFavorite()
    {
        if (_dictionaryNotebook is null || !IsDictionaryDetailOpen)
            return;
        _ = ObserveSaveAsync(_dictionaryNotebook.ToggleFavoriteAsync(DictionaryDetailTitle));
        OnPropertyChanged(nameof(DictionaryFavoriteAction));
    }

    public void ClearDictionaryHistory()
    {
        if (_dictionaryNotebook is null)
            return;
        _ = ObserveSaveAsync(_dictionaryNotebook.ClearHistoryAsync());
        if (string.IsNullOrWhiteSpace(Query))
            RefreshDictionary();
    }

    private async Task ObserveSaveAsync(Task<bool> save)
    {
        var success = await save;
        if (save == _dictionaryNotebook?.PendingWrite)
        {
            DictionaryStorageError = !success;
            OnPropertyChanged(nameof(DictionaryStorageError));
        }
    }

    private sealed class SavedDictionaryWord(string word, string label) : DictionaryCandidateViewModel
    {
        public override string HeadwordLine => word;
        public override string DetailLine => label;
        public override string DetailTitle => word;
        public override string DetailSubtitle => string.Empty;
        public override IReadOnlyList<string> Definitions => [];
        public override string Source => string.Empty;
    }

    private void NotifyDictionaryState(bool includeDetails = true, bool includeSuggestions = true)
    {
        OnPropertyChanged(nameof(IsDictionaryMode));
        OnPropertyChanged(nameof(IsDictionaryPopupOpen));
        OnPropertyChanged(nameof(IsDictionaryPanelOpen));
        OnPropertyChanged(nameof(IsDictionaryDetailOpen));
        OnPropertyChanged(nameof(HasDictionaryCandidates));
        OnPropertyChanged(nameof(ShowDictionaryHint));
        OnPropertyChanged(nameof(CanClearDictionaryHistory));
        OnPropertyChanged(nameof(DictionaryStorageError));
        if (includeSuggestions)
        {
            OnPropertyChanged(nameof(DictionarySuggestions));
            OnPropertyChanged(nameof(HasDictionarySuggestions));
        }
        if (!includeDetails)
            return;

        OnPropertyChanged(nameof(DictionaryDetailHit));
        OnPropertyChanged(nameof(DictionaryDetailTitle));
        OnPropertyChanged(nameof(DictionaryDetailSubtitle));
        OnPropertyChanged(nameof(DictionaryDetailHasSubtitle));
        OnPropertyChanged(nameof(DictionaryDetailDefinitionText));
        OnPropertyChanged(nameof(DictionaryDetailSource));
        OnPropertyChanged(nameof(DictionaryWebDefinitionText));
        OnPropertyChanged(nameof(DictionaryForms));
        OnPropertyChanged(nameof(HasDictionaryForms));
        OnPropertyChanged(nameof(DictionaryFavoriteAction));
    }
}
