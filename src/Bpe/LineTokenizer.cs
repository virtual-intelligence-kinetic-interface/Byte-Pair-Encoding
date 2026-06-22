using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Bpe;

/// <summary>
/// Encodes one line (split on '\n' upstream) into token ids.
/// basic: merges applied directly to the line's raw bytes.
/// regex: line is decoded to text, split into chunks by the GPT-4 pattern, and each
/// chunk is encoded independently. Chunk results are memoized — natural text repeats
/// words heavily, which is what makes regex encoding fast on large corpora.
/// </summary>
internal sealed class LineTokenizer
{
    // ~1M entries ≈ low hundreds of MB worst case; insertion simply stops at the cap
    // so memory stays bounded under the 1 GB container limit.
    private const int CacheCap = 1 << 20;

    private readonly Encoder _encoder;
    private readonly Regex? _regex;
    private readonly Dictionary<string, ushort[]> _cache = [];
    private readonly Dictionary<string, ushort[]>.AlternateLookup<ReadOnlySpan<char>> _cacheBySpan;
    private readonly List<ushort> _lineTokens = [];
    private char[] _chars = new char[1 << 12];
    private byte[] _chunkBytes = new byte[1 << 12];

    public LineTokenizer(Model model)
    {
        _encoder = new Encoder(model.Merges, model.VocabSize);
        if (model.TokenizerType == "regex")
        {
            string pattern = model.Pattern
                ?? throw new InvalidDataException("regex model has no pattern");
            _regex = new Regex(Gpt4Pattern.ToDotNet(pattern),
                RegexOptions.Compiled | RegexOptions.CultureInvariant);
        }
        _cacheBySpan = _cache.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>Returned span is valid until the next EncodeLine call.</summary>
    public ReadOnlySpan<ushort> EncodeLine(ReadOnlySpan<byte> lineBytes)
    {
        if (_regex is null)
            return _encoder.Encode(lineBytes);

        if (_chars.Length < lineBytes.Length)
            _chars = new char[Math.Max(lineBytes.Length, _chars.Length * 2)];
        int charCount = Encoding.UTF8.GetChars(lineBytes, _chars);
        var text = _chars.AsSpan(0, charCount);

        _lineTokens.Clear();
        foreach (var m in _regex.EnumerateMatches(text))
        {
            var chunk = text.Slice(m.Index, m.Length);
            if (_cacheBySpan.TryGetValue(chunk, out var cached))
            {
                _lineTokens.AddRange(cached);
                continue;
            }

            int maxBytes = chunk.Length * 3;
            if (_chunkBytes.Length < maxBytes)
                _chunkBytes = new byte[Math.Max(maxBytes, _chunkBytes.Length * 2)];
            int byteCount = Encoding.UTF8.GetBytes(chunk, _chunkBytes);

            var tokens = _encoder.Encode(_chunkBytes.AsSpan(0, byteCount));
            if (_cache.Count < CacheCap)
                _cache[new string(chunk)] = tokens.ToArray();
            _lineTokens.AddRange(tokens);
        }
        return CollectionsMarshal.AsSpan(_lineTokens);
    }
}
