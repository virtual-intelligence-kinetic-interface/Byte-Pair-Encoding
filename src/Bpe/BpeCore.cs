namespace Bpe;

internal static class BpeCore
{
    /// <summary>
    /// Flat pair → merge-rank lookup table, keyed by a * vocabSize + b.
    /// Valid because every token id is &lt; vocabSize by construction. -1 = no merge.
    /// </summary>
    public static int[] BuildPairRank((ushort A, ushort B)[] merges, int vocabSize)
    {
        var rank = new int[vocabSize * vocabSize];
        Array.Fill(rank, -1);
        for (int r = 0; r < merges.Length; r++)
            rank[merges[r].A * vocabSize + merges[r].B] = r;
        return rank;
    }

    /// <summary>vocab[id] = the raw UTF-8 bytes that token id expands to.</summary>
    public static byte[][] BuildVocab((ushort A, ushort B)[] merges)
    {
        var vocab = new byte[256 + merges.Length][];
        for (int i = 0; i < 256; i++)
            vocab[i] = [(byte)i];
        for (int r = 0; r < merges.Length; r++)
        {
            var (a, b) = merges[r];
            var bytes = new byte[vocab[a].Length + vocab[b].Length];
            vocab[a].CopyTo(bytes, 0);
            vocab[b].CopyTo(bytes, vocab[a].Length);
            vocab[256 + r] = bytes;
        }
        return vocab;
    }
}
