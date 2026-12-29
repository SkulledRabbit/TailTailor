using System.Numerics;

namespace TailTailor.Core;

/// <summary> Triangle tree for nearest-point and ray queries. </summary>
public sealed class Bvh
{
    public readonly record struct Hit(Vector3 Point, Vector3 Normal, int Triangle, float Distance);

    private struct Node { public Vector3 Lo, Hi; public int Left, Right, First, Count; }

    private readonly Vector3[] _p;
    private readonly int[] _t, _order;
    private readonly Vector3[] _n;
    private readonly List<Node> _nodes = [];

    public int Count => _order.Length;
    public int[] Triangles => _t;
    public Vector3[] Points => _p;

    public Bvh(IReadOnlyList<Vector3> points, IReadOnlyList<int> tris)
    {
        _p = [..points];
        _t = [..tris];
        var n = _t.Length / 3;
        _order = Enumerable.Range(0, n).ToArray();
        _n = new Vector3[n];
        var c = new Vector3[n];
        for (var i = 0; i < n; ++i)
        {
            Vector3 a = _p[_t[3 * i]], b = _p[_t[3 * i + 1]], d = _p[_t[3 * i + 2]];
            var x = Vector3.Cross(b - a, d - a);
            _n[i] = x.LengthSquared() > 1e-24f ? Vector3.Normalize(x) : Vector3.Zero;
            c[i] = (a + b + d) / 3;
        }
        if (n > 0)
            Build(0, n, c);
    }

    private int Build(int first, int count, Vector3[] c)
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue), cl = lo, ch = hi;
        for (var i = first; i < first + count; ++i)
        {
            var t = _order[i];
            for (var k = 0; k < 3; ++k)
            {
                var p = _p[_t[3 * t + k]];
                (lo, hi) = (Vector3.Min(lo, p), Vector3.Max(hi, p));
            }
            (cl, ch) = (Vector3.Min(cl, c[t]), Vector3.Max(ch, c[t]));
        }
        var id = _nodes.Count;
        _nodes.Add(new Node { Lo = lo, Hi = hi, First = first, Count = count, Left = -1 });
        if (count <= 4)
            return id;
        var s = ch - cl;
        var axis = s.X > s.Y ? s.X > s.Z ? 0 : 2 : s.Y > s.Z ? 1 : 2;
        Array.Sort(_order, first, count, Comparer<int>.Create((x, y) => c[x][axis].CompareTo(c[y][axis])));
        var half = count / 2;
        var l = Build(first, half, c);
        var r = Build(first + half, count - half, c);
        _nodes[id] = _nodes[id] with { Left = l, Right = r };
        return id;
    }

    private static float BoxDistance(in Node n, Vector3 p)
        => Vector3.DistanceSquared(p, Vector3.Clamp(p, n.Lo, n.Hi));

    public Hit? Nearest(Vector3 p, float max = float.MaxValue)
    {
        if (_nodes.Count == 0)
            return null;
        var best = max < 1e18f ? max * max : float.MaxValue;
        Hit? ret = null;
        Span<int> stack = stackalloc int[128];
        var top = 0;
        stack[top++] = 0;
        while (top > 0)
        {
            var n = _nodes[stack[--top]];
            if (BoxDistance(n, p) > best)
                continue;
            if (n.Left < 0)
            {
                for (var i = n.First; i < n.First + n.Count; ++i)
                {
                    var t = _order[i];
                    var q = Closest(p, _p[_t[3 * t]], _p[_t[3 * t + 1]], _p[_t[3 * t + 2]]);
                    var d = Vector3.DistanceSquared(p, q);
                    if (d <= best && _n[t] != Vector3.Zero)
                    {
                        best = d;
                        ret = new Hit(q, _n[t], t, MathF.Sqrt(d));
                    }
                }
                continue;
            }
            float dl = BoxDistance(_nodes[n.Left], p), dr = BoxDistance(_nodes[n.Right], p);
            stack[top++] = dl < dr ? n.Right : n.Left;
            stack[top++] = dl < dr ? n.Left : n.Right;
        }
        return ret;
    }

    /// <param name="facing"> +1 to find only surfaces that face the way the ray goes, -1 for only those that face it, 0 for all. </param>
    public Hit? Cast(Vector3 o, Vector3 d, float max = 1e9f, int facing = 0, float least = 0.3f)
    {
        if (_nodes.Count == 0)
            return null;
        var inv = new Vector3(1 / d.X, 1 / d.Y, 1 / d.Z);
        Hit? ret = null;
        Span<int> stack = stackalloc int[128];
        var top = 0;
        stack[top++] = 0;
        while (top > 0)
        {
            var n = _nodes[stack[--top]];
            Vector3 a = (n.Lo - o) * inv, b = (n.Hi - o) * inv;
            Vector3 lo = Vector3.Min(a, b), hi = Vector3.Max(a, b);
            float near = MathF.Max(lo.X, MathF.Max(lo.Y, lo.Z)), far = MathF.Min(hi.X, MathF.Min(hi.Y, hi.Z));
            if (far < 0 || near > far || near > max)
                continue;
            if (n.Left >= 0)
            {
                stack[top++] = n.Left;
                stack[top++] = n.Right;
                continue;
            }
            for (var i = n.First; i < n.First + n.Count; ++i)
            {
                var t = _order[i];
                if (facing != 0 && Vector3.Dot(_n[t], d) * facing < least)
                    continue;
                Vector3 v = _p[_t[3 * t]], e1 = _p[_t[3 * t + 1]] - v, e2 = _p[_t[3 * t + 2]] - v, q = Vector3.Cross(d, e2);
                var det = Vector3.Dot(e1, q);
                if (MathF.Abs(det) < 1e-14f)
                    continue;
                var s = o - v;
                var u = Vector3.Dot(s, q) / det;
                if (u is < -1e-5f or > 1.00001f)
                    continue;
                var r = Vector3.Cross(s, e1);
                var w = Vector3.Dot(d, r) / det;
                if (w < -1e-5f || u + w > 1.00001f)
                    continue;
                var x = Vector3.Dot(e2, r) / det;
                if (x < 0 || x > max)
                    continue;
                max = x;
                ret = new Hit(o + d * x, _n[t], t, x);
            }
        }
        return ret;
    }

    private static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0)
            return a;
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3)
            return b;
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
            return a + ab * (d1 / (d1 - d3));
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6)
            return c;
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
            return a + ac * (d2 / (d2 - d6));
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
            return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        var den = 1 / (va + vb + vc);
        return a + ab * (vb * den) + ac * (vc * den);
    }
}

/// <summary> Hash grid for "how far is the closest of these points". </summary>
public sealed class PointGrid
{
    private readonly Dictionary<(int, int, int), List<int>> _cells = [];
    private readonly List<Vector3> _p;
    private readonly float _size;

    public PointGrid(IEnumerable<Vector3> points, float size)
    {
        _p = [..points];
        _size = size;
        for (var i = 0; i < _p.Count; ++i)
        {
            var k = Key(_p[i]);
            if (!_cells.TryGetValue(k, out var l))
                _cells[k] = l = [];
            l.Add(i);
        }
    }

    private (int, int, int) Key(Vector3 p) => ((int)MathF.Floor(p.X / _size), (int)MathF.Floor(p.Y / _size), (int)MathF.Floor(p.Z / _size));

    /// <summary> Exact up to the cell size, and never less than it beyond that. </summary>
    public float Distance(Vector3 p)
    {
        var (x, y, z) = Key(p);
        var best = float.MaxValue;
        for (var i = -1; i <= 1; ++i)
            for (var j = -1; j <= 1; ++j)
                for (var k = -1; k <= 1; ++k)
                    if (_cells.TryGetValue((x + i, y + j, z + k), out var l))
                        foreach (var q in l)
                            best = MathF.Min(best, Vector3.DistanceSquared(p, _p[q]));
        return best < float.MaxValue ? MathF.Sqrt(best) : float.MaxValue;
    }
}

public static class Noise
{
    private static float Grad(int x, int y, int z, float dx, float dy, float dz)
    {
        unchecked
        {
            var h = (uint)(x * 374761393 + y * 668265263 + z * 2147483647 ^ y * 1274126177);
            h = (h ^ h >> 13) * 1274126177;
            h ^= h >> 16;
            var g = (int)(h % 12);
            return g switch
            {
                0 => dx + dy, 1 => -dx + dy, 2 => dx - dy, 3 => -dx - dy, 4 => dx + dz, 5 => -dx + dz,
                6 => dx - dz, 7 => -dx - dz, 8 => dy + dz, 9 => -dy + dz, 10 => dy - dz, _ => -dy - dz,
            };
        }
    }

    private static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    public static float At(Vector3 p)
    {
        int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
        float fx = p.X - x, fy = p.Y - y, fz = p.Z - z, u = Fade(fx), v = Fade(fy), w = Fade(fz);
        float L(int j, int k) => float.Lerp(Grad(x, y + j, z + k, fx, fy - j, fz - k), Grad(x + 1, y + j, z + k, fx - 1, fy - j, fz - k), u);
        return float.Lerp(float.Lerp(L(0, 0), L(1, 0), v), float.Lerp(L(0, 1), L(1, 1), v), w);
    }
}

public static class Weld
{
    public static (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X * 1e5f), (int)MathF.Round(p.Y * 1e5f), (int)MathF.Round(p.Z * 1e5f));
}
