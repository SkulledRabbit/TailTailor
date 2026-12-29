using System.Numerics;

namespace TailTailor.Core;

public enum HoleShape { Oval, Square, Teardrop, Slit, Heart }

/// <summary> The outline of a hole, seen from behind, with x to the right and y up. Runs counterclockwise. </summary>
public sealed class Outline
{
    private readonly Vector2[] _p, _n;
    private readonly float[] _at;
    public float Length { get; }
    public float Reach { get; }
    /// <summary> How far the outline goes up from its middle. </summary>
    public float Top => _p.Max(p => p.Y);
    public IReadOnlyList<Vector2> Points => _p;

    /// <summary> How much larger a shape has to be so that an oval of the given size fits in it. </summary>
    public static Vector2 Room(HoleShape s)
        => s switch { HoleShape.Teardrop => new Vector2(1.25f), HoleShape.Slit => new Vector2(1.05f, 1.9f), HoleShape.Heart => new Vector2(1.35f), _ => Vector2.One };

    /// <param name="half"> Half the width and height. </param>
    /// <param name="ragged"> From 0, a clean cut, to 1. </param>
    public Outline(HoleShape shape, Vector2 half, float degrees, float ragged)
    {
        const int n = 720;
        var raw = Enumerable.Range(0, n).Select(i => At(shape, i * MathF.Tau / n)).ToArray();
        Vector2 lo = raw.Aggregate(Vector2.Min), hi = raw.Aggregate(Vector2.Max);
        var (sin, cos) = MathF.SinCos(degrees * MathF.PI / 180);
        for (var i = 0; i < n; ++i)
        {
            var p = ((raw[i] - lo) / (hi - lo) * 2 - Vector2.One) * half;
            raw[i] = new Vector2(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos);
        }
        if (Enumerable.Range(0, n).Sum(i => Cross(raw[i], raw[(i + 1) % n])) < 0)
            Array.Reverse(raw);

        raw = Even(raw, 200);
        if (ragged > 0)
        {
            var normals = Normals(raw);
            var size = MathF.Min(half.X, half.Y);
            raw = raw.Select((p, i) =>
            {
                var q = new Vector3(p, 0.37f) / 0.009f + new Vector3(11.3f, 5.7f, 2.9f);
                return p + normals[i] * Math.Clamp(Noise.At(q) + 0.5f * Noise.At(q * 2.6f), -1, 1) * ragged * MathF.Min(size * 0.35f, 0.01f);
            }).ToArray();
        }
        var done = new Outline(raw);
        (_p, _n, _at, Length, Reach) = (done._p, done._n, done._at, done.Length, done.Reach);
    }

    private Outline(Vector2[] p)
    {
        _p = p;
        _n = Normals(p);
        _at = new float[p.Length + 1];
        for (var i = 0; i < p.Length; ++i)
            _at[i + 1] = _at[i] + Vector2.Distance(p[i], p[(i + 1) % p.Length]);
        Length = _at[^1];
        Reach = p.Max(x => x.Length());
    }

    /// <summary> The same outline, larger all round. </summary>
    public Outline Grown(float by) => new(_p.Select((p, i) => p + _n[i] * by).ToArray());

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static Vector2 At(HoleShape shape, float t)
    {
        var (s, c) = MathF.SinCos(t);
        return shape switch
        {
            HoleShape.Square   => new Vector2(MathF.CopySign(MathF.Pow(MathF.Abs(c), 0.45f), c), MathF.CopySign(MathF.Pow(MathF.Abs(s), 0.45f), s)),
            HoleShape.Teardrop => new Vector2(s * MathF.Pow(MathF.Sin(t / 2), 1.4f), c),
            HoleShape.Slit     => t < MathF.PI ? new Vector2(1 - Sq(t / MathF.PI * 2 - 1), t / MathF.PI * 2 - 1) : new Vector2(Sq((t / MathF.PI - 1) * 2 - 1) - 1, 1 - (t / MathF.PI - 1) * 2),
            HoleShape.Heart    => new Vector2(16 * s * s * s, 13 * c - 5 * MathF.Cos(2 * t) - 2 * MathF.Cos(3 * t) - MathF.Cos(4 * t)),
            _                  => new Vector2(c, s),
        };
    }

    private static float Sq(float x) => x * x;

    private static Vector2[] Even(Vector2[] p, int count)
    {
        var at = new float[p.Length + 1];
        for (var i = 0; i < p.Length; ++i)
            at[i + 1] = at[i] + Vector2.Distance(p[i], p[(i + 1) % p.Length]);
        var r = new Vector2[count];
        for (int i = 0, k = 0; i < count; ++i)
        {
            var want = at[^1] * i / count;
            while (k < p.Length - 1 && at[k + 1] <= want)
                ++k;
            r[i] = Vector2.Lerp(p[k], p[(k + 1) % p.Length], (want - at[k]) / MathF.Max(at[k + 1] - at[k], 1e-9f));
        }
        return r;
    }

    /// <summary> Outward directions. </summary>
    private static Vector2[] Normals(Vector2[] p)
        => Enumerable.Range(0, p.Length).Select(i =>
        {
            var d = p[(i + 1) % p.Length] - p[(i + p.Length - 1) % p.Length];
            return d.LengthSquared() > 1e-14f ? Vector2.Normalize(new Vector2(d.Y, -d.X)) : Vector2.UnitY;
        }).ToArray();

    /// <summary> A point some way along the edge, moved outwards. </summary>
    public Vector2 Edge(float along, float outwards)
    {
        along = (along % Length + Length) % Length;
        var i = Array.BinarySearch(_at, along);
        i = Math.Clamp(i < 0 ? ~i - 1 : i, 0, _p.Length - 1);
        var t = (along - _at[i]) / MathF.Max(_at[i + 1] - _at[i], 1e-9f);
        var j = (i + 1) % _p.Length;
        var n = Vector2.Lerp(_n[i], _n[j], t);
        return Vector2.Lerp(_p[i], _p[j], t) + (n.LengthSquared() > 1e-8f ? Vector2.Normalize(n) : _n[i]) * outwards;
    }

    /// <summary> Distance to the edge, negative inside. </summary>
    public float Distance(Vector2 q)
    {
        var best = float.MaxValue;
        var inside = false;
        for (int i = 0, j = _p.Length - 1; i < _p.Length; j = i++)
        {
            Vector2 a = _p[j], b = _p[i], e = b - a, w = q - a;
            best = MathF.Min(best, (w - e * Math.Clamp(Vector2.Dot(w, e) / MathF.Max(e.LengthSquared(), 1e-14f), 0, 1)).LengthSquared());
            if (b.Y > q.Y != a.Y > q.Y && q.X < (a.X - b.X) * (q.Y - b.Y) / (a.Y - b.Y) + b.X)
                inside = !inside;
        }
        return inside ? -MathF.Sqrt(best) : MathF.Sqrt(best);
    }
}

/// <summary> Where a hole is: a flat frame resting on the cloth, facing away from the body. </summary>
public sealed record Frame(Vector3 Center, Vector3 Normal, Vector3 Right, Vector3 Up)
{
    public static Frame On(Vector3 center, Vector3 normal)
    {
        var up = Vector3.UnitY - normal * normal.Y;
        up = up.LengthSquared() > 1e-4f ? Vector3.Normalize(up) : Vector3.UnitZ;
        return new Frame(center, normal, Vector3.Cross(up, normal), up);
    }

    public Vector3 Out(Vector2 p, float height = 0) => Center + Right * p.X + Up * p.Y + Normal * height;
    public Vector2 In(Vector3 p) => new(Vector3.Dot(p - Center, Right), Vector3.Dot(p - Center, Up));
    public float Height(Vector3 p) => Vector3.Dot(p - Center, Normal);
}

/// <param name="Root"> Where the tail grows from the body. A bow with a place of its own is measured from here, the same way for all clothes. </param>
/// <param name="Axis"> A point in the middle of the hips, which tells the way around the body. </param>
/// <param name="Offset"> How far right of and above the root the hole is without being moved. </param>
/// <param name="Natural"> Half the width and height of the tail here, if it was measured. </param>
public sealed record Hole(Frame Frame, Outline Outline, float Depth, Vector3 Root, Vector3 Axis, Vector2 Offset, Vector2? Natural)
{
    /// <summary> How far from the middle of the body its back is, to turn a distance along the cloth into an angle. </summary>
    public float Around => MathF.Max(0.09f, Axis.Z - Root.Z + 0.02f);

    /// <summary>
    /// Where a bow with a place of its own starts, from the root of the tail: at the top edge of the hole. Goes by where the hole
    /// is without being moved, so that moving the hole leaves the bow alone.
    /// </summary>
    public Vector2 BowStart => Offset + new Vector2(0, Outline.Top);

    /// <summary> The place of such a bow, from the root of the tail in metres. </summary>
    public Vector2 BowAt(HoleStyle s) => BowStart + new Vector2(s.BowRight, s.BowUp) / 100;
}

/// <summary> Signed distance to a hole. Negative means cut away. </summary>
public sealed class HoleField(Hole hole)
{
    public readonly float Target = Math.Clamp(hole.Outline.Reach * 0.09f, 0.0015f, 0.0035f);
    private readonly float _far = MathF.Sqrt(hole.Outline.Reach * hole.Outline.Reach + hole.Depth * hole.Depth);

    public float At(Vector3 p)
    {
        var far = Vector3.Distance(p, hole.Frame.Center) - _far;
        return far > 0 ? far + Target : MathF.Max(hole.Outline.Distance(hole.Frame.In(p)), MathF.Abs(hole.Frame.Height(p)) - hole.Depth);
    }
}
