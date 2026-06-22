using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bpe;

internal static class Program
{
    internal static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
                return Usage();

            var sw = Stopwatch.StartNew();
            var opts = ParseOptions(args);
            switch (args[0])
            {
                case "train":
                    Train(Require(opts, "algorithm"), int.Parse(Require(opts, "vocab-size")),
                        Require(opts, "input"), Require(opts, "output"));
                    break;
                case "encode":
                    Encode(Require(opts, "model"), Require(opts, "input"), Require(opts, "output"));
                    break;
                case "decode":
                    Decode(Require(opts, "model"), Require(opts, "input"), Require(opts, "output"));
                    break;
                default:
                    return Usage();
            }
            Console.Error.WriteLine($"{args[0]} completed in {sw.Elapsed.TotalSeconds:F2}s");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static void Train(string algorithm, int vocabSize, string inputPath, string outputPath)
    {
        if (algorithm is not ("basic" or "regex"))
            throw new ArgumentException($"unknown algorithm '{algorithm}' (expected basic|regex)");
        if (vocabSize < 256)
            throw new ArgumentException("vocab-size must be >= 256");

        // minbpe reads the training file in Python text mode, which applies universal-
        // newline normalization (\r\n and lone \r become \n) before training. The
        // reference models prove this: train.txt ships with CRLF line endings, yet no
        // reference merge contains byte 13. Encode/decode stay raw — round-trip there
        // must be byte-exact.
        byte[] data = NormalizeNewlines(File.ReadAllBytes(inputPath));
        List<TrainSequence> seqs;
        string? pattern = null;

        if (algorithm == "basic")
        {
            // one sequence: the whole file as raw bytes (training is whole-file;
            // only the encode contract is line-by-line — see docs/PLAN.md §1)
            var toks = new ushort[data.Length];
            for (int i = 0; i < data.Length; i++)
                toks[i] = data[i];
            seqs = [new TrainSequence(toks, 1)];
        }
        else
        {
            pattern = Gpt4Pattern.Canonical;
            var regex = new Regex(Gpt4Pattern.ToDotNet(pattern),
                RegexOptions.Compiled | RegexOptions.CultureInvariant);
            string text = Encoding.UTF8.GetString(data);

            // Deduplicate chunks (weight = occurrence count). First-appearance order is
            // preserved, which keeps pair first-occurrence ordering — and therefore
            // Python's tie-breaking — intact. See Trainer.Train.
            seqs = [];
            var byChunk = new Dictionary<string, TrainSequence>();
            var lookup = byChunk.GetAlternateLookup<ReadOnlySpan<char>>();
            foreach (var m in regex.EnumerateMatches(text))
            {
                var chunk = text.AsSpan(m.Index, m.Length);
                if (lookup.TryGetValue(chunk, out var seq))
                {
                    seq.Weight++;
                    continue;
                }
                var chunkBytes = Encoding.UTF8.GetBytes(chunk.ToString());
                var toks = new ushort[chunkBytes.Length];
                for (int i = 0; i < chunkBytes.Length; i++)
                    toks[i] = chunkBytes[i];
                seq = new TrainSequence(toks, 1);
                byChunk[chunk.ToString()] = seq;
                seqs.Add(seq);
            }
        }

        var merges = Trainer.Train(seqs, vocabSize - 256, vocabSize);
        ModelIo.Write(outputPath, new Model
        {
            TokenizerType = algorithm,
            VocabSize = vocabSize,
            Pattern = pattern,
            Merges = merges,
        });
    }

    /// <summary>Python universal newlines: \r\n -> \n, lone \r -> \n. Safe at the byte
    /// level because 0x0D never occurs inside a multi-byte UTF-8 sequence.</summary>
    private static byte[] NormalizeNewlines(byte[] data)
    {
        if (Array.IndexOf(data, (byte)'\r') < 0)
            return data;
        var result = new byte[data.Length];
        int w = 0;
        for (int i = 0; i < data.Length; i++)
        {
            if (data[i] == (byte)'\r')
            {
                result[w++] = (byte)'\n';
                if (i + 1 < data.Length && data[i + 1] == (byte)'\n')
                    i++;
            }
            else
            {
                result[w++] = data[i];
            }
        }
        Array.Resize(ref result, w);
        return result;
    }

    private static void Encode(string modelPath, string inputPath, string outputPath)
    {
        var tokenizer = new LineTokenizer(ModelIo.Read(modelPath));
        using var lines = new ByteLineReader(File.OpenRead(inputPath));
        using var w = new ByteWriter(File.Create(outputPath));

        w.Byte((byte)'[');
        bool firstLine = true;
        while (lines.TryReadLine(out var line))
        {
            if (!firstLine)
                w.Byte((byte)',');
            firstLine = false;
            w.Byte((byte)'[');
            var tokens = tokenizer.EncodeLine(line);
            for (int i = 0; i < tokens.Length; i++)
            {
                if (i > 0)
                    w.Byte((byte)',');
                w.UInt(tokens[i]);
            }
            w.Byte((byte)']');
        }
        w.Byte((byte)']');
    }

    private static void Decode(string modelPath, string inputPath, string outputPath)
    {
        var model = ModelIo.Read(modelPath);
        var vocab = BpeCore.BuildVocab(model.Merges);

        using var input = File.OpenRead(inputPath);
        using var w = new ByteWriter(File.Create(outputPath));

        // Streaming JSON parse: tokens.json for a large corpus can be hundreds of MB,
        // so it is never materialized in memory.
        var buf = new byte[1 << 20];
        var state = new JsonReaderState();
        int leftover = 0, depth = 0;
        while (true)
        {
            int read = input.Read(buf, leftover, buf.Length - leftover);
            bool final = read == 0;
            var reader = new Utf8JsonReader(buf.AsSpan(0, leftover + read), final, state);
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartArray:
                        depth++;
                        if (depth > 2)
                            throw new InvalidDataException("tokens JSON: nesting deeper than [[...]]");
                        break;
                    case JsonTokenType.EndArray:
                        depth--;
                        if (depth == 1)
                            w.Byte((byte)'\n');   // each decoded line is '\n'-terminated
                        break;
                    case JsonTokenType.Number:
                        if (depth != 2)
                            throw new InvalidDataException("tokens JSON: number outside a line array");
                        int id = reader.GetInt32();
                        if ((uint)id >= (uint)vocab.Length)
                            throw new InvalidDataException($"token id {id} out of range for vocab {vocab.Length}");
                        w.Bytes(vocab[id]);
                        break;
                    default:
                        throw new InvalidDataException($"tokens JSON: unexpected {reader.TokenType}");
                }
            }
            state = reader.CurrentState;
            int consumed = (int)reader.BytesConsumed;
            leftover = leftover + read - consumed;
            if (leftover > 0)
                Buffer.BlockCopy(buf, consumed, buf, 0, leftover);
            if (final)
                break;
        }
        if (depth != 0)
            throw new InvalidDataException("tokens JSON: truncated input");
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var opts = new Dictionary<string, string>();
        for (int i = 1; i < args.Length; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                throw new ArgumentException($"malformed arguments near '{args[i]}'");
            opts[args[i][2..]] = args[i + 1];
        }
        return opts;
    }

    private static string Require(Dictionary<string, string> opts, string name) =>
        opts.TryGetValue(name, out var v) ? v : throw new ArgumentException($"missing --{name}");

    private static int Usage()
    {
        Console.Error.WriteLine("""
            usage:
              bpe train  --algorithm <basic|regex> --vocab-size <int> --input <path> --output <path>
              bpe encode --model <path> --input <path> --output <path>
              bpe decode --model <path> --input <path> --output <path>
            """);
        return 2;
    }
}
