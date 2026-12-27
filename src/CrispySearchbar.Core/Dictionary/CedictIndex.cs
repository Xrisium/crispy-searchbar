namespace CrispySearchbar.Core.Dictionary;

public sealed class CedictIndex
{
    private readonly HeadwordIndex _words;
    public int Count => Entries.Count;
    public IReadOnlyList<DictionaryEntry> Entries { get; }
    public static CedictIndex Empty { get; } = new([]);

    private CedictIndex(IEnumerable<DictionaryEntry> entries)
    {
        var words = new HeadwordIndex.Builder();
        Entries = new PackedEntries<DictionaryEntry>(entries, item => item.Source,
            static (writer, entry) =>
            {
                writer.Write(entry.Traditional);
                writer.Write(entry.Simplified);
                writer.Write(entry.Pinyin);
                PackedFields.WriteList(writer, entry.Definitions);
            },
            static (reader, source) => new DictionaryEntry(reader.ReadString(), reader.ReadString(),
                reader.ReadString(), PackedFields.ReadList(reader)) { Source = source },
            (entry, row) =>
            {
                words.Add(entry.Simplified, row);
                if (entry.Traditional != entry.Simplified)
                    words.Add(entry.Traditional, row);
            });
        _words = words.Build();
    }

    public static CedictIndex Build(IEnumerable<DictionaryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return new CedictIndex(entries.Where(entry => entry is not null
            && !string.IsNullOrWhiteSpace(entry.Simplified)
            && !string.IsNullOrWhiteSpace(entry.Traditional)));
    }

    public IReadOnlyList<DictionaryEntry> Search(string? rawQuery, int maxResults = 12)
        => Search(rawQuery, maxResults, default);

    public IReadOnlyList<DictionaryEntry> Search(string? rawQuery, int maxResults,
        CancellationToken cancellationToken, bool includeSubstrings = true)
        => _words.Search(Entries, rawQuery?.Trim() ?? "", maxResults, true,
            cancellationToken, includeSubstrings);
}
