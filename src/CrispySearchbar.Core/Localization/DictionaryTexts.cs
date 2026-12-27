namespace CrispySearchbar.Core.Localization;

public sealed class DictionaryTexts
{
    public required string Back { get; init; }
    public required string Favorite { get; init; }
    public required string Unfavorite { get; init; }
    public required string Favorites { get; init; }
    public required string History { get; init; }
    public required string ClearHistory { get; init; }
    public required string StorageError { get; init; }
    public required string Suggestions { get; init; }
    public required IReadOnlyDictionary<string, string> Forms { get; init; }
}
