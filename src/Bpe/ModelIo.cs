using System.Text.Encodings.Web;
using System.Text.Json;

namespace Bpe;

internal sealed class Model
{
    public required string TokenizerType { get; init; }   // "basic" | "regex"
    public required int VocabSize { get; init; }
    public required string? Pattern { get; init; }        // null for basic
    public required (ushort A, ushort B)[] Merges { get; init; }
}

internal static class ModelIo
{
    public static void Write(string path, Model model)
    {
        using var stream = File.Create(path);
        // Relaxed escaping matches Python json.dump (the default encoder would write
        // ' and + as \uXXXX escapes, which differs textually from the reference model)
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });

        writer.WriteStartObject();
        writer.WriteString("tokenizer_type", model.TokenizerType);
        writer.WriteNumber("vocab_size", model.VocabSize);
        if (model.Pattern is null)
            writer.WriteNull("pattern");
        else
            writer.WriteString("pattern", model.Pattern);
        writer.WritePropertyName("special_tokens");
        writer.WriteStartObject();
        writer.WriteEndObject();
        writer.WritePropertyName("merges");
        writer.WriteStartArray();
        foreach (var (a, b) in model.Merges)
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(a);
            writer.WriteNumberValue(b);
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static Model Read(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;

        string type = root.GetProperty("tokenizer_type").GetString()
                      ?? throw new InvalidDataException("model: tokenizer_type missing");
        int vocabSize = root.GetProperty("vocab_size").GetInt32();
        string? pattern = root.GetProperty("pattern").ValueKind == JsonValueKind.Null
            ? null
            : root.GetProperty("pattern").GetString();

        var mergesEl = root.GetProperty("merges");
        var merges = new (ushort, ushort)[mergesEl.GetArrayLength()];
        int i = 0;
        foreach (var pair in mergesEl.EnumerateArray())
        {
            int a = pair[0].GetInt32();
            int b = pair[1].GetInt32();
            // every token in a merge must already exist: bases 0..255 or an earlier merge
            int maxToken = 256 + i - 1;
            if (a < 0 || a > maxToken || b < 0 || b > maxToken)
                throw new InvalidDataException($"model: merge {i} = [{a},{b}] references an unknown token");
            merges[i++] = ((ushort)a, (ushort)b);
        }

        if (vocabSize != 256 + merges.Length)
            throw new InvalidDataException(
                $"model: vocab_size {vocabSize} does not match 256 + {merges.Length} merges");

        return new Model { TokenizerType = type, VocabSize = vocabSize, Pattern = pattern, Merges = merges };
    }
}
