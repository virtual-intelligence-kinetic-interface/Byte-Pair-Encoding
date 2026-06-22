using System.Text;
using System.Text.Json;

namespace Bpe.Tests;

/// <summary>
/// End-to-end verification against data/reference, exercising the real CLI entry
/// point (Program.Main) so the exact production code paths are what gets verified.
/// </summary>
public sealed class ReferenceTests : IDisposable
{
    private static readonly string Root = FindRepoRoot();
    private readonly string _tmp = Directory.CreateTempSubdirectory("bpe-tests-").FullName;

    public void Dispose() => Directory.Delete(_tmp, recursive: true);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "data", "reference")))
            dir = dir.Parent!;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root with data/reference not found");
    }

    private static string Data(params string[] parts) => Path.Combine([Root, "data", .. parts]);

    private string Run(string verb, params (string Key, string Value)[] opts)
    {
        string[] args = [verb, .. opts.SelectMany(o => new[] { $"--{o.Key}", o.Value })];
        Assert.Equal(0, Program.Main(args));
        return opts.Single(o => o.Key == "output").Value;
    }

    private string TrainTo(string algorithm)
    {
        string path = Path.Combine(_tmp, $"{algorithm}_model.json");
        Run("train", ("algorithm", algorithm), ("vocab-size", "512"),
            ("input", Data("train.txt")), ("output", path));
        return path;
    }

    // ---- Part 1.1: trained model matches the reference merges exactly ----

    [Theory]
    [InlineData("basic")]
    [InlineData("regex")]
    public void Train_MatchesReferenceModel(string algorithm)
    {
        using var mine = JsonDocument.Parse(File.ReadAllBytes(TrainTo(algorithm)));
        using var reference = JsonDocument.Parse(File.ReadAllBytes(Data("reference", $"{algorithm}_512_model.json")));

        Assert.Equal(algorithm, mine.RootElement.GetProperty("tokenizer_type").GetString());
        Assert.Equal(512, mine.RootElement.GetProperty("vocab_size").GetInt32());
        Assert.Equal(
            reference.RootElement.GetProperty("pattern").GetRawText(),
            mine.RootElement.GetProperty("pattern").GetRawText());
        Assert.Equal(JsonValueKind.Object, mine.RootElement.GetProperty("special_tokens").ValueKind);

        var refMerges = reference.RootElement.GetProperty("merges");
        var myMerges = mine.RootElement.GetProperty("merges");
        Assert.Equal(256, refMerges.GetArrayLength());
        Assert.Equal(256, myMerges.GetArrayLength());
        for (int i = 0; i < 256; i++)
        {
            Assert.Equal(refMerges[i][0].GetInt32(), myMerges[i][0].GetInt32());
            Assert.Equal(refMerges[i][1].GetInt32(), myMerges[i][1].GetInt32());
        }
    }

    // ---- Part 1.2: encoding test.txt matches all 500 reference token arrays ----

    [Theory]
    [InlineData("basic")]
    [InlineData("regex")]
    public void Encode_Matches500ReferenceTokenArrays(string algorithm)
    {
        string tokensPath = Path.Combine(_tmp, "tokens.json");
        Run("encode", ("model", TrainTo(algorithm)), ("input", Data("test.txt")), ("output", tokensPath));

        using var mine = JsonDocument.Parse(File.ReadAllBytes(tokensPath));
        using var reference = JsonDocument.Parse(File.ReadAllBytes(Data("reference", $"{algorithm}_512_tokens.json")));
        var expected = reference.RootElement.GetProperty("test_strings");

        Assert.Equal(expected.GetArrayLength(), mine.RootElement.GetArrayLength());
        int line = 0;
        foreach (var entry in expected.EnumerateArray())
        {
            int[] want = [.. entry.GetProperty("tokens").EnumerateArray().Select(t => t.GetInt32())];
            int[] got = [.. mine.RootElement[line].EnumerateArray().Select(t => t.GetInt32())];
            Assert.True(want.SequenceEqual(got),
                $"line {line} mismatch for input {entry.GetProperty("input").GetRawText()}");
            line++;
        }
    }

    // ---- Part 1.3: decoding the reference tokens reproduces test.txt byte-for-byte ----

    [Theory]
    [InlineData("basic")]
    [InlineData("regex")]
    public void Decode_ReferenceTokens_ByteEqualToTestTxt(string algorithm)
    {
        // reference file wraps entries with the input string; flatten to CLI format
        using var reference = JsonDocument.Parse(File.ReadAllBytes(Data("reference", $"{algorithm}_512_tokens.json")));
        var sb = new StringBuilder("[");
        bool first = true;
        foreach (var entry in reference.RootElement.GetProperty("test_strings").EnumerateArray())
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('[').AppendJoin(',', entry.GetProperty("tokens").EnumerateArray().Select(t => t.GetInt32())).Append(']');
        }
        sb.Append(']');
        string plainPath = Path.Combine(_tmp, "ref_plain.json");
        File.WriteAllText(plainPath, sb.ToString());

        string outPath = Path.Combine(_tmp, "decoded.txt");
        Run("decode", ("model", TrainTo(algorithm)), ("input", plainPath), ("output", outPath));

        Assert.Equal(File.ReadAllBytes(Data("test.txt")), File.ReadAllBytes(outPath));
    }

    // ---- Round trip on hostile bytes: CRLF, BOM, emoji, blank lines, long lines ----

    [Theory]
    [InlineData("basic")]
    [InlineData("regex")]
    public void EncodeDecode_RoundTripsByteExactly(string algorithm)
    {
        var payload = new List<byte>();
        payload.AddRange((byte[])[0xEF, 0xBB, 0xBF]);                              // BOM line
        payload.AddRange(Encoding.UTF8.GetBytes("first line with BOM above\n"));
        payload.AddRange(Encoding.UTF8.GetBytes("windows line\r\n"));              // \r stays in line
        payload.AddRange(Encoding.UTF8.GetBytes("\n\n"));                          // blank lines
        payload.AddRange(Encoding.UTF8.GetBytes("héllo wörld 你好 🚀🇺🇸 \t mixed\n"));
        payload.AddRange(Encoding.UTF8.GetBytes(new string('a', 100_000) + "\n")); // long line
        payload.AddRange(Encoding.UTF8.GetBytes("final line\n"));

        string input = Path.Combine(_tmp, "rt_input.txt");
        File.WriteAllBytes(input, [.. payload]);

        string model = TrainTo(algorithm);
        string tokens = Path.Combine(_tmp, "rt_tokens.json");
        string output = Path.Combine(_tmp, "rt_output.txt");
        Run("encode", ("model", model), ("input", input), ("output", tokens));
        Run("decode", ("model", model), ("input", tokens), ("output", output));

        Assert.Equal(File.ReadAllBytes(input), File.ReadAllBytes(output));
    }

    [Theory]
    [InlineData("basic")]
    [InlineData("regex")]
    public void EncodeDecode_EmptyFile_RoundTripsToEmpty(string algorithm)
    {
        string input = Path.Combine(_tmp, "empty.txt");
        File.WriteAllBytes(input, []);
        string model = TrainTo(algorithm);
        string tokens = Path.Combine(_tmp, "empty_tokens.json");
        string output = Path.Combine(_tmp, "empty_out.txt");
        Run("encode", ("model", model), ("input", input), ("output", tokens));
        Assert.Equal("[]", File.ReadAllText(tokens));
        Run("decode", ("model", model), ("input", tokens), ("output", output));
        Assert.Empty(File.ReadAllBytes(output));
    }

    // Documented limitation: [[t]] cannot distinguish "x" from "x\n"; the reference
    // data pins the terminator interpretation, so a file without a final newline
    // gains one after a round trip.
    [Fact]
    public void EncodeDecode_FileWithoutTrailingNewline_GainsOne()
    {
        string input = Path.Combine(_tmp, "nt.txt");
        File.WriteAllBytes(input, Encoding.UTF8.GetBytes("no trailing newline"));
        string model = TrainTo("basic");
        string tokens = Path.Combine(_tmp, "nt_tokens.json");
        string output = Path.Combine(_tmp, "nt_out.txt");
        Run("encode", ("model", model), ("input", input), ("output", tokens));
        Run("decode", ("model", model), ("input", tokens), ("output", output));
        Assert.Equal("no trailing newline\n"u8.ToArray(), File.ReadAllBytes(output));
    }
}
