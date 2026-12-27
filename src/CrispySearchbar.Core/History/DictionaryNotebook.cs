using System.Text.Json;
using CrispySearchbar.Core.Configuration;

namespace CrispySearchbar.Core.History;

/// <summary>只保存词头。界面线程更改不可变快照，写入按提交顺序在后台完成。</summary>
public sealed class DictionaryNotebook
{
    private const int HistoryLimit = 50;
    private sealed record Contents(string[] Favorites, string[] History);

    private readonly string _path;
    private Contents _contents = new([], []);
    public IReadOnlyList<string> Favorites => _contents.Favorites;
    public IReadOnlyList<string> History => _contents.History;
    public bool CanSave { get; } = true;
    public Task<bool> PendingWrite { get; private set; } = Task.FromResult(true);

    public DictionaryNotebook(string? directory = null)
    {
        _path = Path.Combine(directory ?? Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "CrispySearchbar"), "dictionary-notebook.json");
        try
        {
            if (File.Exists(_path))
            {
                var saved = JsonSerializer.Deserialize<Contents>(File.ReadAllBytes(_path))
                    ?? throw new JsonException();
                _contents = new Contents(Words(saved.Favorites).ToArray(), Words(saved.History).Take(HistoryLimit).ToArray());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 保留无法读取的原文件，避免一次收藏覆盖已有记录。
            CanSave = false;
        }
    }

    private static IEnumerable<string> Words(string[]? words)
        => (words ?? []).Where(word => !string.IsNullOrWhiteSpace(word)).Distinct(StringComparer.Ordinal);

    public Task<bool> ToggleFavoriteAsync(string word)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(word);
        string[] favorites = Favorites.Contains(word)
            ? Favorites.Where(existing => existing != word).ToArray()
            : [word, .. Favorites];
        return SaveAsync(_contents with { Favorites = favorites });
    }

    public Task<bool> RecordAsync(string word)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(word);
        if (History.FirstOrDefault() == word)
            return PendingWrite;
        return SaveAsync(_contents with
        {
            History = [word, .. History.Where(existing => existing != word).Take(HistoryLimit - 1)],
        });
    }

    public Task<bool> ClearHistoryAsync()
        => History.Count == 0 ? PendingWrite : SaveAsync(_contents with { History = [] });

    private Task<bool> SaveAsync(Contents contents)
    {
        if (!CanSave)
            return Task.FromResult(false);
        _contents = contents;
        var previous = PendingWrite;
        PendingWrite = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            try
            {
                AppSettingsStore.WriteAtomic(_path, JsonSerializer.SerializeToUtf8Bytes(contents));
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        });
        return PendingWrite;
    }
}
