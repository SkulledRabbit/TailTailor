using System.Numerics;
using Dalamud.Bindings.ImGui;
using TailTailor.Core;

namespace TailTailor;

/// <summary> Draws a hole with everything around it, flat and from behind. </summary>
public sealed class Picture
{
    private static readonly Vector3 Cloth = new(0.33f, 0.38f, 0.52f), Skin = new(0.87f, 0.68f, 0.57f);
    /// <summary> Half the size of the tail where it was measured last, and how far right of and above its root the hole is. </summary>
    public Vector2? Tail;
    public Vector2 Offset;

    /// <summary> Where the middle of the hole is, in metres from the root of the tail. </summary>
    public Vector2 HoleAt(HoleStyle s) => Offset + new Vector2(s.OffsetRight, s.OffsetUp) / 100;

    /// <summary> Where a bow with a place of its own starts: the top edge of the hole before it's moved. From the root of the tail. </summary>
    public Vector2 BowStart(HoleStyle s) => Offset + new Vector2(0, Shape(s).Top);

    private readonly record struct Quad(Vector2 A, Vector2 B, Vector2 C, Vector2 D, float Light, float Depth);

    // Making outlines and bows takes a moment, and a window is drawn many times a second.
    private readonly Dictionary<(HoleShape, Vector2, float, float), Outline> _outlines = [];
    private readonly Dictionary<(BowKind, float, float, float, float, float), List<Quad>> _bows = [];

    private static uint C(Vector3 c, float a = 1) => ImGui.GetColorU32(new Vector4(Vector3.Clamp(c, Vector3.Zero, Vector3.One), a));

    public Outline Shape(HoleStyle s)
    {
        // The real size depends on the tail and the clothes. Until that is known, assume a common one.
        var half = s.FitTail && s.Place is Place.Tail ? ((Tail ?? new Vector2(0.022f)) + new Vector2(s.Room / 1000)) * Outline.Room(s.Shape) : new Vector2(s.Width, s.Height) / 200;
        half = Vector2.Max(half, new Vector2(0.003f));
        var key = (s.Shape, half, s.Rotate, s.Ragged);
        if (_outlines.TryGetValue(key, out var o))
            return o;
        if (_outlines.Count > 40)
            _outlines.Clear();
        return _outlines[key] = new Outline(s.Shape, half, s.Rotate, s.Ragged);
    }

    private List<Quad> Bow(HoleStyle s, float fine)
    {
        var key = (s.Ribbon, s.BowSize, s.BowFullness, s.BowTails, s.BowSpread, fine);
        if (_bows.TryGetValue(key, out var r))
            return r;
        if (_bows.Count > 40)
            _bows.Clear();
        r = [];
        var light = Vector3.Normalize(new Vector3(-0.45f, 0.65f, 0.9f));
        foreach (var sheet in Bows.Make(s, fine))
        {
            var p = sheet.Points;
            for (var i = 0; i + 1 < p.GetLength(0); ++i)
                for (var j = 0; j + 1 < p.GetLength(1); ++j)
                {
                    Vector3 a = p[i, j], b = p[i, j + 1], c = p[i + 1, j + 1], d = p[i + 1, j], n = Vector3.Cross(c - a, d - b);
                    if (n.LengthSquared() < 1e-20f)
                        continue;
                    n = Vector3.Normalize(n.Z < 0 ? -n : n);
                    var l = MathF.Max(0, Vector3.Dot(n, light));
                    r.Add(new Quad(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), new Vector2(c.X, c.Y), new Vector2(d.X, d.Y), 0.38f + 0.72f * l + 0.25f * MathF.Pow(l, 14), a.Z + b.Z + c.Z + d.Z - (sheet.Hangs ? 1 : 0)));
                }
        }
        r.Sort((x, y) => x.Depth.CompareTo(y.Depth));
        return _bows[key] = r;
    }

    /// <summary> You from behind, with the hole where it would be. </summary>
    /// <param name="focus"> What stays in the middle of a close-up, in metres. </param>
    public void Big(ImDrawListPtr draw, HoleStyle s, Vector2 at, Vector2 size, float scale, bool close, Vector2 focus)
    {
        draw.AddRectFilled(at, at + size, C(new Vector3(0.115f, 0.11f, 0.14f)));
        var center = at + size / 2;
        var hole = HoleAt(s);
        hole.Y = -hole.Y;
        // Close up, the hole or bow stays in the middle and the body moves instead.
        var body = close ? center - new Vector2(focus.X, -focus.Y) * scale : center;
        Hips(draw, body, scale);
        // Where the tail grows from.
        if (s.OffsetRight != 0 || s.OffsetUp != 0 || s.BowFree)
        {
            draw.AddLine(new Vector2(body.X, at.Y), new Vector2(body.X, at.Y + size.Y), C(Vector3.One, 0.13f));
            draw.AddLine(new Vector2(at.X, body.Y), new Vector2(at.X + size.X, body.Y), C(Vector3.One, 0.13f));
        }
        Draw(draw, s, body + hole * scale, scale, Cloth, 1, body);
    }

    private static void Hips(ImDrawListPtr draw, Vector2 mid, float scale)
    {
        // Half the width of the body at a height, in metres from the tail.
        static float Half(float y) => 0.132f + 0.043f * MathF.Exp(-Sq((y + 0.085f) / 0.085f)) + 0.02f * MathF.Max(0, y - 0.05f) / 0.1f;
        const int cols = 16;
        const float top = 0.40f, bottom = -0.45f;
        // Fine enough that the sides don't look like stairs, but not finer than there are pixels.
        var rows = Math.Clamp((int)((top - bottom) * scale), 60, 400);
        var flags = draw.Flags;
        draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
        for (var i = 0; i < rows; ++i)
        {
            float y0 = float.Lerp(top, bottom, i / (float)rows), y1 = float.Lerp(top, bottom, (i + 1f) / rows);
            for (var j = 0; j < cols; ++j)
            {
                float a = 2f * j / cols - 1, b = 2f * (j + 1) / cols - 1;
                draw.AddRectFilledMultiColor(P(a, y0), P(b, y1), Shade(a, y0), Shade(b, y0), Shade(b, y1), Shade(a, y1));
            }
            Vector2 P(float x, float y) => mid + new Vector2(x * Half((y0 + y1) / 2), -y) * scale;
        }
        draw.Flags = flags;

        static float Sq(float x) => x * x;
        static uint Shade(float x, float y)
        {
            var light = 1 - 0.55f * MathF.Pow(MathF.Abs(x), 2.6f) - 0.07f * x;
            // A soft hint of the body, so that up and down can be told apart.
            light += 0.13f * MathF.Exp(-Sq((MathF.Abs(x) - 0.42f) / 0.3f) - Sq((y + 0.075f) / 0.05f));
            light -= 0.17f * MathF.Exp(-Sq(x / 0.07f) - Sq((y + 0.12f) / 0.06f));
            light -= 0.10f * MathF.Exp(-Sq((MathF.Abs(x) - 0.4f) / 0.3f) - Sq((y + 0.155f) / 0.022f));
            return C(Cloth * light);
        }
    }

    /// <summary> A small picture that fills a round space. </summary>
    public void Tile(ImDrawListPtr draw, HoleStyle s, Vector2 mid, float radius, bool bow)
    {
        if (bow)
        {
            if (s.Ribbon is BowKind.None)
            {
                draw.AddCircle(mid, radius * 0.5f, C(new Vector3(0.5f, 0.49f, 0.55f)), 0, 2);
                draw.AddLine(mid + new Vector2(-0.35f, 0.35f) * radius, mid + new Vector2(0.35f, -0.35f) * radius, C(new Vector3(0.5f, 0.49f, 0.55f)), 2);
                return;
            }
            // Only the bow, at its usual proportions.
            (s.BowFullness, s.BowAround, s.BowTurn) = (1, 0, 0);
            var small = s.Ribbon is BowKind.Small;
            Ribbon(draw, s, mid - new Vector2(0, radius * (small ? 0.12f : 0.3f)), Vector2.UnitX, Vector2.UnitY, radius / (s.BowSize / 200) * (small ? 0.8f : 1.05f), Cloth, 0.45f);
            return;
        }
        (s.FitTail, s.Width, s.Height, s.OffsetUp, s.OffsetRight, s.Ribbon) = (false, 5, s.Shape is HoleShape.Slit ? 7 : 5, 0, 0, BowKind.None);
        if (s.Shape is HoleShape.Slit)
            s.Width = 3.4f;
        // Details have to stay large enough to see.
        (s.EdgeWidth, s.DecorSize, s.DecorGap, s.DecorThickness, s.DecorDistance) = (MathF.Max(s.EdgeWidth, 6), 8, 6, 2, 6);
        Draw(draw, s, mid, radius / 0.037f, Cloth, 0.5f, mid);
    }

    private void Draw(ImDrawListPtr draw, HoleStyle s, Vector2 mid, float scale, Vector3 cloth, float fine, Vector2 start)
    {
        var o = Shape(s);
        Vector2 P(Vector2 p) => mid + new Vector2(p.X, -p.Y) * scale;
        var n = Math.Max(48, (int)(160 * fine));
        void Loop(float outwards, uint color, float thick)
        {
            draw.PathClear();
            for (var i = 0; i < n; ++i)
                draw.PathLineTo(P(o.Edge(o.Length * i / n, outwards)));
            draw.PathStroke(color, ImDrawFlags.Closed, thick);
        }

        // Filled in strips, because the shapes aren't all convex.
        var points = o.Points;
        var skin = C(Skin);
        Span<float> xs = stackalloc float[32];
        float up = points.Max(p => p.Y) * scale, down = points.Min(p => p.Y) * scale;
        for (var y = MathF.Floor(-up); y < -down; ++y)
        {
            var v = -(y + 0.5f) / scale;
            var count = 0;
            for (var i = 0; i < points.Count; ++i)
            {
                Vector2 a = points[i], b = points[(i + 1) % points.Count];
                if (a.Y > v != b.Y > v && count < xs.Length)
                    xs[count++] = a.X + (v - a.Y) / (b.Y - a.Y) * (b.X - a.X);
            }
            xs[..count].Sort();
            for (var i = 0; i + 1 < count; i += 2)
                draw.AddRectFilled(mid + new Vector2(xs[i] * scale, y), mid + new Vector2(xs[i + 1] * scale, y + 1), skin);
        }

        if (s.Edge is EdgeKind.None)
        {
            Loop(0, C(cloth * 0.55f), 1.5f);
        }
        else
        {
            var c = s.EdgeLook.LikeCloth ? cloth * 1.3f : s.EdgeLook.Color;
            var center = s.Edge is EdgeKind.Hem ? s.EdgeWidth / 2000 : s.EdgeWidth / 4000;
            var wide = s.EdgeWidth / 1000 * scale;
            Loop(center, C(c * 0.45f), wide + 2);
            Loop(center, C(c), wide);
            // Round things catch the light in their middle.
            if (s.Edge is not EdgeKind.Hem)
                Loop(center, C(Vector3.Lerp(c, Vector3.One, 0.45f)), wide * 0.3f);
        }

        var thread = s.DecorLook.LikeCloth ? cloth * 1.7f : s.DecorLook.Color;
        foreach (var (from, to) in s.Layout(o))
            if (s.Decor is DecorKind.Studs)
            {
                var r = MathF.Max(1, s.DecorSize / 2000 * scale);
                draw.AddCircleFilled(P(from), r + 0.7f, C(thread * 0.45f));
                draw.AddCircleFilled(P(from), r, C(thread));
            }
            else
            {
                draw.AddLine(P(from), P(to), C(thread), MathF.Max(1, s.DecorThickness / 1000 * scale));
            }

        if (s.Ribbon is BowKind.None)
            return;
        var (at, right, upwards) = s.BowPlace(o);
        Ribbon(draw, s, s.BowFree ? start + (BowStart(s) + new Vector2(s.BowRight, s.BowUp) / 100) * new Vector2(1, -1) * scale : P(at), right, upwards, scale, cloth, fine);
    }

    private void Ribbon(ImDrawListPtr draw, HoleStyle s, Vector2 at, Vector2 right, Vector2 up, float scale, Vector3 cloth, float fine)
    {
        var c = s.BowLook.LikeCloth ? cloth * 1.2f : s.BowLook.Color;
        Vector2 P(Vector2 p)
        {
            var q = right * p.X + up * p.Y;
            return at + new Vector2(q.X, -q.Y) * scale;
        }
        // Smoothed edges would leave a gap between neighbours.
        var flags = draw.Flags;
        draw.Flags &= ~ImDrawListFlags.AntiAliasedFill;
        foreach (var q in Bow(s, fine < 1 ? fine : 1.6f))
            draw.AddQuadFilled(P(q.A), P(q.B), P(q.C), P(q.D), C(c * q.Light));
        draw.Flags = flags;
    }
}
