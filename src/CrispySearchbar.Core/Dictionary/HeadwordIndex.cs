using System.Buffers;
using System.Text;

namespace CrispySearchbar.Core.Dictionary;

/// <summary>Sorted, zero-delimited UTF-8 keys. Exact and prefix matches share one binary
/// search. A fallback scans contiguous bytes instead of dereferencing every entry.</summary>
internal sealed class HeadwordIndex
{
    private readonly byte[] _text;
    private readonly int[] _starts;
    private readonly int[] _rows;

    internal sealed class Builder
    {
        private readonly ArrayBufferWriter<byte> _keys = new();
        private readonly List<(int Start, int Row)> _refs = [];

        public void Add(string key, int row)
        {
            if (key.Length == 0)
                return;

            _refs.Add((_keys.WrittenCount, row));
            var span = _keys.GetSpan(Encoding.UTF8.GetMaxByteCount(key.Length) + 1);
            int size = Encoding.UTF8.GetBytes(key, span);
            span[size] = 0;
            _keys.Advance(size + 1);
        }

        public HeadwordIndex Build() => new(_keys.WrittenMemory, _refs);
    }

    private HeadwordIndex(ReadOnlyMemory<byte> keys, List<(int Start, int Row)> refs)
    {
        _text = new byte[keys.Length];
        _starts = new int[refs.Count + 1];
        _rows = new int[refs.Count];
        var order = new int[refs.Count];
        for (int i = 0; i < order.Length; i++)
            order[i] = i;

        ReadOnlySpan<byte> SourceKey(int i) => keys.Span[refs[i].Start..(i + 1 < refs.Count ? refs[i + 1].Start : keys.Length)];
        Array.Sort(order, (a, b) =>
        {
            var cmp = SourceKey(a).SequenceCompareTo(SourceKey(b));
            return cmp != 0 ? cmp : a.CompareTo(b);
        });
        for (int i = 0; i < order.Length; i++)
        {
            var key = SourceKey(order[i]);
            key.CopyTo(_text.AsSpan(_starts[i]));
            _starts[i + 1] = _starts[i] + key.Length;
            _rows[i] = refs[order[i]].Row;
        }
    }

    private ReadOnlySpan<byte> Key(int i) => _text.AsSpan(_starts[i], _starts[i + 1] - _starts[i] - 1);

    private int LowerBound(ReadOnlySpan<byte> query)
    {
        int low = 0, high = _rows.Length;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (Key(mid).SequenceCompareTo(query) < 0)
                low = mid + 1;
            else
                high = mid;
        }
        return low;
    }

    public int Exact(ReadOnlySpan<byte> query)
    {
        var i = LowerBound(query);
        return i < _rows.Length && Key(i).SequenceEqual(query) ? _rows[i] : -1;
    }

    public IReadOnlyList<T> Search<T>(IReadOnlyList<T> entries, string text, int limit, bool chinese,
        CancellationToken cancellationToken, bool includeSubstrings)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (limit <= 0 || _rows.Length == 0 || text.Length == 0 || text.Contains('\0'))
            return [];

        var query = Encoding.UTF8.GetBytes(text);
        var results = new List<int>(Math.Min(limit, 64));
        var seen = chinese ? new HashSet<int>() : null;
        int first = LowerBound(query);
        int i = first;
        for (; i < _rows.Length && Key(i).SequenceEqual(query); i++)
        {
            if (seen?.Add(_rows[i]) != false)
                results.Add(_rows[i]);
            if (results.Count == limit)
                return Decode(entries, results);
        }

        int exactCount = results.Count;
        for (; i < _rows.Length && Key(i).StartsWith(query); i++)
        {
            if ((i & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            // Keep the original English prefix window and source-order tie break.
            if (!chinese && results.Count >= Math.Max(800, limit))
                break;
            if (seen?.Add(_rows[i]) != false)
                results.Add(_rows[i]);
        }
        results.Sort(exactCount, results.Count - exactCount, null);
        if (results.Count > limit)
            results.RemoveRange(limit, results.Count - limit);

        if (includeSubstrings && results.Count < limit)
        {
            int before = results.Count;
            // All keys with this prefix have been handled. Skip them, including exact rows.
            Scan(0, _starts[first]);
            Scan(_starts[i], _text.Length);
            results.Sort(before, results.Count - before, null);
            if (results.Count > limit)
                results.RemoveRange(limit, results.Count - limit);

            void Scan(int start, int end)
            {
                const int chunk = 64 * 1024;
                while (start < end && (chinese || results.Count < limit))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int spanLength = (int)Math.Min(end - start, (long)chunk + query.Length - 1);
                    int hit = _text.AsSpan(start, spanLength).IndexOf(query);
                    if (hit < 0)
                    {
                        start += Math.Min(chunk, end - start);
                        continue;
                    }
                    int pos = Array.BinarySearch(_starts, start + hit);
                    if (pos < 0)
                        pos = ~pos - 1;
                    if (seen?.Add(_rows[pos]) != false)
                        results.Add(_rows[pos]);
                    start = _starts[pos + 1];
                }
            }
        }
        return Decode(entries, results);
    }

    private static T[] Decode<T>(IReadOnlyList<T> entries, List<int> rows)
    {
        var result = new T[rows.Count];
        for (int j = 0; j < rows.Count; j++)
            result[j] = entries[rows[j]];
        return result;
    }
}
