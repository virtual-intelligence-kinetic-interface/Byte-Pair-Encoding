namespace Bpe;

internal static class Gpt4Pattern
{
    /// <summary>
    /// minbpe's GPT4_SPLIT_PATTERN, byte-for-byte as it appears in the model JSON.
    /// </summary>
    public const string Canonical =
        @"'(?i:[sdmt]|ll|ve|re)|[^\r\n\p{L}\p{N}]?+\p{L}+|\p{N}{1,3}| ?[^\s\p{L}\p{N}]++[\r\n]*|\s*[\r\n]|\s+(?!\S)|\s+";

    /// <summary>
    /// .NET Regex does not support possessive quantifiers (?+, ++). In this pattern
    /// every possessive quantifier is followed by a character class disjoint from the
    /// quantified one (e.g. [^\r\n\p{L}\p{N}]?+ before \p{L}+), so backtracking can
    /// never change the overall match: greedy is exactly equivalent. Verified
    /// empirically against all 500 reference test strings.
    /// </summary>
    public static string ToDotNet(string pattern) =>
        pattern.Replace("?+", "?").Replace("++", "+");
}
