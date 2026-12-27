using System.Collections;
using System.Text;

namespace CrispySearchbar.Core.Dictionary;

/// <summary>
/// Immutable, in-memory UTF-8 records. Rows are grouped so the builder never needs a second
/// full-size copy of the dictionary. Only requested rows become strings and entry objects.
/// </summary>
internal sealed class PackedEntries<T> : IReadOnlyList<T>
{
    private const int RowsPerPage = 2048;
    private readonly List<byte[]> _pages = [];
    private readonly List<int[]> _offsets = [];
    private readonly List<string> _sources = [];
    private readonly Func<BinaryReader, string, T> _decode;

    public PackedEntries(IEnumerable<T> entries, Func<T, string> source, Action<BinaryWriter, T> write,
        Func<BinaryReader, string, T> decode, Action<T, int> index)
    {
        _decode = decode;
        var sourceIds = new Dictionary<string, int>(StringComparer.Ordinal);
        using var page = new MemoryStream();
        using var writer = new BinaryWriter(page, Encoding.UTF8);
        var offsets = new int[RowsPerPage];
        foreach (var item in entries)
        {
            index(item, Count);
            offsets[Count % RowsPerPage] = checked((int)page.Position);
            string label = source(item);
            if (!sourceIds.TryGetValue(label, out int id))
            {
                id = _sources.Count;
                sourceIds.Add(label, id);
                _sources.Add(label);
            }
            writer.Write7BitEncodedInt(id);
            write(writer, item);
            if (++Count % RowsPerPage == 0)
            {
                _pages.Add(page.ToArray());
                _offsets.Add(offsets);
                offsets = new int[RowsPerPage];
                page.SetLength(0);
            }
        }
        if (page.Length > 0)
        {
            _pages.Add(page.ToArray());
            _offsets.Add(offsets[..(Count % RowsPerPage)]);
        }
    }

    public int Count { get; }

    public T this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count);
            var page = index / RowsPerPage;
            using var stream = new MemoryStream(_pages[page], writable: false);
            stream.Position = _offsets[page][index % RowsPerPage];
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            return _decode(reader, _sources[reader.Read7BitEncodedInt()]);
        }
    }

    public IEnumerator<T> GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal static class PackedFields
{
    internal static void WriteList(BinaryWriter writer, IReadOnlyList<string> items)
    {
        writer.Write7BitEncodedInt(items.Count);
        foreach (var item in items)
            writer.Write(item);
    }

    internal static string[] ReadList(BinaryReader reader)
    {
        var values = new string[reader.Read7BitEncodedInt()];
        for (int i = 0; i < values.Length; i++)
            values[i] = reader.ReadString();
        return values;
    }

    internal static void WriteOptional(BinaryWriter writer, string? value)
    {
        writer.Write(value is not null);
        if (value is not null)
            writer.Write(value);
    }

    internal static string? ReadOptional(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadString() : null;
}
