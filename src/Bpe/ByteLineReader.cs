namespace Bpe;

/// <summary>
/// Streams a file as lines split strictly on 0x0A ('\n'), with line-terminator
/// semantics: "a\nb\n" yields ["a", "b"], "a\nb" yields ["a", "b"], "" yields
/// nothing, "\n" yields [""]. This mirrors the reference data (test.txt ends with a
/// newline and produces exactly 500 entries) and makes encode/decode round-trips
/// byte-exact for any file ending in '\n' (decode re-terminates each line).
/// '\r' is ordinary data and stays inside the line. Returned spans point into an
/// internal buffer and are only valid until the next TryReadLine call.
/// </summary>
internal sealed class ByteLineReader(Stream stream) : IDisposable
{
    private byte[] _buffer = new byte[1 << 20];
    private int _start;          // first unconsumed byte
    private int _end;            // one past last valid byte
    private bool _eof;

    public bool TryReadLine(out ReadOnlySpan<byte> line)
    {
        while (true)
        {
            int nl = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            if (nl >= 0)
            {
                line = _buffer.AsSpan(_start, nl - _start);
                _start = nl + 1;
                return true;
            }

            if (_eof)
            {
                // emit a final unterminated line only if it is non-empty
                if (_start == _end)
                {
                    line = default;
                    return false;
                }
                line = _buffer.AsSpan(_start, _end - _start);
                _start = _end;
                return true;
            }

            // no newline in buffer: compact, grow if the line fills the buffer, refill
            if (_start > 0)
            {
                Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                _end -= _start;
                _start = 0;
            }
            else if (_end == _buffer.Length)
            {
                Array.Resize(ref _buffer, _buffer.Length * 2);
            }

            int read = stream.Read(_buffer, _end, _buffer.Length - _end);
            if (read == 0)
                _eof = true;
            else
                _end += read;
        }
    }

    public void Dispose() => stream.Dispose();
}
