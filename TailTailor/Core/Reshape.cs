using System.Numerics;
using System.Text;

namespace TailTailor.Core;

/// <summary>
/// The game's table for fitting models made for one race and gender onto another. Every bone has a matrix, and a vertex
/// moves by the mix of its bones.
/// </summary>
public sealed class RaceShapes
{
    // Rows of a 3x4 matrix, stored so that Vector3.Transform applies it.
    private readonly Dictionary<ushort, Dictionary<string, Matrix4x4>> _toParent = [];
    private readonly Dictionary<ushort, ushort> _parent = [];

    public RaceShapes(byte[] file)
    {
        var r = new BinaryReader(new MemoryStream(file));
        var count = r.ReadInt32();
        if (count is < 1 or > 500)
            throw new InvalidDataException("Unexpected race table.");
        var entries = Enumerable.Range(0, count).Select(_ =>
        {
            var e = (Race: r.ReadUInt16(), Tree: r.ReadInt16(), Offset: r.ReadInt32());
            r.ReadSingle();
            return e;
        }).ToArray();
        var tree = Enumerable.Range(0, count).Select(_ =>
        {
            var t = (Parent: r.ReadInt16(), r.ReadInt16(), r.ReadInt16(), Entry: r.ReadInt16());
            return (t.Parent, t.Entry);
        }).ToArray();
        foreach (var e in entries)
        {
            if (tree[e.Tree].Parent >= 0)
                _parent[e.Race] = entries[tree[tree[e.Tree].Parent].Entry].Race;
            var bones = _toParent[e.Race] = [];
            if (e.Offset == 0)
                continue;
            r.BaseStream.Position = e.Offset;
            var n = r.ReadInt32();
            var names = Enumerable.Range(0, n).Select(_ => (int)r.ReadUInt16()).ToArray();
            if ((n & 1) != 0)
                r.ReadUInt16();
            foreach (var name in names)
            {
                var m = Enumerable.Range(0, 12).Select(_ => r.ReadSingle()).ToArray();
                bones[Name(file, e.Offset + name)] = new Matrix4x4(m[0], m[4], m[8], 0, m[1], m[5], m[9], 0, m[2], m[6], m[10], 0, m[3], m[7], m[11], 1);
            }
        }
    }

    private static string Name(byte[] f, int at) => Encoding.UTF8.GetString(f, at, Array.IndexOf(f, (byte)0, at) - at);

    /// <summary> What the game does to models made for one race when another wears them, or null if it can't. </summary>
    public Dictionary<string, Matrix4x4>? Fit(ushort from, ushort wearer)
    {
        if (from == wearer)
            return [];
        if (!_toParent.TryGetValue(wearer, out var own))
            return null;
        var all = own.ToDictionary();
        for (var race = wearer; _parent.TryGetValue(race, out var parent); race = parent)
        {
            if (parent == from)
                return all;
            foreach (var (bone, m) in _toParent[parent])
                if (all.TryGetValue(bone, out var so))
                    all[bone] = m * so;
        }
        return null;
    }
}

/// <summary>
/// Turns a body made for one race into the shape it needs inside a piece of gear made for another, so that both end up
/// where they belong once the game has fitted that gear to the wearer.
/// </summary>
public sealed class Reshape
{
    private readonly Dictionary<string, Matrix4x4> _body, _gear;
    private readonly IReadOnlyDictionary<string, string> _parents;

    private Reshape(Dictionary<string, Matrix4x4> body, Dictionary<string, Matrix4x4> gear, IReadOnlyDictionary<string, string> parents)
        => (_body, _gear, _parents) = (body, gear, parents);

    /// <param name="parents"> Which bone each bone hangs from. Bones the table doesn't know move with the one they hang from. </param>
    public static Reshape? Between(RaceShapes shapes, ushort body, ushort gear, ushort wearer, IReadOnlyDictionary<string, string> parents)
        => body != gear && shapes.Fit(body, wearer) is { } b && shapes.Fit(gear, wearer) is { } g ? new Reshape(b, g, parents) : null;

    private Matrix4x4 Mix(Dictionary<string, Matrix4x4> fit, IEnumerable<(string Bone, float Weight)> weights)
    {
        if (fit.Count == 0)
            return Matrix4x4.Identity;
        var sum = new Matrix4x4();
        var total = 0f;
        foreach (var (bone, w) in weights)
        {
            Matrix4x4 m = default;
            var found = false;
            var b = bone;
            for (var i = 0; i < 64 && !(found = fit.TryGetValue(b, out m)) && _parents.TryGetValue(b, out var up); ++i)
                b = up;
            if (!found)
                continue;
            sum += m * w;
            total += w;
        }
        return total < 0.01f ? Matrix4x4.Identity : sum * (1 / total);
    }

    public void Apply(Mesh m)
    {
        for (var v = 0; v < m.Count; ++v)
        {
            var weights = m.Weights(v).Where(w => w.Bone < m.Bones.Count).Select(w => (m.Bones[w.Bone], w.Weight)).ToList();
            if (!Matrix4x4.Invert(Mix(_gear, weights), out var back))
                continue;
            var all = Mix(_body, weights) * back;
            m.SetPosition(v, Vector3.Transform(m.Position(v), all));
            // Directions need the inverse, or stretching would tilt them the wrong way.
            if (Matrix4x4.Invert(all, out var inverse) && Vector3.TransformNormal(m.Normal(v), Matrix4x4.Transpose(inverse with { M41 = 0, M42 = 0, M43 = 0 })) is var n && n.LengthSquared() > 1e-10f)
                m.SetNormal(v, Vector3.Normalize(n));
        }
    }

    public byte[] Apply(byte[] model)
    {
        var m = Mdl.Read(model);
        foreach (var x in m.Meshes)
        {
            x.PromotePositions();
            Apply(x);
        }
        return m.Write();
    }
}
