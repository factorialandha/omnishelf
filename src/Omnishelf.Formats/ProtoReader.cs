using System.Text;

namespace Omnishelf.Formats;

/// <summary>
/// A minimal, bounded protobuf wire-format reader: enough to walk length-delimited fields
/// without generated code or a protobuf dependency.
/// </summary>
public ref struct ProtoReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> data = data;
    private int pos;

    public readonly bool End => pos >= data.Length;

    /// <summary>Reads the next field header. Returns false at the end of the buffer.</summary>
    public bool Next(out int field, out int wireType)
    {
        field = 0;
        wireType = 0;
        if (End)
        {
            return false;
        }

        var key = ReadVarint();
        field = (int)(key >> 3);
        wireType = (int)(key & 7);
        if (field <= 0)
        {
            throw new FormatException("Invalid protobuf field number");
        }

        return true;
    }

    public ulong ReadVarint()
    {
        ulong result = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (pos >= data.Length)
            {
                throw new FormatException("Truncated protobuf varint");
            }

            var b = data[pos++];
            result |= (ulong)(b & 0x7f) << shift;
            if ((b & 0x80) == 0)
            {
                return result;
            }
        }

        throw new FormatException("Protobuf varint too long");
    }

    public ReadOnlySpan<byte> ReadBytes()
    {
        var len = ReadVarint();
        if (len > (ulong)(data.Length - pos))
        {
            throw new FormatException("Protobuf length runs past the end");
        }

        var slice = data.Slice(pos, (int)len);
        pos += (int)len;
        return slice;
    }

    public string ReadString()
    {
        var bytes = ReadBytes();
        if (bytes.Length > FormatLimits.MaxStringLength)
        {
            throw new FormatException("Protobuf string too long");
        }

        return Encoding.UTF8.GetString(bytes);
    }

    public void Skip(int wireType)
    {
        switch (wireType)
        {
            case 0:
                ReadVarint();
                break;
            case 1:
                Advance(8);
                break;
            case 2:
                ReadBytes();
                break;
            case 5:
                Advance(4);
                break;
            default:
                throw new FormatException($"Unsupported protobuf wire type {wireType}");
        }
    }

    private void Advance(int n)
    {
        if (n > data.Length - pos)
        {
            throw new FormatException("Truncated protobuf field");
        }

        pos += n;
    }
}
