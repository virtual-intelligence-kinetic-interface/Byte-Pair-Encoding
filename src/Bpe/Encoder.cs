namespace Bpe;

/// <summary>
/// Applies learned merges to a byte sequence, exactly like minbpe's encode loop:
/// repeatedly find the lowest-rank mergeable pair present, merge all its occurrences
/// left to right, repeat until no mergeable pair remains. Reuses an internal buffer;
/// the returned span is valid until the next Encode call.
/// </summary>
internal sealed class Encoder((ushort A, ushort B)[] merges, int vocabSize)
{
    private readonly int[] _pairRank = BpeCore.BuildPairRank(merges, vocabSize);
    private readonly (ushort A, ushort B)[] _merges = merges;
    private readonly int _v = vocabSize;
    private ushort[] _toks = new ushort[1024];

    public ReadOnlySpan<ushort> Encode(ReadOnlySpan<byte> bytes)
    {
        int n = bytes.Length;
        if (_toks.Length < n)
            _toks = new ushort[Math.Max(n, _toks.Length * 2)];
        var toks = _toks;
        for (int i = 0; i < n; i++)
            toks[i] = bytes[i];

        while (n >= 2)
        {
            // lowest-rank pair present in the sequence
            int best = int.MaxValue;
            for (int i = 0; i < n - 1; i++)
            {
                int r = _pairRank[toks[i] * _v + toks[i + 1]];
                if ((uint)r < (uint)best)   // r == -1 maps to uint.MaxValue
                    best = r;
            }
            if (best == int.MaxValue)
                break;

            var (a, b) = _merges[best];
            n = Trainer.MergeInPlace(toks, n, a, b, (ushort)(256 + best));
        }

        return toks.AsSpan(0, n);
    }
}
