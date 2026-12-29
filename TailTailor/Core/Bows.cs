using System.Numerics;

namespace TailTailor.Core;

public enum BowKind { None, Small, Big }

/// <summary>
/// The shape of a tied ribbon on its own, before it's laid on any cloth: x to the right, y up, z away from the body,
/// with the knot in the middle. Used for the real thing and for the preview.
/// </summary>
public static class Bows
{
    /// <summary> A piece of ribbon as a grid of points, along its length and across its width. </summary>
    /// <param name="Hangs"> Loose ends lie on the cloth. Loops and knot keep their own shape. </param>
    public sealed record Sheet(Vector3[,] Points, bool Hangs);

    private static float Smooth(float x) => (x = Math.Clamp(x, 0, 1)) * x * (3 - 2 * x);

    /// <summary> Half the height of the knot, in metres. </summary>
    public static float Knot(HoleStyle s) => s.BowSize / 200 * (s.Ribbon is BowKind.Big ? 0.16f : 0.17f) * MathF.Sqrt(s.BowFullness);

    /// <param name="fine"> 1 for the model, less for small pictures. </param>
    public static List<Sheet> Make(HoleStyle s, float fine = 1)
    {
        List<Sheet> r = [];
        if (s.Ribbon is BowKind.None)
            return r;
        float half = s.BowSize / 200, full = s.BowFullness, ends = s.BowTails / 100;
        int along = Math.Max(10, (int)(32 * fine)), across = Math.Max(4, (int)(12 * fine));
        if (s.Ribbon is BowKind.Small)
        {
            // One ribbon tied once.
            var deep = half * 0.2f;
            foreach (var side in new[] { -1, 1 })
            {
                if (ends > 0)
                    r.Add(End(side, s.BowSpread, ends, half * 0.2f * full, deep * 0.5f, 0.16f, half * 0.02f, along, across));
                r.Add(Loop(side, half, half * 0.42f * full, 7, deep, deep, 0.05f, along, across));
            }
            r.Add(Wrap(half * 0.12f, Knot(s), deep, deep * 1.05f, along, across));
            return r;
        }

        // A wide ribbon with a smaller pair of loops showing beneath the main one, folds gathered into the knot and long ends.
        var thick = half * 0.2f;
        foreach (var side in new[] { -1, 1 })
        {
            if (ends > 0)
            {
                r.Add(End(side, s.BowSpread + 16, ends * 0.72f, half * 0.19f * full, thick * 0.35f, 0.24f, half * 0.02f, along, across));
                r.Add(End(side, s.BowSpread, ends, half * 0.22f * full, thick * 0.55f, 0.24f, half * 0.03f, along, across));
            }
            r.Add(Loop(side, half * 0.8f, half * 0.34f * full, -24, thick * 0.55f, thick * 0.65f, 0.1f, along, across));
            r.Add(Loop(side, half, half * 0.44f * full, 13, thick * 1.05f, thick, 0.13f, along, across));
        }
        r.Add(Wrap(half * 0.115f, Knot(s), thick * 1.05f, thick * 1.3f, along, across));
        return r;
    }

    private static Sheet Loop(int side, float length, float high, float tilt, float middle, float deep, float folds, int along, int across)
    {
        var p = new Vector3[along + 1, across + 1];
        var (st, ct) = MathF.SinCos(tilt * MathF.PI / 180);
        for (var i = 0; i <= along; ++i)
        {
            // Out in front, round the end and back behind.
            var (sin, cos) = MathF.SinCos(MathF.Tau * i / along);
            var a = (1 - cos) / 2;
            var gather = MathF.Pow(1 - a, 1.6f);
            for (var j = 0; j <= across; ++j)
            {
                var v = 2f * j / across - 1;
                // Pinched at the knot, fullest before the end, and rounded off there.
                var wide = 0.2f + 0.8f * Smooth(a / 0.7f) - 0.1f * Smooth((a - 0.7f) / 0.3f);
                var x = length * a * (1 - 0.13f * v * v);
                var y = high * v * wide * (sin < 0 ? 0.9f : 1);
                var z = middle + deep * sin * (1 - 0.3f * v * v);
                // Folds run out of the knot and fade away.
                z += length * folds * gather * Smooth(a * 7) * 0.45f * MathF.Cos(v * MathF.PI * 3) * (sin < 0 ? 0.4f : 1);
                p[i, j] = new Vector3(side * (x * ct - y * st), x * st + y * ct, MathF.Max(z, 0));
            }
        }
        return new Sheet(p, false);
    }

    private static Sheet End(int side, float spread, float length, float half, float from, float notch, float wave, int along, int across)
    {
        // An even number of steps, so that the notch has a point in its middle.
        across += across % 2;
        var p = new Vector3[along + 1, across + 1];
        for (var i = 0; i <= along; ++i)
            for (var j = 0; j <= across; ++j)
            {
                var v = 2f * j / across - 1;
                var cut = MathF.Min(half * 1.1f, length * notch) / length;
                var t = i / (float)along * (1 - cut * (1 - MathF.Abs(v)));
                // Leaves the knot sideways and then lets itself hang down.
                var angle = (spread + 14 - 28 * t) * MathF.PI / 180;
                var (s, c) = MathF.SinCos(angle);
                Vector2 way = new(side * s, -c), over = new(side * c, s);
                var q = way * length * t + over * v * half * (0.38f + 0.62f * Smooth(t * 2.6f));
                var z = from * (1 - Smooth(t * 2.5f)) + wave * (1 + MathF.Sin(t * 9 + v * 0.8f)) * Smooth(t * 4) + half * 0.2f * (1 - Smooth(t * 2)) * (1 + MathF.Cos(v * MathF.PI * 2)) * 0.5f;
                p[i, j] = new Vector3(q, z);
            }
        return new Sheet(p, true);
    }

    /// <summary> The knot: ribbon wrapped around the middle. </summary>
    private static Sheet Wrap(float wide, float high, float middle, float deep, int along, int across)
    {
        var p = new Vector3[along + 1, across + 1];
        for (var i = 0; i <= along; ++i)
        {
            // The ends meet at the back.
            var (s, c) = MathF.SinCos(MathF.Tau * i / along + MathF.PI);
            for (var j = 0; j <= across; ++j)
            {
                // Closer together towards the top and bottom, where it rounds off and closes.
                var v = MathF.Sin((2f * j / across - 1) * MathF.PI / 2);
                var r = MathF.Sqrt(MathF.Max(0, 1 - MathF.Pow(v, 8))) * (1 - 0.22f * v * v * v * v) * (1 + 0.05f * MathF.Cos(v * MathF.PI * 3));
                p[i, j] = new Vector3(wide * s * r * (1 + 0.12f * v * v), high * v, MathF.Max(0, middle + deep * c * r));
            }
        }
        return new Sheet(p, false);
    }
}
