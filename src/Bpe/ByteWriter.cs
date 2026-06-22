using System.Buffers.Text;

namespace Bpe;

/// <summary>Minimal buffered byte writer for the hot output paths.</summary>
internal sealed class ByteWriter(Stream stream) : IDisposable
{
    private readonly byte[] _buf = new byte[1 << 20];
    private int _pos;

    public void Byte(byte b)
    {
        if (_pos == _buf.Length)
            Flush();
        _buf[_pos++] = b;
    }

    public void Bytes(ReadOnlySpan<byte> data)
    {
        if (data.Length > _buf.Length - _pos)
        {
            Flush();
            if (data.Length > _buf.Length)
            {
                stream.Write(data);
                return;
            }
        }
        data.CopyTo(_buf.AsSpan(_pos));
        _pos += data.Length;
    }

    public void UInt(uint value)
    {
        if (_pos > _buf.Length - 12)
            Flush();
        Utf8Formatter.TryFormat(value, _buf.AsSpan(_pos), out int written);
        _pos += written;
    }

    public void Flush()
    {
        stream.Write(_buf, 0, _pos);
        _pos = 0;
    }

    public void Dispose()
    {
        Flush();
        stream.Dispose();
    }
}
