using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace TailTailor.Core;

/// <summary>
/// Makes a material of one plain colour from the material of the gear. Everything the game needs to draw it stays as it was;
/// only the table of colours changes, and dyes no longer apply.
/// </summary>
public static class Material
{
    private const uint DiffuseSampler = 0x115306BE;
    private static readonly string[] Known = ["character.shpk", "characterlegacy.shpk"];

    /// <param name="white"> Game path of a white texture, used in place of a colour texture if the material has one. </param>
    /// <returns> Null if this kind of material can't be coloured. </returns>
    public static (byte[] File, bool UsesWhite)? Colored(byte[] original, Look look, string white)
    {
        var f = original.ToList();
        ushort U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(at));
        if (original.Length < 16)
            return null;
        int data = U16(6), strings = U16(8), shader = U16(10), textures = original[12], sets = original[13] + original[14], extra = original[15];
        int stringsAt = 16 + 4 * (textures + sets), extraAt = stringsAt + strings, dataAt = extraAt + extra, end = dataAt + data;
        if (end + 12 > original.Length || shader >= strings || extra < 1)
            return null;
        var name = original.AsSpan(stringsAt + shader, strings - shader);
        var package = Encoding.UTF8.GetString(name[..Math.Max(0, name.IndexOf((byte)0))]);
        uint flags = 0;
        for (var i = 0; i < Math.Min(extra, 4); ++i)
            flags |= (uint)original[extraAt + i] << (8 * i);
        if (!Known.Contains(package) || (flags & 4) == 0)
            return null;

        var logs = flags >> 4 & 0xFF;
        var (rows, width) = logs switch { 0 or 0x42 => (16, 16), 0x53 => (32, 32), _ => (0, 0) };
        var table = rows * width * 2;
        if (rows == 0 || data < table)
            return null;
        var row = Row(original.AsSpan(dataAt, width * 2), width, package == Known[1], look);
        for (var i = 0; i < rows; ++i)
            for (var k = 0; k < row.Length; ++k)
                f[dataAt + i * row.Length + k] = row[k];
        for (var i = dataAt + table; i < end; ++i)
            f[i] = 0;

        // A colour texture would tint everything, so swap it for a white one.
        int values = U16(end), keys = U16(end + 2), constants = U16(end + 4), samplers = U16(end + 6), samplersAt = end + 12 + 8 * (keys + constants);
        var diffuse = -1;
        for (var i = 0; i < samplers && samplersAt + 12 * i + 12 <= original.Length; ++i)
            if (BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(samplersAt + 12 * i)) == DiffuseSampler)
                diffuse = original[samplersAt + 12 * i + 8];
        if (diffuse < 0 || diffuse >= textures)
            return ([..f], false);
        var added = Encoding.UTF8.GetBytes(white + "\0").ToList();
        while ((strings + added.Count) % 4 != 0)
            added.Add(0);
        if (original.Length + added.Count > ushort.MaxValue)
            return null;
        void Set(int at, int value) => (f[at], f[at + 1]) = ((byte)value, (byte)(value >> 8));
        Set(16 + 4 * diffuse, strings);
        // Without this flag the game loads exactly the file named here.
        Set(18 + 4 * diffuse, U16(18 + 4 * diffuse) & 0x7FFF);
        Set(4, original.Length + added.Count);
        Set(8, strings + added.Count);
        f.InsertRange(extraAt, added);
        return ([..f], true);
    }

    private static byte[] Row(ReadOnlySpan<byte> first, int width, bool legacyShader, Look look)
    {
        var r = first.ToArray();
        void Set(int i, float v) => BinaryPrimitives.WriteHalfLittleEndian(r.AsSpan(2 * i), (Half)v);
        // The game keeps colours squared.
        var c = look.Color * look.Color;
        var metal = look.Finish is Finish.Metal;
        var rough = look.Finish switch { Finish.Metal => 0.25f, Finish.Leather => 0.45f, Finish.Glowing => 0.6f, _ => 0.85f };
        var gloss = look.Finish switch { Finish.Metal => 40f, Finish.Leather => 15f, _ => 3f };
        var shine = look.Finish switch { Finish.Metal => 1.5f, Finish.Leather => 0.6f, _ => 0.15f };
        var spec = metal ? c : Vector3.One;
        var glow = look.Finish is Finish.Glowing ? c : Vector3.Zero;
        for (var i = 0; i < 3; ++i)
        {
            Set(i, c[i]);
            Set(4 + i, spec[i]);
            Set(8 + i, glow[i]);
        }
        if (width == 16)
        {
            Set(3, shine);
            Set(7, gloss);
            return r;
        }
        if (legacyShader)
        {
            Set(3, gloss);
            Set(7, shine);
        }
        // No sheen, one roughness, no reflection picture and no weave pattern.
        Set(12, look.Finish is Finish.Fabric ? 0.1f : 0);
        Set(16, rough);
        Set(18, metal ? 1 : 0);
        Set(19, 0);
        Set(21, 0);
        Set(26, 0);
        return r;
    }

    /// <summary> A small white texture. </summary>
    public static byte[] White()
    {
        const int size = 4;
        var f = new byte[80 + size * size * 4];
        var w = new BinaryWriter(new MemoryStream(f));
        w.Write(0x00800000u); // flat texture
        w.Write(0x1450u);     // four bytes for each pixel
        w.Write((ushort)size);
        w.Write((ushort)size);
        w.Write((ushort)1);
        w.Write((byte)1);
        w.Write((byte)1);
        w.Write(new byte[12]);
        w.Write(80u);
        f.AsSpan(80).Fill(255);
        return f;
    }
}
