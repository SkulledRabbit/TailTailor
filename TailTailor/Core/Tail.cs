using System.Numerics;
using System.Text.RegularExpressions;

namespace TailTailor.Core;

/// <summary> Where the tail runs: a line from inside the body outwards, and the tail's own surface if there is one. </summary>
public sealed class Tail
{
    // Only the part near the body matters. Further out it hangs somewhere else as soon as it moves.
    private const float Near = 0.25f, Inside = 0.08f;
    private readonly List<(Vector3 A, Vector3 B)> _edges = [];
    public List<Vector3> Line { get; } = [];
    /// <summary> Where the tail grows from the body. </summary>
    public Vector3 Root { get; private set; }
    /// <summary> The middle of the hips. Places around the body are measured from here, so it has to be inside it whatever the tail looks like. </summary>
    public Vector3 Axis { get; private set; }
    public bool Real => _edges.Count > 0;

    /// <param name="hips"> The same character's hips, from <see cref="FromHips"/>. </param>
    /// <summary> Follow the tail model. Null if it isn't built the way tails usually are. </summary>
    public static Tail? FromModel(byte[] data, Reshape? reshape, Tail? hips = null)
    {
        var meshes = Load(data, reshape);
        // Every tail hangs from the same chain of bones, named in order.
        var sum = new SortedDictionary<string, (Vector3 At, float Weight)>(StringComparer.Ordinal);
        List<(Vector3 P, string Bone)> points = [];
        foreach (var m in meshes)
            foreach (var v in m.Tris.Distinct())
            {
                var p = m.Position(v);
                if (m.Weights(v).Where(w => w.Bone < m.Bones.Count).OrderByDescending(w => w.Weight).Select(w => m.Bones[w.Bone]).FirstOrDefault() is not { } bone)
                    continue;
                points.Add((p, bone));
                if (!bone.Contains("sippo"))
                    continue;
                var (at, weight) = sum.GetValueOrDefault(bone);
                sum[bone] = (at + p, weight + 1);
            }
        var chain = sum.Values.Where(s => s.Weight >= 3).Select(s => s.At / s.Weight).ToList();
        if (chain.Count < 2)
            return null;
        var way = Vector3.Normalize(chain[1] - chain[0]);
        // Tail mods can bring ears or other things along in the same file. Only the tail and what joins it to the body count.
        bool Belongs(Vector3 p, string bone) => bone.Contains("sippo") || Vector3.Distance(p, chain[0]) < 0.25f;
        points.RemoveAll(p => !Belongs(p.P, p.Bone));
        // The end that sits on the body.
        var ordered = points.OrderBy(p => Vector3.Dot(p.P - chain[0], way) + (p.Bone.Contains("sippo") ? 0 : -0.01f)).Take(Math.Max(6, points.Count / 40)).ToList();
        var root = ordered.Aggregate(Vector3.Zero, (s, p) => s + p.P) / ordered.Count;
        // Straight line through the root, in case the far end curls round and comes closer than it should.
        if (Vector3.Distance(root, chain[0]) > 0.4f)
            root = chain[0] - way * 0.05f;

        var t = new Tail();
        var first = Vector3.Distance(root, chain[0]) > 0.005f ? Vector3.Normalize(chain[0] - root) : way;
        t.Line.Add(root - first * Inside);
        t.Line.Add(root);
        t.Root = root;
        t.Axis = hips?.Axis ?? root + new Vector3(0, 0, 0.09f);
        t.Line.AddRange(chain);
        t.Trim();

        HashSet<((int, int, int), (int, int, int))> known = [];
        foreach (var m in meshes)
            for (var i = 0; i < m.Tris.Count; ++i)
            {
                Vector3 a = m.Position(m.Tris[i]), b = m.Position(m.Tris[i / 3 * 3 + (i + 1) % 3]);
                if (Vector3.Distance(a, root) > Near + 0.05f)
                    continue;
                var (x, y) = (Weld.Key(a), Weld.Key(b));
                if (x != y && known.Add(x.CompareTo(y) < 0 ? (x, y) : (y, x)))
                    t._edges.Add((a, b));
            }
        return t;
    }

    /// <summary> Straight back from the hips, for characters without a tail. </summary>
    public static Tail? FromHips(byte[] legs, Reshape? reshape)
    {
        List<Vector3> hips = [];
        foreach (var m in Load(legs, reshape))
            foreach (var v in m.Tris.Distinct())
                foreach (var (bone, w) in m.Weights(v))
                    if (bone < m.Bones.Count && m.Bones[bone] == "j_kosi" && w >= 0.5f)
                        hips.Add(m.Position(v));
        if (hips.Count < 3)
            return null;
        // Tails sit in the upper part of the hips.
        var start = new Vector3(0, hips.Select(h => h.Y).Order().ElementAt(hips.Count * 7 / 10), hips.Average(h => h.Z));
        var t = new Tail();
        t.Line.AddRange([start, start - Vector3.UnitZ * 0.4f]);
        t.Root = start with { Z = hips.Min(h => h.Z) };
        t.Axis = start;
        return t;
    }

    private static List<Mesh> Load(byte[] data, Reshape? reshape)
    {
        var meshes = Mdl.Read(data).Meshes;
        foreach (var m in meshes)
        {
            m.PromotePositions();
            reshape?.Apply(m);
        }
        return meshes;
    }

    private void Trim()
    {
        var left = Inside + Near;
        for (var i = 1; i < Line.Count; ++i)
        {
            var d = Vector3.Distance(Line[i - 1], Line[i]);
            if (d >= left)
            {
                Line[i] = Vector3.Lerp(Line[i - 1], Line[i], left / d);
                Line.RemoveRange(i + 1, Line.Count - i - 1);
                return;
            }
            left -= d;
        }
    }

    private readonly record struct Exit(Vector3 At, Vector3 Normal, float Along);

    /// <summary> Every place where the line leaves cloth, from the body outwards. </summary>
    private List<Exit> Exits(Bvh cloth)
    {
        List<Exit> r = [];
        var along = 0f;
        for (var i = 1; i < Line.Count; ++i)
        {
            Vector3 a = Line[i - 1], d = Line[i] - a;
            var len = d.Length();
            if (len < 1e-5f)
                continue;
            d /= len;
            var gone = 0f;
            for (var k = 0; k < 40 && gone < len && cloth.Cast(a + d * gone, d, len - gone, 1, 0.1f) is { } h; ++k)
            {
                gone += h.Distance;
                if (Vector3.Dot(h.Normal, d) > 0.1f)
                    r.Add(new Exit(h.Point, h.Normal, along + gone));
                gone += 1e-4f;
            }
            along += len;
        }
        return r;
    }

    /// <summary> Work out the holes this tail needs in some cloth. Layers that lie close together share one. </summary>
    public List<Hole> Holes(Bvh cloth, HoleStyle style)
    {
        var hits = _edges.Select(e => (cloth.Cast(e.A, Vector3.Normalize(e.B - e.A), Vector3.Distance(e.A, e.B)))).OfType<Bvh.Hit>().ToList();
        List<(Vector3 At, Vector3 Normal)> spots = [];
        var last = float.MinValue;
        foreach (var e in Exits(cloth))
        {
            // The outermost layer of a group decides where the hole sits.
            if (e.Along - last < 0.02f)
                spots[^1] = (e.At, e.Normal);
            else
                spots.Add((e.At, e.Normal));
            last = e.Along;
        }
        if (spots.Count == 0 && hits.Count >= 6)
        {
            // The middle of the tail misses the cloth, such as at a low waistband, but its side doesn't.
            var way = Vector3.Normalize(Line[^1] - Line[0]);
            var mid = hits.Aggregate(Vector3.Zero, (s, h) => s + h.Point) / hits.Count;
            var n = hits.Aggregate(Vector3.Zero, (s, h) => s + (Vector3.Dot(h.Normal, way) < 0 ? -h.Normal : h.Normal));
            if (n.LengthSquared() > 1e-6f && cloth.Nearest(mid) is { } on)
                spots.Add((on.Point, Vector3.Normalize(n)));
        }

        List<Hole> r = [];
        foreach (var (at, normal) in spots.Take(3))
        {
            var frame = Settle(cloth, Frame.On(at, normal), 0.02f);
            var size = new Vector2(style.Width, style.Height) / 200;
            Vector2? natural = null;
            if (style.FitTail && Real)
            {
                // Hairs that stick out far would make the hole much too large, so the outermost hits don't count.
                var flat = hits.Where(h => MathF.Abs(frame.Height(h.Point)) < 0.03f).Select(h => frame.In(h.Point)).Where(p => p.Length() < 0.09f).ToList();
                if (flat.Count >= 6)
                {
                    float Part(Func<Vector2, float> f, float part) => flat.Select(f).Order().ElementAt((int)MathF.Round((flat.Count - 1) * part));
                    Vector2 lo = new(Part(p => p.X, 0.06f), Part(p => p.Y, 0.06f)), hi = new(Part(p => p.X, 0.94f), Part(p => p.Y, 0.94f));
                    natural = Vector2.Max((hi - lo) / 2, new Vector2(0.006f));
                    size = natural.Value + new Vector2(style.Room / 1000);
                    var mid = (lo + hi) / 2;
                    // Most tails are in the middle. Don't let a stray tuft push the hole to one side.
                    frame = Settle(cloth, frame with { Center = frame.Out(mid) }, 0.02f);
                    if (MathF.Abs(frame.Center.X) < 0.006f && MathF.Abs(frame.Normal.X) < 0.25f)
                        frame = Settle(cloth, Frame.On(frame.Center with { X = 0 }, Vector3.Normalize(frame.Normal with { X = 0 })), 0.02f);
                }
                size *= Outline.Room(style.Shape);
            }
            size = Vector2.Clamp(size, new Vector2(0.003f), new Vector2(0.15f));
            var offset = new Vector2(Root.X - frame.Center.X, frame.Center.Y - Root.Y);
            frame = Walk(cloth, frame, new Vector2(style.OffsetRight, style.OffsetUp) / 100);
            frame = Settle(cloth, frame, MathF.Max(size.X, size.Y));
            var outline = new Outline(style.Shape, size, style.Rotate, style.Ragged);
            var sink = 0f;
            for (var i = 0; i < 24; ++i)
                if (Surface(cloth, frame, outline.Edge(outline.Length * i / 24, 0), 0.06f) is { } h)
                    sink = MathF.Max(sink, MathF.Abs(frame.Height(h.Point)));
            r.Add(new Hole(frame, outline, MathF.Max(0.025f, sink + 0.012f), Root, Axis, offset, natural));
        }
        return r;
    }

    /// <summary> Move along the cloth in small steps, so that it stays on it where the body curves away. </summary>
    public static Frame Walk(Bvh cloth, Frame f, Vector2 way)
    {
        var steps = (int)MathF.Ceiling(way.Length() / 0.02f);
        for (var i = 0; i < steps; ++i)
            f = Settle(cloth, f with { Center = f.Out(way / steps) }, 0.02f);
        return f;
    }

    /// <summary>
    /// A place on the clothes by its height and how far it is around the body, both measured from the root of the tail.
    /// Unlike following the cloth, this ends up at the height that was asked for, whatever the clothes look like.
    /// </summary>
    public static Frame? Around(Bvh cloth, Hole hole, float right, float up)
    {
        var axis = hole.Axis with { X = 0, Y = hole.Root.Y + up };
        var (s, c) = MathF.SinCos(right / hole.Around);
        var way = new Vector3(-s, 0, -c);
        // From the inside out, so that sleeves and other things further away don't count.
        Bvh.Hit? found = null;
        var gone = 0f;
        for (var i = 0; i < 24 && gone < 0.35f && cloth.Cast(axis + way * gone, way, 0.35f - gone, 1, 0.1f) is { } h; ++i)
        {
            if (found != null && h.Distance > 0.06f)
                break;
            gone += h.Distance + 1e-4f;
            if (Vector3.Dot(h.Normal, way) > 0.1f)
                found = h;
        }
        return found is { } f ? Settle(cloth, Frame.On(f.Point, f.Normal), 0.02f) : null;
    }

    /// <summary> Turn a frame to face the way the cloth around it does on the whole, and put it on the cloth. </summary>
    public static Frame Settle(Bvh cloth, Frame f, float radius)
    {
        for (var pass = 0; pass < 2; ++pass)
        {
            var n = Vector3.Zero;
            for (var i = 0; i < 12; ++i)
            {
                var (s, c) = MathF.SinCos(i * MathF.Tau / 12);
                if (Surface(cloth, f, new Vector2(c, s) * radius, 0.06f) is { } h)
                    n += h.Normal;
            }
            if (n.LengthSquared() > 1)
                f = Frame.On(f.Center, Vector3.Normalize(n));
        }
        return Surface(cloth, f, Vector2.Zero, 0.08f) is { } mid ? Frame.On(mid.Point, f.Normal) : f;
    }

    /// <summary> The outermost cloth at a point of the flat frame. </summary>
    public static Bvh.Hit? Surface(Bvh cloth, Frame f, Vector2 at, float depth)
        // Asks for the outside only. A sewn-in lining can lie in exactly the same place, facing the other way.
        => cloth.Cast(f.Out(at, depth), -f.Normal, 2 * depth, -1, 0.15f);
}
