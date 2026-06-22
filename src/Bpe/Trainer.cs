namespace Bpe;

/// <summary>A training sequence: a token buffer, its live length, and how many times it occurs.</summary>
internal sealed class TrainSequence(ushort[] tokens, int weight)
{
    public ushort[] Tokens = tokens;
    public int Length = tokens.Length;
    public int Weight = weight;
}

internal static class Trainer
{
    /// <summary>
    /// Learns merges exactly like minbpe's train loop. Per merge round, pair stats are
    /// rebuilt from scratch and the winner is the pair with the highest count.
    /// Tie-break: Python's max(stats, key=stats.get) returns the first-inserted key
    /// among the maxima, and insertion order is order of first occurrence in the scan —
    /// so ties go to the pair whose first occurrence (scanning sequences in order)
    /// comes earliest. Sequences here are in document order (basic: one sequence;
    /// regex: unique chunks in first-appearance order, which preserves the relative
    /// first-occurrence order of pairs).
    /// </summary>
    public static (ushort A, ushort B)[] Train(List<TrainSequence> seqs, int numMerges, int vocabSize)
    {
        var merges = new (ushort A, ushort B)[numMerges];
        int v = vocabSize;
        var counts = new long[v * v];
        var firstPos = new long[v * v];

        for (int m = 0; m < numMerges; m++)
        {
            Array.Clear(counts);
            long ord = 0;

            foreach (var seq in seqs)
            {
                var toks = seq.Tokens;
                int len = seq.Length;
                long w = seq.Weight;
                for (int i = 0; i < len - 1; i++)
                {
                    int key = toks[i] * v + toks[i + 1];
                    if (counts[key] == 0)
                        firstPos[key] = ord;
                    counts[key] += w;
                    ord++;
                }
            }

            long bestCount = 0, bestPos = long.MaxValue;
            int bestKey = -1;
            for (int key = 0; key < counts.Length; key++)
            {
                long c = counts[key];
                if (c > bestCount || (c == bestCount && c > 0 && firstPos[key] < bestPos))
                {
                    bestCount = c;
                    bestPos = firstPos[key];
                    bestKey = key;
                }
            }

            if (bestKey < 0)
                throw new InvalidOperationException(
                    $"training corpus exhausted after {m} merges; cannot reach vocab size {vocabSize}");

            var a = (ushort)(bestKey / v);
            var b = (ushort)(bestKey % v);
            merges[m] = (a, b);
            var newTok = (ushort)(256 + m);

            foreach (var seq in seqs)
                seq.Length = MergeInPlace(seq.Tokens, seq.Length, a, b, newTok);
        }

        return merges;
    }

    /// <summary>Replaces every (a, b) with newTok, left to right. Returns new length.</summary>
    internal static int MergeInPlace(ushort[] toks, int len, ushort a, ushort b, ushort newTok)
    {
        int w = 0;
        for (int i = 0; i < len; )
        {
            if (i < len - 1 && toks[i] == a && toks[i + 1] == b)
            {
                toks[w++] = newTok;
                i += 2;
            }
            else
            {
                toks[w++] = toks[i++];
            }
        }
        return w;
    }
}
