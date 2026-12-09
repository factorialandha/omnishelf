using System.Text;

namespace Omnishelf.Tests;

/// <summary>Hand-encodes protobuf for test fixtures.</summary>
public static class ProtoFixtures
{
    public static byte[] ProductDb(params (string Uid, string Code, string Path)[] installs)
    {
        var db = new List<byte>();
        foreach (var (uid, code, path) in installs)
        {
            var settings = Field(1, Encoding.UTF8.GetBytes(path));
            var install = Field(1, Encoding.UTF8.GetBytes(uid))
                .Concat(Field(2, Encoding.UTF8.GetBytes(code)))
                .Concat(Varint(4 << 3)).Concat(Varint(7)) // an unknown varint field, skipped
                .Concat(Field(3, settings)).ToArray();
            db.AddRange(Field(1, install));
        }

        return [.. db];
    }

    /// <summary>product.db with flavor folders and base_product_state flags, laid out as on a real PC.</summary>
    public static byte[] ProductDbWithState(params (string Uid, string Code, string Path, string? Flavor, bool Playable, bool UpdateComplete)[] installs)
    {
        var db = new List<byte>();
        foreach (var (uid, code, path, flavor, playable, updateComplete) in installs)
        {
            var settings = Field(1, Encoding.UTF8.GetBytes(path)).Concat(Field(2, "eu"u8.ToArray()));
            if (flavor is not null)
            {
                settings = settings.Concat(Field(13, Encoding.UTF8.GetBytes(flavor)));
            }

            byte[] baseState = [.. Varint(1 << 3), .. Varint(1), .. Varint(2 << 3), .. Varint(playable ? 1UL : 0), .. Varint(3 << 3), .. Varint(updateComplete ? 1UL : 0), .. Field(7, "1.0"u8.ToArray())];
            var install = Field(1, Encoding.UTF8.GetBytes(uid))
                .Concat(Field(2, Encoding.UTF8.GetBytes(code)))
                .Concat(Field(3, [.. settings]))
                .Concat(Field(4, Field(1, baseState))).ToArray();
            db.AddRange(Field(1, install));
        }

        return [.. db];
    }

    public static byte[] Field(int number, byte[] payload) =>
        [.. Varint((ulong)((number << 3) | 2)), .. Varint((ulong)payload.Length), .. payload];

    public static byte[] Varint(ulong v)
    {
        var bytes = new List<byte>();
        do
        {
            var b = (byte)(v & 0x7f);
            v >>= 7;
            bytes.Add(v == 0 ? b : (byte)(b | 0x80));
        }
        while (v != 0);
        return [.. bytes];
    }
}
