using System.Text;

namespace CrispySearchbar.Core.Dictionary;

public sealed class EcdictIndex
{
    private readonly HeadwordIndex _words;
    public int Count => Entries.Count;
    public IReadOnlyList<EcdictEntry> Entries { get; }
    public static EcdictIndex Empty { get; } = new([]);

    private EcdictIndex(IEnumerable<EcdictEntry> entries)
    {
        var words = new HeadwordIndex.Builder();
        Entries = new PackedEntries<EcdictEntry>(entries, item => item.Source,
            static (writer, entry) =>
            {
                writer.Write(entry.Word);
                PackedFields.WriteOptional(writer, entry.Phonetic);
                PackedFields.WriteList(writer, entry.Senses);
                PackedFields.WriteOptional(writer, entry.Exchange);
            },
            static (reader, source) => new EcdictEntry(reader.ReadString(), PackedFields.ReadOptional(reader),
                PackedFields.ReadList(reader), PackedFields.ReadOptional(reader)) { Source = source },
            (item, row) => words.Add(NormalizeLatinText(item.Word), row));
        _words = words.Build();
    }

    public static EcdictIndex Build(IEnumerable<EcdictEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return new EcdictIndex(entries.Where(entry => entry is not null
            && !string.IsNullOrWhiteSpace(entry.Word) && entry.Senses.Count > 0));
    }

    public IReadOnlyList<EcdictEntry> Search(string? rawQuery, int maxResults = 12)
        => Search(rawQuery, maxResults, default);

    public IReadOnlyList<EcdictEntry> Search(string? rawQuery, int maxResults,
        CancellationToken cancellationToken, bool includeSubstrings = true)
        => _words.Search(Entries, NormalizeLatinText(rawQuery ?? ""), maxResults, false,
            cancellationToken, includeSubstrings);

    /// <summary>Bounded one-edit suggestions. No extra corpus, full scan or automatic replacement.</summary>
    public IReadOnlyList<EcdictEntry> Suggest(string? rawQuery, int maxResults = 3,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (rawQuery is null || rawQuery.Length > 40 || maxResults <= 0)
            return [];
        var query = NormalizeLatinText(rawQuery);
        if (query.Length is < 4 or > 24 || query.Any(c => c is < 'a' or > 'z'))
            return [];
        var word = Encoding.ASCII.GetBytes(query);
        if (_words.Exact(word) >= 0)
            return [];

        var hits = new List<int>();
        foreach (var variant in SpellingEdits.Generate(word))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = _words.Exact(variant.Span);
            if (row >= 0 && !hits.Contains(row))
                hits.Add(row);
            if (hits.Count >= maxResults)
                break;
        }
        return hits.Select(row => Entries[row]).ToArray();
    }

    private static string NormalizeLatinText(string text)
    {
        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
            }
            else if (char.IsLetterOrDigit(character) || character is '\'' or '-' or '\u2019')
            {
                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                }

                builder.Append(char.ToLowerInvariant(character is '\u2019' ? '\'' : character));
            }
            else
            {
                pendingSpace = builder.Length > 0;
            }
        }

        return builder.ToString().TrimEnd();
    }
}
