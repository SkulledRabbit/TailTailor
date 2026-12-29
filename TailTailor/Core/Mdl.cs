using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace TailTailor.Core;

public enum Usage : byte { Position, Weights, Indices, Normal, Uv, Tangent2, Tangent1, Color }

public struct Elem
{
    public byte Stream, Offset, Type, UsageRaw, Index;
    public readonly Usage Usage => (Usage)UsageRaw;

    public readonly int Size => Type switch
    {
        0 or 5 or 6 or 8 or 9 or 13 or 16 => 4,
        1 or 7 or 10 or 14 or 17          => 8,
        2                                 => 12,
        3                                 => 16,
        _                                 => throw new InvalidDataException($"Unknown vertex type {Type}"),
    };
}

public sealed class Sub
{
    public List<string> Attributes = [];
    public ushort[] BoneMap = [];
}

public sealed class TooManyVertices() : Exception("The torn mesh has too many vertices.");

/// <summary> One mesh of the most detailed level, with vertices kept in their original raw layout. </summary>
public sealed class Mesh
{
    public List<Elem> Elems = [];
    public int[] Stride = new int[3];
    public List<byte>[] Data = [[], [], []];
    public byte StreamByte;
    public int Count;
    /// <summary> Work in progress may go over what the game allows, as long as the finished mesh doesn't. </summary>
    public int Limit = ushort.MaxValue;
    public string Material = "";
    public List<string> Bones = [];
    public List<Sub> Subs = [];
    public List<int> Tris = [];                 // three vertex indices per triangle
    public List<int> TriSub = [];
    public List<int> CornerSource = [];         // original index position, or -1 for a new corner
    public Dictionary<string, List<(int Corner, int Vertex)>> Shapes = [];

    public int TriCount => TriSub.Count;

    public Elem? Find(Usage u)
    {
        foreach (var e in Elems)
            if (e.Usage == u && e.Index == 0)
                return e;
        return null;
    }

    public Span<byte> Raw(int v, in Elem e)
        => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Data[e.Stream]).Slice(v * Stride[e.Stream] + e.Offset, e.Size);

    public Mesh Clone()
        => new()
        {
            Elems = [..Elems], Stride = [..Stride], Data = [[..Data[0]], [..Data[1]], [..Data[2]]], StreamByte = StreamByte, Count = Count, Limit = Limit,
            Material = Material, Bones = [..Bones], Subs = [..Subs.Select(s => new Sub { Attributes = [..s.Attributes], BoneMap = [..s.BoneMap] })],
            Tris = [..Tris], TriSub = [..TriSub], CornerSource = [..CornerSource],
            Shapes = Shapes.ToDictionary(k => k.Key, k => k.Value.ToList()),
        };

    private static float F(ReadOnlySpan<byte> s, int i) => BinaryPrimitives.ReadSingleLittleEndian(s[(i * 4)..]);
    private static float H(ReadOnlySpan<byte> s, int i) => (float)BinaryPrimitives.ReadHalfLittleEndian(s[(i * 2)..]);

    public Vector3 Position(int v)
    {
        var e = Find(Usage.Position)!.Value;
        var s = Raw(v, e);
        return e.Type is 14 ? new Vector3(H(s, 0), H(s, 1), H(s, 2)) : new Vector3(F(s, 0), F(s, 1), F(s, 2));
    }

    public void SetPosition(int v, Vector3 p)
    {
        var s = Raw(v, Find(Usage.Position)!.Value);
        BinaryPrimitives.WriteSingleLittleEndian(s, p.X);
        BinaryPrimitives.WriteSingleLittleEndian(s[4..], p.Y);
        BinaryPrimitives.WriteSingleLittleEndian(s[8..], p.Z);
    }

    /// <summary> Half floats step by almost a millimetre at body height, too coarse for torn edges. </summary>
    public void PromotePositions()
    {
        var pi = Elems.FindIndex(e => e.Usage is Usage.Position);
        if (pi < 0 || Elems[pi].Type is 2 or 3)
            return;
        if (Elems[pi].Type is not 14)
            throw new InvalidDataException($"Unexpected position type {Elems[pi].Type}");

        var stream = Elems[pi].Stream;
        var order = Enumerable.Range(0, Elems.Count).Where(i => Elems[i].Stream == stream).OrderBy(i => Elems[i].Offset).ToList();
        var old = Elems.ToArray();
        var offset = 0;
        foreach (var i in order)
        {
            var e = Elems[i];
            if (i == pi)
                e.Type = 2;
            e.Offset = (byte)offset;
            offset += e.Size;
            Elems[i] = e;
        }

        var positions = Enumerable.Range(0, Count).Select(v =>
        {
            var s = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Data[stream])[(v * Stride[stream] + old[pi].Offset)..];
            return new Vector3(H(s, 0), H(s, 1), H(s, 2));
        }).ToArray();
        var fresh = new byte[Count * offset];
        for (var v = 0; v < Count; ++v)
            foreach (var i in order)
                if (i != pi)
                    for (var b = 0; b < old[i].Size; ++b)
                        fresh[v * offset + Elems[i].Offset + b] = Data[stream][v * Stride[stream] + old[i].Offset + b];
        Data[stream] = [..fresh];
        Stride[stream] = offset;
        for (var v = 0; v < Count; ++v)
            SetPosition(v, positions[v]);
    }

    public Vector3 Normal(int v)
    {
        if (Find(Usage.Normal) is not { } e)
            return Vector3.UnitY;
        var s = Raw(v, e);
        var n = e.Type switch
        {
            2 or 3 => new Vector3(F(s, 0), F(s, 1), F(s, 2)),
            14     => new Vector3(H(s, 0), H(s, 1), H(s, 2)),
            _      => new Vector3(s[0], s[1], s[2]) / 127.5f - Vector3.One,
        };
        return n.LengthSquared() > 1e-10f ? Vector3.Normalize(n) : Vector3.UnitY;
    }

    public void SetNormal(int v, Vector3 n)
    {
        if (Find(Usage.Normal) is { } e)
            WriteDirection(Raw(v, e), e.Type, n);
    }

    /// <summary> Direction along the surface that lighting uses. Without it, new geometry would keep the one of the cloth it was copied from. </summary>
    public void SetTangent(int v, Vector3 t)
    {
        foreach (var e in Elems)
            if (e.Usage is Usage.Tangent1 or Usage.Tangent2 && e.Index == 0)
                WriteDirection(Raw(v, e), e.Type, t);
    }

    private static void WriteDirection(Span<byte> s, byte type, Vector3 n)
    {
        for (var i = 0; i < 3; ++i)
        {
            if (type is 2 or 3)
                BinaryPrimitives.WriteSingleLittleEndian(s[(i * 4)..], n[i]);
            else if (type is 14)
                BinaryPrimitives.WriteHalfLittleEndian(s[(i * 2)..], (Half)n[i]);
            else
                s[i] = (byte)Math.Clamp(MathF.Round((n[i] + 1) * 127.5f), 0, 255);
        }
    }

    /// <summary> Weights as (local bone index, weight). Four or eight per vertex, depending on the model. </summary>
    public List<(int Bone, float Weight)> Weights(int v)
    {
        List<(int, float)> ret = [];
        if (Find(Usage.Weights) is not { } we || Find(Usage.Indices) is not { } ie)
            return ret;
        Span<byte> w = Raw(v, we), b = Raw(v, ie);
        for (var i = 0; i < Math.Min(w.Length, b.Length); ++i)
            if (w[i] > 0)
                ret.Add((b[i], w[i] / 255f));
        return ret;
    }

    public void SetWeights(int v, IEnumerable<(int Bone, float Weight)> weights)
    {
        if (Find(Usage.Weights) is not { } we || Find(Usage.Indices) is not { } ie)
            return;
        Span<byte> w = Raw(v, we), b = Raw(v, ie);
        var slots = Math.Min(w.Length, b.Length);
        var list = weights.GroupBy(x => x.Bone).Select(g => (Bone: g.Key, Weight: g.Sum(x => x.Weight)))
            .Where(x => x.Weight > 0.002f).OrderByDescending(x => x.Weight).Take(slots).ToList();
        var total = list.Sum(x => x.Weight);
        if (total <= 0)
            return;
        w.Clear();
        b.Clear();
        var left = 255;
        for (var i = 0; i < list.Count; ++i)
        {
            var q = Math.Min(left, (int)MathF.Round(list[i].Weight / total * 255));
            w[i] = (byte)q;
            b[i] = (byte)list[i].Bone;
            left -= q;
        }
        w[0] += (byte)left;
    }

    public int Copy(int v)
    {
        for (var s = 0; s < 3; ++s)
            if (Stride[s] > 0)
                Data[s].AddRange(Data[s].GetRange(v * Stride[s], Stride[s]));
        if (Count >= Limit)
            throw new TooManyVertices();
        return Count++;
    }

    public int Lerp(int a, int b, float t)
    {
        var n = Copy(t < 0.5f ? a : b);
        foreach (var e in Elems)
        {
            if (e.Usage is Usage.Weights or Usage.Indices)
                continue;
            Span<byte> x = Raw(a, e), y = Raw(b, e), o = Raw(n, e);
            switch (e.Type)
            {
                case 0 or 1 or 2 or 3:
                    for (var i = 0; i < x.Length; i += 4)
                        BinaryPrimitives.WriteSingleLittleEndian(o[i..], float.Lerp(F(x, i / 4), F(y, i / 4), t));
                    break;
                case 13 or 14:
                    for (var i = 0; i < x.Length; i += 2)
                        BinaryPrimitives.WriteHalfLittleEndian(o[i..], (Half)float.Lerp(H(x, i / 2), H(y, i / 2), t));
                    break;
                case 5 or 8:
                    for (var i = 0; i < x.Length; ++i)
                        o[i] = (byte)MathF.Round(float.Lerp(x[i], y[i], t));
                    break;
                case 16 or 17:
                    for (var i = 0; i < x.Length; i += 2)
                        BinaryPrimitives.WriteUInt16LittleEndian(o[i..], (ushort)MathF.Round(float.Lerp(
                            BinaryPrimitives.ReadUInt16LittleEndian(x[i..]), BinaryPrimitives.ReadUInt16LittleEndian(y[i..]), t)));
                    break;
                default:
                    for (var i = 0; i < x.Length; i += 2)
                        BinaryPrimitives.WriteInt16LittleEndian(o[i..], (short)MathF.Round(float.Lerp(
                            BinaryPrimitives.ReadInt16LittleEndian(x[i..]), BinaryPrimitives.ReadInt16LittleEndian(y[i..]), t)));
                    break;
            }
        }

        SetWeights(n, Weights(a).Select(w => (w.Bone, w.Weight * (1 - t))).Concat(Weights(b).Select(w => (w.Bone, w.Weight * t))));
        return n;
    }

    /// <summary> Turn a copied vertex around so it can shade the inside of the cloth. </summary>
    public void Flip(int v)
    {
        foreach (var e in Elems)
        {
            if (e.Usage is not (Usage.Normal or Usage.Tangent1 or Usage.Tangent2))
                continue;
            var s = Raw(v, e);
            if (e.Type is 8)
                for (var i = 0; i < 3; ++i)
                    s[i] = (byte)(255 - s[i]);
            else if (e.Type is 2 or 3)
                for (var i = 0; i < 3; ++i)
                    BinaryPrimitives.WriteSingleLittleEndian(s[(i * 4)..], -F(s, i));
            else if (e.Type is 14)
                for (var i = 0; i < 3; ++i)
                    BinaryPrimitives.WriteHalfLittleEndian(s[(i * 2)..], (Half)(-H(s, i)));
        }
    }

    public void AddTri(int a, int b, int c, int sub)
    {
        Tris.AddRange([a, b, c]);
        TriSub.Add(sub);
        CornerSource.AddRange([-1, -1, -1]);
    }

    /// <summary>
    /// Shapes are second versions of parts of the clothes, such as a narrower waist, that the game switches on by swapping
    /// vertices at their original corners. Corners made by cutting would be left behind, and whole triangles would sink into
    /// the layer beneath. So those that are on become the real thing. They stay listed, so that they can still be seen to be on.
    /// </summary>
    /// <param name="near"> Only shapes that change something here. Others, such as wrists, may still be switched later. </param>
    public void Settle(IReadOnlySet<string> on, Func<Vector3, bool> near)
    {
        Dictionary<int, int>? corners = null;
        foreach (var (name, list) in Shapes)
        {
            if (!on.Contains(name) || !list.Any(x => x.Vertex < Count && near(Position(x.Vertex))))
                continue;
            if (corners == null)
            {
                corners = [];
                for (var c = 0; c < CornerSource.Count; ++c)
                    if (CornerSource[c] >= 0)
                        corners.TryAdd(CornerSource[c], c);
            }
            foreach (var (corner, vertex) in list)
                if (vertex < Count && corners.TryGetValue(corner, out var c))
                    Tris[c] = vertex;
        }
    }

    /// <summary> Throw away vertices nothing uses. Returns the new index of each old vertex, or -1. </summary>
    public int[] Compact()
    {
        var map = new int[Count];
        foreach (var v in Tris)
            map[v] = 1;
        foreach (var (_, v) in Shapes.Values.SelectMany(s => s))
            if (v < Count)
                map[v] = 1;
        var n = 0;
        for (var v = 0; v < map.Length; ++v)
            map[v] = map[v] == 1 ? n++ : -1;
        if (n == Count)
            return map;
        for (var s = 0; s < 3; ++s)
        {
            if (Stride[s] == 0)
                continue;
            var from = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Data[s]);
            var to = new byte[n * Stride[s]];
            for (var v = 0; v < map.Length; ++v)
                if (map[v] >= 0)
                    from.Slice(v * Stride[s], Stride[s]).CopyTo(to.AsSpan(map[v] * Stride[s]));
            Data[s] = [..to];
        }
        for (var i = 0; i < Tris.Count; ++i)
            Tris[i] = map[Tris[i]];
        foreach (var k in Shapes.Keys.ToArray())
            Shapes[k] = Shapes[k].Where(x => x.Vertex < map.Length).Select(x => (x.Corner, map[x.Vertex])).ToList();
        Count = n;
        return map;
    }

    /// <summary> Keep only some triangles. Shape data follows the corners that survive. </summary>
    public void Filter(Func<int, bool> keep)
    {
        List<int> t = [], s = [], c = [];
        for (var i = 0; i < TriCount; ++i)
        {
            if (!keep(i))
                continue;
            t.AddRange([Tris[3 * i], Tris[3 * i + 1], Tris[3 * i + 2]]);
            c.AddRange([CornerSource[3 * i], CornerSource[3 * i + 1], CornerSource[3 * i + 2]]);
            s.Add(TriSub[i]);
        }
        (Tris, TriSub, CornerSource) = (t, s, c);
    }
}

public sealed class Mdl
{
    private const int HeaderSize = 0x44;
    private const int DeclSize = 17 * 8;

    public float Radius, ModelClip, ShadowClip;
    public byte Flags1, Flags2, Flags3, BgMat, BgCrest;
    public ushort Culling, Unknown8, Unknown9;
    public bool IndexStreaming, EdgeGeometry;
    public float ModelRange, TextureRange;
    public List<byte[]> ElementIds = [];
    public List<string> Bones = [];
    public List<Mesh> Meshes = [];

    public static Mdl Read(byte[] file)
    {
        var r = new BinaryReader(new MemoryStream(file));
        var version = r.ReadUInt32();
        if (version is not (0x01000005 or 0x01000006))
            throw new InvalidDataException($"Unsupported model version {version:X}");
        r.ReadUInt32();
        r.ReadUInt32();
        int declCount = r.ReadUInt16();
        r.ReadUInt16();
        var vOff = r.ReadUInt32();
        r.BaseStream.Position += 8;
        var iOff = r.ReadUInt32();
        r.BaseStream.Position += 8 + 24;
        r.ReadByte();
        var m = new Mdl { IndexStreaming = r.ReadBoolean(), EdgeGeometry = r.ReadBoolean() };
        r.BaseStream.Position = HeaderSize;

        List<List<Elem>> decls = [];
        for (var i = 0; i < declCount; ++i)
        {
            var start = r.BaseStream.Position;
            List<Elem> list = [];
            for (var k = 0; k < 17; ++k)
            {
                var e = new Elem { Stream = r.ReadByte(), Offset = r.ReadByte(), Type = r.ReadByte(), UsageRaw = r.ReadByte(), Index = r.ReadByte() };
                r.BaseStream.Position += 3;
                if (e.Stream == 255)
                    break;
                list.Add(e);
            }
            decls.Add(list);
            r.BaseStream.Position = start + DeclSize;
        }

        r.ReadUInt32();
        var strings = r.ReadBytes((int)r.ReadUInt32());
        string Str(uint o)
        {
            var s = strings.AsSpan((int)o);
            return Encoding.UTF8.GetString(s[..s.IndexOf((byte)0)]);
        }

        m.Radius = r.ReadSingle();
        int meshCount = r.ReadUInt16(), attrCount = r.ReadUInt16(), subCount = r.ReadUInt16(), matCount = r.ReadUInt16(), boneCount = r.ReadUInt16(),
            tableCount = r.ReadUInt16(), shapeCount = r.ReadUInt16(), shapeMeshCount = r.ReadUInt16(), shapeValueCount = r.ReadUInt16();
        r.ReadByte();
        m.Flags1 = r.ReadByte();
        int elementIds = r.ReadUInt16(), terrainMeshes = r.ReadByte();
        m.Flags2 = r.ReadByte();
        m.ModelClip = r.ReadSingle();
        m.ShadowClip = r.ReadSingle();
        m.Culling = r.ReadUInt16();
        int terrainSubs = r.ReadUInt16();
        m.Flags3 = r.ReadByte();
        m.BgMat = r.ReadByte();
        m.BgCrest = r.ReadByte();
        if (r.ReadByte() != 0)
            throw new InvalidDataException("Models with neck morphs are not supported.");
        int tableTotal = r.ReadUInt16();
        m.Unknown8 = r.ReadUInt16();
        m.Unknown9 = r.ReadUInt16();
        r.BaseStream.Position += 6;
        for (var i = 0; i < elementIds; ++i)
            m.ElementIds.Add(r.ReadBytes(32));

        int lodMesh = r.ReadUInt16(), lodMeshCount = r.ReadUInt16();
        m.ModelRange = r.ReadSingle();
        m.TextureRange = r.ReadSingle();
        r.BaseStream.Position += 180 - 12;
        if ((m.Flags2 & 0x10) != 0)
            r.BaseStream.Position += 3 * 40;

        var ms = new (int Verts, int Mat, int Sub, int SubCount, int Table, uint Start, uint[] Off, byte[] Stride, byte StreamByte)[meshCount];
        for (var i = 0; i < meshCount; ++i)
        {
            int verts = r.ReadUInt16();
            r.ReadUInt16();
            r.ReadUInt32();
            ms[i] = (verts, r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt32(),
                [r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32()], r.ReadBytes(3), r.ReadByte());
        }

        uint[] U32(int n) => Enumerable.Range(0, n).Select(_ => r.ReadUInt32()).ToArray();
        var attrs = U32(attrCount).Select(Str).ToArray();
        r.BaseStream.Position += terrainMeshes * 20;
        var subs = Enumerable.Range(0, subCount).Select(_ => (Off: r.ReadUInt32(), Count: r.ReadUInt32(), Mask: r.ReadUInt32(), Bone: r.ReadUInt16(), Bones: r.ReadUInt16())).ToArray();
        r.BaseStream.Position += terrainSubs * 12;
        var mats = U32(matCount).Select(Str).ToArray();
        m.Bones = U32(boneCount).Select(Str).ToList();

        List<ushort[]> tables = [];
        if (version is 0x01000005)
        {
            for (var i = 0; i < tableCount; ++i)
            {
                var t = Enumerable.Range(0, 64).Select(_ => r.ReadUInt16()).ToArray();
                tables.Add(t[..(int)Math.Min(64, r.ReadUInt32())]);
            }
        }
        else
        {
            for (var i = 0; i < tableCount; ++i)
            {
                var at = r.BaseStream.Position;
                int off = r.ReadUInt16(), n = r.ReadUInt16();
                r.BaseStream.Position = at + off * 4;
                tables.Add(Enumerable.Range(0, n).Select(_ => r.ReadUInt16()).ToArray());
                r.BaseStream.Position = at + 4;
            }
            r.BaseStream.Position += tableTotal * 2;
        }

        var shapes = Enumerable.Range(0, shapeCount).Select(_ =>
        {
            var name = Str(r.ReadUInt32());
            int start = r.ReadUInt16();
            r.BaseStream.Position += 4;
            int count = r.ReadUInt16();
            r.BaseStream.Position += 4;
            return (Name: name, Start: start, Count: count);
        }).ToArray();
        var shapeMeshes = Enumerable.Range(0, shapeMeshCount).Select(_ => (Start: r.ReadUInt32(), Count: r.ReadUInt32(), Value: r.ReadUInt32())).ToArray();
        var values = Enumerable.Range(0, shapeValueCount).Select(_ => (Corner: r.ReadUInt16(), Vertex: r.ReadUInt16())).ToArray();
        var boneMap = Enumerable.Range(0, (int)r.ReadUInt32() / 2).Select(_ => r.ReadUInt16()).ToArray();

        for (var i = lodMesh; i < lodMesh + lodMeshCount; ++i)
        {
            var s = ms[i];
            var mesh = new Mesh
            {
                Elems = decls[i], Count = s.Verts, StreamByte = s.StreamByte, Material = mats[s.Mat],
                Stride = [s.Stride[0], s.Stride[1], s.Stride[2]],
                Bones = s.Table < tables.Count ? tables[s.Table].Select(b => m.Bones[b]).ToList() : [],
            };
            for (var k = 0; k < 3; ++k)
                if (mesh.Stride[k] > 0)
                    mesh.Data[k] = [..file.AsSpan((int)(vOff + s.Off[k]), s.Verts * mesh.Stride[k])];
            for (var k = 0; k < s.SubCount; ++k)
            {
                var sb = subs[s.Sub + k];
                mesh.Subs.Add(new Sub
                {
                    Attributes = attrs.Where((_, a) => a < 32 && (sb.Mask >> a & 1) != 0).ToList(),
                    BoneMap = sb.Bone + sb.Bones <= boneMap.Length ? boneMap[sb.Bone..(sb.Bone + sb.Bones)] : [],
                });
                for (var x = 0; x < sb.Count; ++x)
                {
                    mesh.Tris.Add(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan((int)(iOff + (sb.Off + x) * 2))));
                    mesh.CornerSource.Add((int)(sb.Off + x - s.Start));
                }
                for (var x = 0; x < sb.Count / 3; ++x)
                    mesh.TriSub.Add(k);
            }
            foreach (var sh in shapes)
                foreach (var sm in shapeMeshes.Skip(sh.Start).Take(sh.Count))
                    if (sm.Start == s.Start && sm.Value + sm.Count <= values.Length)
                        mesh.Shapes[sh.Name] = values.AsSpan((int)sm.Value, (int)sm.Count).ToArray().Select(v => ((int)v.Corner, (int)v.Vertex)).ToList();
            m.Meshes.Add(mesh);
        }
        return m;
    }

    /// <summary> Write a version 6 model with one level of detail. </summary>
    public byte[] Write()
    {
        var meshes = Meshes.Where(x => x.TriCount > 0).ToList();
        if (meshes.Count == 0)
            throw new InvalidOperationException("The model has no triangles left.");
        if (meshes.Any(x => x.Count > ushort.MaxValue))
            throw new TooManyVertices();

        var bones = Bones.ToList();
        foreach (var b in meshes.SelectMany(x => x.Bones))
            if (!bones.Contains(b))
                bones.Add(b);
        var attrs = meshes.SelectMany(x => x.Subs).SelectMany(x => x.Attributes).Distinct().ToList();
        if (attrs.Count > 32)
            throw new InvalidOperationException("The merged model has too many attributes.");
        var mats = meshes.Select(x => x.Material).Distinct().ToList();
        var shapeNames = meshes.SelectMany(x => x.Shapes.Keys).Distinct().ToList();

        // Vertex and index data.
        List<byte> vb = [];
        List<ushort> ib = [];
        List<(int Start, int Count, uint[] Off)> placed = [];
        List<(uint Off, uint Count, uint Mask, ushort Bone, ushort Bones)> subs = [];
        List<ushort> boneMap = [];
        List<(int First, int Count)> meshSubs = [];
        Dictionary<string, List<(uint Start, List<(ushort, ushort)> Values)>> shapes = shapeNames.ToDictionary(n => n, _ => new List<(uint, List<(ushort, ushort)>)>());
        foreach (var x in meshes)
        {
            var off = new uint[3];
            for (var k = 0; k < 3; ++k)
            {
                off[k] = (uint)vb.Count;
                vb.AddRange(x.Data[k]);
                if (x.Stride[k] == 0)
                    off[k] = 0;
            }
            var start = ib.Count;
            var firstSub = subs.Count;
            Dictionary<int, List<int>> corner = [];   // a split triangle can use one original corner twice
            for (var k = 0; k < x.Subs.Count; ++k)
            {
                var from = ib.Count;
                for (var t = 0; t < x.TriCount; ++t)
                {
                    if (x.TriSub[t] != k)
                        continue;
                    for (var c = 0; c < 3; ++c)
                    {
                        if (x.CornerSource[3 * t + c] is var o and >= 0)
                        {
                            if (!corner.TryGetValue(o, out var l))
                                corner[o] = l = [];
                            l.Add(ib.Count - start);
                        }
                        ib.Add((ushort)x.Tris[3 * t + c]);
                    }
                }
                uint mask = 0;
                foreach (var a in x.Subs[k].Attributes)
                    mask |= 1u << attrs.IndexOf(a);
                subs.Add(((uint)from, (uint)(ib.Count - from), mask, (ushort)boneMap.Count, (ushort)x.Subs[k].BoneMap.Length));
                boneMap.AddRange(x.Subs[k].BoneMap);
            }
            meshSubs.Add((firstSub, x.Subs.Count));
            placed.Add((start, ib.Count - start, off));
            foreach (var (name, list) in x.Shapes)
            {
                // Shape corners are 16-bit, so ones pushed past that range are dropped.
                var kept = list.Where(v => corner.ContainsKey(v.Corner))
                    .SelectMany(v => corner[v.Corner].Where(at => at <= ushort.MaxValue).Select(at => ((ushort)at, (ushort)v.Vertex))).ToList();
                if (kept.Count > 0)
                    shapes[name].Add(((uint)start, kept));
            }
            while (ib.Count % 8 != 0)
                ib.Add(0);
        }
        shapeNames.RemoveAll(n => shapes[n].Count == 0);
        while (vb.Count % 16 != 0)
            vb.Add(0);
        if (shapeNames.Sum(n => shapes[n].Sum(v => v.Values.Count)) > ushort.MaxValue)
            shapeNames.Clear();

        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(new byte[HeaderSize]);
        foreach (var x in meshes)
        {
            foreach (var e in x.Elems)
            {
                w.Write([e.Stream, e.Offset, e.Type, e.UsageRaw, e.Index]);
                w.Write(new byte[3]);
            }
            w.Write((byte)255);
            w.Write(new byte[(17 - x.Elems.Count) * 8 - 1]);
        }

        List<byte> str = [];
        uint[] Strings(IEnumerable<string> list) => list.Select(s =>
        {
            var at = (uint)str.Count;
            str.AddRange(Encoding.UTF8.GetBytes(s));
            str.Add(0);
            return at;
        }).ToArray();
        uint[] sa = Strings(attrs), sb = Strings(bones), sm = Strings(mats), ss = Strings(shapeNames);
        while (str.Count % 4 != 0)
            str.Add(0);
        w.Write((ushort)(attrs.Count + bones.Count + mats.Count + shapeNames.Count));
        w.Write((ushort)0);
        w.Write((uint)str.Count);
        w.Write(str.ToArray());

        var tables = meshes.Select(x => x.Bones.Select(b => (ushort)bones.IndexOf(b)).ToArray()).ToList();
        var tableTotal = tables.Sum(t => (t.Length + 1) / 2 * 2);
        w.Write(Radius);
        foreach (var n in new[] { meshes.Count, attrs.Count, subs.Count, mats.Count, bones.Count, tables.Count, shapeNames.Count,
                     shapeNames.Sum(n => shapes[n].Count), shapeNames.Sum(n => shapes[n].Sum(v => v.Values.Count)) })
            w.Write(checked((ushort)n));
        w.Write((byte)1);
        w.Write(Flags1);
        w.Write((ushort)ElementIds.Count);
        w.Write((byte)0);
        w.Write((byte)(Flags2 & ~0x10));
        w.Write(ModelClip);
        w.Write(ShadowClip);
        w.Write(Culling);
        w.Write((ushort)0);
        w.Write([Flags3, BgMat, BgCrest, 0]);
        w.Write((ushort)tableTotal);
        w.Write(Unknown8);
        w.Write(Unknown9);
        w.Write(new byte[6]);
        foreach (var e in ElementIds)
            w.Write(e);
        var lodAt = ms.Position;
        w.Write(new byte[180]);
        for (var i = 0; i < meshes.Count; ++i)
        {
            var x = meshes[i];
            w.Write((ushort)x.Count);
            w.Write((ushort)0);
            w.Write((uint)placed[i].Count);
            w.Write((ushort)mats.IndexOf(x.Material));
            w.Write((ushort)meshSubs[i].First);
            w.Write((ushort)meshSubs[i].Count);
            w.Write((ushort)i);
            w.Write((uint)placed[i].Start);
            foreach (var o in placed[i].Off)
                w.Write(o);
            w.Write([(byte)x.Stride[0], (byte)x.Stride[1], (byte)x.Stride[2], x.StreamByte]);
        }
        foreach (var o in sa)
            w.Write(o);
        foreach (var s in subs)
        {
            w.Write(s.Off);
            w.Write(s.Count);
            w.Write(s.Mask);
            w.Write(s.Bone);
            w.Write(s.Bones);
        }
        foreach (var o in sm)
            w.Write(o);
        foreach (var o in sb)
            w.Write(o);

        var ahead = 0;
        for (var i = 0; i < tables.Count; ++i)
        {
            w.Write(checked((ushort)(tables.Count - i + ahead)));
            w.Write((ushort)tables[i].Length);
            ahead += (tables[i].Length + 1) / 2;
        }
        foreach (var t in tables)
        {
            foreach (var b in t)
                w.Write(b);
            if (t.Length % 2 != 0)
                w.Write((ushort)0);
        }

        int shapeMesh = 0, shapeValue = 0;
        for (var i = 0; i < shapeNames.Count; ++i)
        {
            w.Write(ss[i]);
            w.Write((ushort)shapeMesh);
            w.Write(new byte[4]);
            w.Write((ushort)shapes[shapeNames[i]].Count);
            w.Write(new byte[4]);
            shapeMesh += shapes[shapeNames[i]].Count;
        }
        foreach (var x in shapeNames.SelectMany(n => shapes[n]))
        {
            w.Write(x.Start);
            w.Write((uint)x.Values.Count);
            w.Write((uint)shapeValue);
            shapeValue += x.Values.Count;
        }
        foreach (var (c, v) in shapeNames.SelectMany(n => shapes[n]).SelectMany(x => x.Values))
        {
            w.Write(c);
            w.Write(v);
        }
        w.Write((uint)boneMap.Count * 2);
        foreach (var b in boneMap)
            w.Write(b);
        var pad = (int)((8 - (ms.Position + 1) % 8) % 8);
        w.Write((byte)pad);
        w.Write(new byte[pad]);

        WriteBoxes(w, meshes, bones);
        var total = (uint)ms.Position;
        w.Write(vb.ToArray());
        foreach (var i in ib)
            w.Write(i);

        uint stack = (uint)(meshes.Count * DeclSize), ibAt = total + (uint)vb.Count, ibSize = (uint)ib.Count * 2;
        ms.Position = 0;
        w.Write(0x01000006u);
        w.Write(stack);
        w.Write(total - stack - HeaderSize);
        w.Write((ushort)meshes.Count);
        w.Write((ushort)mats.Count);
        foreach (var o in new[] { total, 0u, 0u, ibAt, 0u, 0u, (uint)vb.Count, 0u, 0u, ibSize, 0u, 0u })
            w.Write(o);
        w.Write([1, (byte)(IndexStreaming ? 1 : 0), (byte)(EdgeGeometry ? 1 : 0), 0]);

        ms.Position = lodAt;
        for (var l = 0; l < 3; ++l)
        {
            w.Write((ushort)(l == 0 ? 0 : meshes.Count));
            w.Write((ushort)(l == 0 ? meshes.Count : 0));
            w.Write(ModelRange);
            w.Write(TextureRange);
            for (var k = 0; k < 4; ++k)
            {
                w.Write((ushort)meshes.Count);
                w.Write((ushort)0);
            }
            w.Write(0u);
            w.Write(l == 0 ? ibAt : 0u);
            w.Write(0u);
            w.Write(0u);
            w.Write(l == 0 ? (uint)vb.Count : 0u);
            w.Write(l == 0 ? ibSize : 0u);
            w.Write(l == 0 ? total : 0u);
            w.Write(l == 0 ? ibAt : 0u);
        }
        return ms.ToArray();
    }

    private static void WriteBoxes(BinaryWriter w, List<Mesh> meshes, List<string> bones)
    {
        var big = new Vector3(float.MaxValue);
        Vector3 lo = big, hi = -big;
        var box = bones.Select(_ => (Lo: big, Hi: -big)).ToArray();
        foreach (var x in meshes)
        {
            var map = x.Bones.Select(b => bones.IndexOf(b)).ToArray();
            for (var v = 0; v < x.Count; ++v)
            {
                var p = x.Position(v);
                (lo, hi) = (Vector3.Min(lo, p), Vector3.Max(hi, p));
                foreach (var (b, _) in x.Weights(v))
                    if (b < map.Length)
                        box[map[b]] = (Vector3.Min(box[map[b]].Lo, p), Vector3.Max(box[map[b]].Hi, p));
            }
        }
        void Box(Vector3 a, Vector3 b)
        {
            foreach (var f in new[] { a.X, a.Y, a.Z, 1f, b.X, b.Y, b.Z, 1f })
                w.Write(f);
        }
        Box(Vector3.Min(lo, Vector3.Zero), Vector3.Max(hi, Vector3.Zero));
        Box(lo, hi);
        w.Write(new byte[64]);
        foreach (var b in box)
        {
            if (b.Lo.X > b.Hi.X)
                w.Write(new byte[32]);
            else
                Box(b.Lo, b.Hi);
        }
    }
}
