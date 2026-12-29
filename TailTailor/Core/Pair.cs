using System.Numerics;

namespace TailTailor.Core;

/// <summary> A bow to tie onto a piece. </summary>
/// <param name="Style"> Where its settings come from. That can be the other piece, if the hole with the border is there. </param>
/// <param name="Hole"> The hole its place is measured from, in the shape of this piece. </param>
public sealed record BowOn(HoleStyle Style, Hole Hole);

/// <summary>
/// Top and bottoms worn together. Only the outer hole gets a border, and the bow goes onto whichever piece is on the outside
/// where the bow is. That can be a jacket the tail doesn't even touch, over trousers or a skirt that have the hole.
/// </summary>
/// <param name="TopOutside"> Whether the top's hole is the outer one. </param>
/// <param name="BowOnTop"> Which of them gets the bow, or null for no bow. </param>
/// <param name="At"> How far right of and above the root of the tail the bow is, in metres. </param>
public sealed record Pair(bool TopOutside, bool? BowOnTop, Vector2 At)
{
    /// <summary> Everything has to be in the same shape, that of the top, so that both pieces come to the same conclusion. </summary>
    public static Pair Compare(Garment top, IReadOnlyList<Hole> topHoles, HoleStyle topStyle, Garment legs, IReadOnlyList<Hole> legsHoles, HoleStyle legsStyle)
    {
        var topOutside = topHoles.Count > 0 && (legsHoles.Count == 0 || Garment.IsOutside(topHoles, legsHoles));
        var (holes, style) = topOutside ? (topHoles, topStyle) : (legsHoles, legsStyle);
        if (holes.Count == 0 || style.Ribbon is BowKind.None)
            return new Pair(topOutside, null, default);
        var hole = holes[^1];
        var at = Place(hole, style);
        float? Out(Garment g) => Tail.Around(g.Visible, hole, at.X, at.Y) is { } f ? new Vector2(f.Center.X - hole.Axis.X, f.Center.Z - hole.Axis.Z).Length() : null;
        return new Pair(topOutside, (Out(top), Out(legs)) switch
        {
            ({ } a, { } b)  => MathF.Abs(a - b) < 5e-4f ? topOutside : a > b,
            ({ }, null)     => true,
            (null, { })     => false,
            _               => topOutside,
        }, at);
    }

    /// <summary> Where the knot is, from the root of the tail. </summary>
    private static Vector2 Place(Hole hole, HoleStyle style)
    {
        if (style.BowFree)
            return hole.BowAt(style);
        var p = hole.Frame.Out(style.BowPlace(hole.Outline).At);
        return new Vector2(MathF.Atan2(-p.X, hole.Axis.Z - p.Z) * hole.Around, p.Y - hole.Root.Y);
    }
}
