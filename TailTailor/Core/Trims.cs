using System.Numerics;

namespace TailTailor.Core;

/// <summary> Builds hems, rings, stitches and studs as real geometry that lies on the cloth and moves with it. </summary>
public sealed class Trims
{
    private readonly Hole _hole;
    private readonly HoleStyle _style;
    private readonly Bvh _cloth, _like;
    private readonly Mesh _source;
    private readonly float _sign;
    private readonly Func<int, Vector3, List<(string Bone, float Weight)>> _weights;
    private readonly int _sub;

    /// <param name="cloth"> The uncut clothes, visible parts only. </param>
    /// <param name="source"> The cloth mesh whose material and vertex layout the trims take over. </param>
    /// <param name="like"> The surface of that mesh alone, with its triangles in order. </param>
    /// <param name="sub"> The part of that mesh the trims belong to, so they show and hide together. </param>
    public Trims(Hole hole, HoleStyle style, Bvh cloth, Mesh source, Bvh like, int sub, float sign, Func<int, Vector3, List<(string, float)>> weights)
        => (_hole, _style, _cloth, _source, _like, _sub, _sign, _weights) = (hole, style, cloth, source, like, sub, sign, weights);

    private readonly record struct Spot(Vector3 At, Vector3 Normal, int Triangle);

    private Spot? On(Vector2 p)
        => Tail.Surface(_cloth, _hole.Frame, p, _hole.Depth + 0.01f) is { } h ? new Spot(h.Point, h.Normal, h.Triangle) : null;

    private sealed class Builder(Mesh mesh, Mesh scratch, Trims t, bool likeCloth)
    {
        private int _fixed = -1;

        public int Vertex(Vector3 p, Vector3 n, Vector3 along, Spot on)
        {
            int from;
            if (likeCloth || _fixed < 0)
            {
                // Colours and texture coordinates of the nearest cloth.
                var h = t._like.Nearest(on.At)!.Value;
                int a = t._source.Tris[3 * h.Triangle], b = t._source.Tris[3 * h.Triangle + 1], c = t._source.Tris[3 * h.Triangle + 2];
                Vector3 pa = t._source.Position(a), pb = t._source.Position(b), pc = t._source.Position(c);
                float wa = Vector3.Cross(pb - h.Point, pc - h.Point).Length(), wb = Vector3.Cross(pc - h.Point, pa - h.Point).Length(), wc = Vector3.Cross(pa - h.Point, pb - h.Point).Length();
                var ab = scratch.Lerp(a, b, wb / MathF.Max(wa + wb, 1e-14f));
                from = scratch.Lerp(ab, c, wc / MathF.Max(wa + wb + wc, 1e-14f));
                if (!likeCloth)
                    _fixed = from;
            }
            else
            {
                from = _fixed;
            }
            for (var s = 0; s < 3; ++s)
                if (mesh.Stride[s] > 0)
                    mesh.Data[s].AddRange(scratch.Data[s].GetRange(from * mesh.Stride[s], mesh.Stride[s]));
            var v = mesh.Count++;
            mesh.SetPosition(v, p);
            mesh.SetNormal(v, n);
            mesh.SetTangent(v, along);
            var weights = t._weights(on.Triangle, on.At);
            List<(int, float)> own = [];
            foreach (var (name, w) in weights)
            {
                var bone = mesh.Bones.IndexOf(name);
                if (bone < 0 && mesh.Bones.Count < 64)
                {
                    bone = mesh.Bones.Count;
                    mesh.Bones.Add(name);
                }
                if (bone >= 0)
                    own.Add((bone, w));
            }
            mesh.SetWeights(v, own);
            return v;
        }

        public void Triangle(int a, int b, int c)
        {
            var x = Vector3.Cross(mesh.Position(b) - mesh.Position(a), mesh.Position(c) - mesh.Position(a));
            if (x.LengthSquared() < 1e-18f)
                return;
            if (Vector3.Dot(x, mesh.Normal(a) + mesh.Normal(b) + mesh.Normal(c)) * t._sign < 0)
                (b, c) = (c, b);
            mesh.AddTri(a, b, c, 0);
        }

        /// <summary> A tube through some points. </summary>
        /// <param name="profile"> Its cross section, as distances across the path and away from the cloth, with the direction it faces. </param>
        public void Sweep(List<(Vector3 At, Vector3 Out, Vector3 Across, Spot On, float Scale)> path, (Vector2 P, Vector2 N)[] profile, bool closed)
        {
            var rings = path.Select((x, i) =>
            {
                Vector3 before = path[closed ? (i + path.Count - 1) % path.Count : Math.Max(0, i - 1)].At, after = path[closed ? (i + 1) % path.Count : Math.Min(path.Count - 1, i + 1)].At;
                var along = after - before;
                along = along.LengthSquared() > 1e-14f ? Vector3.Normalize(along) : Vector3.Cross(x.Out, x.Across);
                return profile.Select(q => Vertex(x.At + (x.Across * q.P.X + x.Out * q.P.Y) * x.Scale, Vector3.Normalize(x.Across * q.N.X + x.Out * q.N.Y), along, x.On)).ToArray();
            }).ToList();
            for (var i = 0; i < rings.Count - (closed ? 0 : 1); ++i)
                for (var k = 0; k < profile.Length; ++k)
                {
                    int[] a = rings[i], b = rings[(i + 1) % rings.Count];
                    var j = (k + 1) % profile.Length;
                    Triangle(a[k], a[j], b[k]);
                    Triangle(a[j], b[j], b[k]);
                }
            if (closed)
                return;
            foreach (var (x, dir, ring) in new[] { (path[0], path[0].At - path[1].At, rings[0]), (path[^1], path[^1].At - path[^2].At, rings[^1]) })
            {
                var n = Vector3.Normalize(dir);
                var mid = Vertex(x.At + (x.Across * profile.Average(q => q.P.X) + x.Out * profile.Average(q => q.P.Y)) * x.Scale, n, x.Across, x.On);
                for (var k = 0; k < ring.Length; ++k)
                    Triangle(ring[k], ring[(k + 1) % ring.Length], mid);
            }
        }

        /// <summary> Thin cloth with two sides and closed edges. </summary>
        public void Sheet(Vector3[,] p, Spot[] on, float thick)
        {
            int rows = p.GetLength(0), cols = p.GetLength(1);
            var sides = new int[2, rows, cols];
            for (var i = 0; i < rows; ++i)
                for (var j = 0; j < cols; ++j)
                {
                    var along = p[Math.Min(i + 1, rows - 1), j] - p[Math.Max(i - 1, 0), j];
                    var across = p[i, Math.Min(j + 1, cols - 1)] - p[i, Math.Max(j - 1, 0)];
                    var n = Vector3.Cross(along, across);
                    n = n.LengthSquared() > 1e-18f ? Vector3.Normalize(n) : on[i].Normal;
                    along = along.LengthSquared() > 1e-14f ? Vector3.Normalize(along) : Vector3.UnitY;
                    sides[0, i, j] = Vertex(p[i, j] + n * thick / 2, n, along, on[i]);
                    sides[1, i, j] = Vertex(p[i, j] - n * thick / 2, -n, along, on[i]);
                }
            for (var i = 0; i + 1 < rows; ++i)
                for (var j = 0; j + 1 < cols; ++j)
                    for (var k = 0; k < 2; ++k)
                    {
                        Triangle(sides[k, i, j], sides[k, i, j + 1], sides[k, i + 1, j]);
                        Triangle(sides[k, i, j + 1], sides[k, i + 1, j + 1], sides[k, i + 1, j]);
                    }
        }

        public void Dome(Vector3 at, Vector3 normal, float radius, Spot on)
        {
            var x = Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            var y = Vector3.Cross(normal, x);
            const int around = 10, up = 3;
            int[]? last = null;
            for (var u = 0; u < up; ++u)
            {
                var (sin, cos) = MathF.SinCos(u * MathF.PI / 2 / up);
                var ring = Enumerable.Range(0, around).Select(i =>
                {
                    var (s, c) = MathF.SinCos(i * MathF.Tau / around);
                    var side = x * c + y * s;
                    return Vertex(at + side * radius * cos + normal * radius * 0.6f * sin, Vector3.Normalize(side * cos * 0.6f + normal * MathF.Max(sin, 0.05f)), Vector3.Cross(normal, side), on);
                }).ToArray();
                for (var i = 0; last != null && i < around; ++i)
                {
                    var j = (i + 1) % around;
                    Triangle(last[i], last[j], ring[i]);
                    Triangle(last[j], ring[j], ring[i]);
                }
                last = ring;
            }
            var top = Vertex(at + normal * radius * 0.6f, normal, x, on);
            for (var i = 0; i < around; ++i)
                Triangle(last![i], last[(i + 1) % around], top);
        }
    }

    private Mesh Empty() => new()
    {
        Elems = [.._source.Elems], Stride = [.._source.Stride], StreamByte = _source.StreamByte, Material = _source.Material, Bones = [.._source.Bones],
        Subs = [new Sub { Attributes = [.._source.Subs[_sub].Attributes], BoneMap = [.._source.Subs[_sub].BoneMap] }],
    };

    private Mesh? Make(Look look, string? material, Action<Builder> build)
    {
        var like = look.LikeCloth || material == null;
        var mesh = Empty();
        if (!like)
            mesh.Material = material!;
        var scratch = _source.Clone();
        scratch.Limit = int.MaxValue;
        build(new Builder(mesh, scratch, this, like));
        return mesh.TriCount > 0 ? mesh : null;
    }

    private static (Vector2, Vector2)[] Oval(float halfWide, float halfHigh, float across, float up, int sides)
        => Enumerable.Range(0, sides).Select(i =>
        {
            var (s, c) = MathF.SinCos((i + 0.5f) * MathF.Tau / sides);
            return (new Vector2(across + c * halfWide, up + s * halfHigh), Vector2.Normalize(new Vector2(c / halfWide, s / halfHigh)));
        }).ToArray();

    /// <summary> A flat band with rounded sides. </summary>
    private static (Vector2, Vector2)[] Band(float from, float to, float high)
    {
        var r = MathF.Min(high * 0.5f, (to - from) * 0.4f);
        const float low = -0.0012f;
        return
        [
            (new Vector2(from, low), new Vector2(-1, 0)), (new Vector2(from, high - r), new Vector2(-0.95f, 0.3f)), (new Vector2(from + r, high), new Vector2(-0.3f, 0.95f)),
            (new Vector2((from + to) / 2, high * 1.08f), new Vector2(0, 1)),
            (new Vector2(to - r, high), new Vector2(0.3f, 0.95f)), (new Vector2(to, high - r), new Vector2(0.95f, 0.3f)), (new Vector2(to, low), new Vector2(1, 0)),
        ];
    }

    /// <summary> How far the edge trim rises above the cloth at some distance from the edge. </summary>
    private float Rise(float outwards)
        => _style.Edge switch
        {
            EdgeKind.Hem when outwards > -0.001f && outwards < _style.EdgeReach                      => _style.EdgeHeight / 1000 * 1.05f,
            EdgeKind.Piping or EdgeKind.Ring when MathF.Abs(outwards - _style.EdgeReach / 3) < _style.EdgeWidth / 2000 => (Sit + 1) * _style.EdgeHeight / 2000,
            _                                                                                         => 0,
        };

    // Rings and piping sit mostly on top of the cloth.
    private const float Sit = 0.35f;

    public Mesh? Edge(string? material)
    {
        if (_style.Edge is EdgeKind.None)
            return null;
        float wide = _style.EdgeWidth / 1000, high = _style.EdgeHeight / 1000;
        var profile = _style.Edge is EdgeKind.Hem ? Band(-0.0008f, wide, high)
            : Oval(wide / 2, high / 2, wide / 4, high / 2 * Sit, _style.Edge is EdgeKind.Ring ? 12 : 10);
        var o = _hole.Outline;
        var n = Math.Clamp((int)(o.Length / 0.002f), 48, 220);
        // Look a little beside the edge, where there is still cloth.
        var spots = Enumerable.Range(0, n).Select(i => (Flat: o.Edge(o.Length * i / n, 0), Beside: o.Edge(o.Length * i / n, 0.001f))).Select(p => (p.Flat, p.Beside, On: On(p.Flat))).ToArray();
        return Make(_style.EdgeLook, material, b =>
        {
            var whole = Enumerable.Range(0, n).All(i => spots[i].On != null && !Jump(i));
            var start = whole ? 0 : Enumerable.Range(0, n).FirstOrDefault(i => spots[i].On == null || Jump(i));
            List<(Vector3, Vector3, Vector3, Spot, float)> run = [];
            for (var k = 0; k < n; ++k)
            {
                var i = (start + k) % n;
                // Where cloth ends or drops to another layer, the trim ends too.
                if (!whole && (spots[i].On == null || Jump(i)))
                    Flush();
                if (spots[i].On is { } on)
                    run.Add(Point(i, on));
            }
            Flush();

            void Flush()
            {
                if (run.Count >= 3)
                    b.Sweep(run, profile, whole);
                run = [];
            }
        });

        bool Jump(int i) => spots[i].On is { } a && spots[(i + n - 1) % n].On is { } b && Vector3.Distance(a.At, b.At) > 0.004f + 2.5f * Vector2.Distance(spots[i].Flat, spots[(i + n - 1) % n].Flat);

        (Vector3, Vector3, Vector3, Spot, float) Point(int i, Spot on)
        {
            // Small folds in the cloth would twist the trim, so its direction is evened out along the edge.
            var up = Vector3.Zero;
            for (var k = -4; k <= 4; ++k)
                if (spots[(i + k + n) % n].On is { } x)
                    up += x.Normal * (5 - Math.Abs(k));
            up = Vector3.Normalize(up);
            var f = _hole.Frame;
            var flat = spots[i].Beside - spots[i].Flat;
            var across = f.Right * flat.X + f.Up * flat.Y;
            across -= up * Vector3.Dot(across, up);
            return (on.At, up, Vector3.Normalize(across), on, 1);
        }
    }

    public Mesh? Decor(string? material)
    {
        if (_style.Decor is DecorKind.None)
            return null;
        var r = _style.DecorThickness / 2000;
        return Make(_style.DecorLook, material, b =>
        {
            foreach (var (from, to) in _style.Layout(_hole.Outline))
            {
                if (_style.Decor is DecorKind.Studs)
                {
                    if (On(from) is { } on)
                        b.Dome(on.At + on.Normal * Rise(_hole.Outline.Distance(from)), on.Normal, _style.DecorSize / 2000, on);
                    continue;
                }
                // Thread comes up out of the cloth, lies on it and goes back in.
                (float T, float Up, float Scale)[] shape = [(0, -0.6f, 0.75f), (0.12f, 0.35f, 1), (0.5f, 0.75f, 1), (0.88f, 0.35f, 1), (1, -0.6f, 0.75f)];
                List<(Vector3 At, Vector3 Out, Vector3 Across, Spot On, float Scale)> path = [];
                foreach (var (t, up, scale) in shape)
                {
                    var p = Vector2.Lerp(from, to, t);
                    if (On(p) is not { } on)
                        break;
                    path.Add((on.At + on.Normal * (Rise(_hole.Outline.Distance(p)) + up * r), on.Normal, Vector3.Zero, on, scale));
                }
                if (path.Count < shape.Length || Vector3.Distance(path[0].At, path[^1].At) > 0.004f + 2 * Vector2.Distance(from, to))
                    continue;
                var way = Vector3.Normalize(path[^1].At - path[0].At);
                path = path.Select(x => x with { Across = Vector3.Normalize(Vector3.Cross(way, x.Out)) }).ToList();
                b.Sweep(path, Oval(r, r, 0, 0, 6), false);
            }
        });
    }

    /// <summary> A ribbon tied into a bow, lying on the cloth. </summary>
    /// <param name="beside"> The other piece of clothing, which the bow may lie on in part. </param>
    public Mesh? Bow(string? material, Bvh? beside)
    {
        if (_style.Ribbon is BowKind.None)
            return null;
        var f = _hole.Frame;
        var (at, right, up) = _style.BowPlace(_hole.Outline);
        if (_style.BowFree)
        {
            var way = _hole.BowAt(_style);
            f = Tail.Around(_cloth, _hole, way.X, way.Y) ?? Frame.On(_hole.Root + new Vector3(-way.X, way.Y, 0), -Vector3.UnitZ);
            at = Vector2.Zero;
        }
        Spot? Near(Vector2 p) => Tail.Surface(_cloth, f, p, MathF.Max(_hole.Depth + 0.01f, 0.05f)) is { } h ? new Spot(h.Point, h.Normal, h.Triangle) : null;
        // Above a low waistband there may be no cloth to tie it to. One that was put there by hand goes to the closest cloth.
        if ((Near(at) ?? (_style.BowFree && _cloth.Nearest(f.Center, 0.15f) is { } close ? new Spot(close.Point, Vector3.Dot(close.Normal, f.Normal) < 0 ? -close.Normal : close.Normal, close.Triangle) : null)) is not { } anchor)
            return null;
        // It leans the way the cloth does on the whole, not the way of the one fold beneath the knot.
        var n = anchor.Normal;
        for (var i = 0; i < 16; ++i)
        {
            var (s, c) = MathF.SinCos(i * MathF.Tau / 8);
            if (Near(at + new Vector2(s, c) * _style.BowSize / 200 * (i < 8 ? 0.25f : 0.5f)) is { } on)
                n += on.Normal;
        }
        n = Vector3.Normalize(n);
        Vector3 u = f.Right * up.X + f.Up * up.Y;
        u = Vector3.Normalize(u - n * Vector3.Dot(u, n));
        var r = f.Right * right.X + f.Up * right.Y;
        r -= u * Vector3.Dot(r, u);
        r = Vector3.Normalize(r - n * Vector3.Dot(r, n));

        // How far the cloth rises above or falls away from the flat plane of the bow.
        float? Height(Vector2 p)
        {
            var o = anchor.At + r * p.X + u * p.Y;
            // A long bow can reach from a jacket down onto a skirt, and has to stay on top of both.
            float? found = null;
            foreach (var c in beside == null ? [_cloth] : new[] { _cloth, beside })
                if (c.Cast(o + n * 0.06f, -n, 0.2f, -1, 0.1f) is { } h)
                    found = MathF.Max(found ?? float.MinValue, Vector3.Dot(h.Point - o, n));
            return found;
        }

        static float[] Even(float?[] h, int middle, int rounds)
        {
            // Where cloth ends, go on at the height it had.
            var r = new float[h.Length];
            for (var i = middle; i < h.Length; ++i)
                r[i] = h[i] ?? (i > middle ? r[i - 1] : 0);
            for (var i = middle - 1; i >= 0; --i)
                r[i] = h[i] ?? r[i + 1];
            for (var k = 0; k < rounds; ++k)
            {
                var from = (float[])r.Clone();
                for (var i = 0; i < r.Length; ++i)
                    // Smoother, but never back down into the cloth.
                    r[i] = MathF.Max(from[i], (from[Math.Max(i - 1, 0)] + 2 * from[i] + from[Math.Min(i + 1, r.Length - 1)]) / 4);
            }
            return r;
        }

        var sheets = Bows.Make(_style);
        var half = _style.BowSize / 200;
        var lift = 0.0025f + (_style.Edge is EdgeKind.None || Vector3.Distance(anchor.At, _hole.Frame.Center) > _hole.Outline.Reach + half + _style.BowTails / 100 ? 0 : _style.EdgeHeight / 1000 * 0.8f);
        // Loops are stiff. They only go up over what's in the way, and bend back a little where the body curves away.
        const int steps = 32;
        var rise = Even(Enumerable.Range(0, steps + 1).Select(i =>
        {
            var x = (2f * i / steps - 1) * half * 1.05f;
            float? most = null;
            foreach (var y in new[] { -0.45f, -0.2f, 0, 0.25f, 0.5f })
                if (Height(new Vector2(x, y * half * MathF.Min(1, MathF.Abs(x) / half * 1.5f))) is { } h)
                    most = MathF.Max(most ?? float.MinValue, h > 0 ? h : h * 0.35f);
            return most;
        }).ToArray(), steps / 2, 6);
        float Rise(float x)
        {
            var i = Math.Clamp((x / (half * 1.05f) + 1) / 2 * steps, 0, steps - 0.001f);
            return float.Lerp(rise[(int)i], rise[(int)i + 1], i - (int)i);
        }

        return Make(_style.BowLook, material, b =>
        {
            foreach (var sheet in sheets)
            {
                var p = sheet.Points;
                int rows = p.GetLength(0), cols = p.GetLength(1);
                var at3 = new Vector3[rows, cols];
                var spots = new Spot[rows];
                var drape = sheet.Hangs
                    ? Even(Enumerable.Range(0, rows).Select(i =>
                    {
                        float? most = null;
                        for (var j = 0; j < cols; j += Math.Max(1, cols / 4))
                            if (Height(new Vector2(p[i, j].X, p[i, j].Y)) is { } h)
                                most = MathF.Max(most ?? float.MinValue, h);
                        return most;
                    }).ToArray(), 0, 4)
                    : null;
                for (var i = 0; i < rows; ++i)
                {
                    for (var j = 0; j < cols; ++j)
                        at3[i, j] = anchor.At + r * p[i, j].X + u * p[i, j].Y + n * (p[i, j].Z + lift + (drape?[i] ?? Rise(p[i, j].X)));
                    // Loose ends move with the cloth they lie on. The rest is one stiff thing that moves with the knot.
                    spots[i] = sheet.Hangs && i > rows / 6 && _cloth.Nearest(at3[i, cols / 2], 0.03f) is { } h2 ? new Spot(h2.Point, h2.Normal, h2.Triangle) : anchor;
                }
                b.Sheet(at3, spots, Math.Clamp(half * 0.012f, 0.0003f, 0.001f));
            }
        });
    }
}
