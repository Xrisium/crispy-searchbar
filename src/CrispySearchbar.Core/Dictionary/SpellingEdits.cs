namespace CrispySearchbar.Core.Dictionary;

internal static class SpellingEdits
{
    // Each result is consumed before the next MoveNext. Reuse one scratch buffer throughout.
    public static IEnumerable<ReadOnlyMemory<byte>> Generate(byte[] word)
    {
        int length = word.Length;
        var trial = new byte[length + 1];
        // Prefer a missing repeated letter ("aple" -> "apple") to less specific edits.
        for (int i = 0; i < length; i++)
        {
            word.CopyTo(trial, 0);
            word.AsSpan(i).CopyTo(trial.AsSpan(i + 1));
            yield return trial;
        }
        for (int i = 0; i + 1 < length; i++)
        {
            word.CopyTo(trial, 0);
            (trial[i], trial[i + 1]) = (trial[i + 1], trial[i]);
            yield return trial.AsMemory(0, length);
        }
        for (int i = 0; i < length; i++)
        {
            word.CopyTo(trial, 0);
            word.AsSpan(i + 1).CopyTo(trial.AsSpan(i));
            yield return trial.AsMemory(0, length - 1);
        }
        for (int size = length + 1; size >= length; size--)
        {
            for (int i = 0; i < size; i++)
            {
                word.CopyTo(trial, 0);
                if (size > length)
                    word.AsSpan(i).CopyTo(trial.AsSpan(i + 1));
                for (byte letter = (byte)'a'; letter <= 'z'; letter++)
                {
                    trial[i] = letter;
                    yield return trial.AsMemory(0, size);
                }
            }
        }
    }
}
