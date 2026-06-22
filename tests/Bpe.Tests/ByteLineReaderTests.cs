using System.Text;

namespace Bpe.Tests;

public sealed class ByteLineReaderTests
{
    private static List<string> ReadAll(string content)
    {
        using var reader = new ByteLineReader(new MemoryStream(Encoding.UTF8.GetBytes(content)));
        var lines = new List<string>();
        while (reader.TryReadLine(out var line))
            lines.Add(Encoding.UTF8.GetString(line));
        return lines;
    }

    [Fact]
    public void TerminatorSemantics_TrailingNewlineProducesNoEmptyLine() =>
        Assert.Equal(["a", "b"], ReadAll("a\nb\n"));

    [Fact]
    public void FinalUnterminatedLineIsEmitted() =>
        Assert.Equal(["a", "b"], ReadAll("a\nb"));

    [Fact]
    public void EmptyInputYieldsNoLines() =>
        Assert.Equal([], ReadAll(""));

    [Fact]
    public void LoneNewlineYieldsOneEmptyLine() =>
        Assert.Equal([""], ReadAll("\n"));

    [Fact]
    public void BlankLinesArePreserved() =>
        Assert.Equal(["a", "", "b"], ReadAll("a\n\nb\n"));

    [Fact]
    public void CarriageReturnStaysInsideLine() =>
        Assert.Equal(["a\r", "b\r"], ReadAll("a\r\nb\r\n"));

    [Fact]
    public void LinesLongerThanInternalBufferAreHandled()
    {
        string longLine = new('x', 5 * (1 << 20));   // 5 MB, forces buffer growth
        Assert.Equal([longLine, "tail"], ReadAll(longLine + "\ntail\n"));
    }
}
