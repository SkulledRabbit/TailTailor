using System.Numerics;

namespace TailTailor.Core;

public enum Place { Tail, LowerBack }
public enum EdgeKind { None, Hem, Piping, Ring }
public enum DecorKind { None, Stitches, Whipstitch, CrossStitch, Studs }
public enum Finish { Fabric, Leather, Metal, Glowing }

/// <summary> What a trim is made of. </summary>
public sealed class Look
{
    /// <summary> Use the texture, colour and dye of the cloth around the hole. </summary>
    public bool LikeCloth;
    public Finish Finish;
    public Vector3 Color = Vector3.One;

    public Look Clone() => (Look)MemberwiseClone();
}

/// <summary> Everything about the hole that can be changed. Lengths on the body are in centimetres, small details in millimetres. </summary>
public sealed class HoleStyle
{
    public bool Enabled = true;

    public Place Place = Place.Tail;
    public float OffsetUp, OffsetRight;
    public bool FitTail = true;
    /// <summary> Millimetres of room around the tail. </summary>
    public float Room = 4;
    public float Width = 6, Height = 6;
    public HoleShape Shape;
    public float Rotate;
    public float Ragged;

    public EdgeKind Edge = EdgeKind.Hem;
    public float EdgeWidth = 7, EdgeHeight = 1.5f;
    public Look EdgeLook = new() { LikeCloth = true, Finish = Finish.Metal, Color = new Vector3(0.85f, 0.68f, 0.3f) };

    public DecorKind Decor = DecorKind.Stitches;
    public float DecorSize = 6, DecorGap = 4, DecorThickness = 1.2f, DecorDistance = 4;
    public Look DecorLook = new() { Color = new Vector3(0.9f, 0.86f, 0.75f) };

    /// <summary> Only in settings from before version 2, which had one kind of bow. </summary>
    public bool? Bow;
    public BowKind Ribbon;
    /// <summary> Width of the whole bow in centimetres. </summary>
    public float BowSize = 7;
    /// <summary> How wide the ribbon is for the size of the bow. </summary>
    public float BowFullness = 1;
    public float BowTails = 5, BowSpread = 62, BowAround, BowDistance = 2, BowTurn;
    /// <summary> Whether the bow has a place of its own, in centimetres from the top edge of the hole. See Hole.BowStart. </summary>
    public bool BowFree;
    public float BowUp, BowRight;
    public Look BowLook = new() { Color = new Vector3(0.75f, 0.12f, 0.2f) };

    /// <summary> For a bow that stays at the hole: the knot on the flat outline, and which ways are right and up for the bow. </summary>
    public (Vector2 At, Vector2 Right, Vector2 Up) BowPlace(Outline o)
    {
        var (ts, tc) = MathF.SinCos(BowTurn * MathF.PI / 180);
        Vector2 right = new(tc, -ts), up = new(ts, tc);
        var (s, c) = MathF.SinCos(BowAround * MathF.PI / 180);
        var way = new Vector2(s, c);
        var edge = o.Points.Max(p => p.Length() > 1e-6f && Vector2.Dot(p / p.Length(), way) > 0.98f ? p.Length() : 0);
        var trim = MathF.Max(EdgeReach, Decor is DecorKind.None ? 0 : DecorLine + DecorHalf);
        return (way * (edge + trim + BowDistance / 1000 + Bows.Knot(this)), right, up);
    }

    /// <summary> Whether anything is sewn around the hole. </summary>
    public bool Trimmed => Ribbon is not BowKind.None || Decor is not DecorKind.None || Edge is not EdgeKind.None;

    /// <summary> Switch to a kind of bow, with proportions that suit it. </summary>
    public void Tie(BowKind kind)
    {
        Ribbon = kind;
        if (kind is not BowKind.None)
            (BowSize, BowTails, BowSpread) = kind is BowKind.Big ? (18, 15, 38) : (7, 5, 62);
    }

    public HoleStyle Clone()
    {
        var c = (HoleStyle)MemberwiseClone();
        (c.EdgeLook, c.DecorLook, c.BowLook) = (EdgeLook.Clone(), DecorLook.Clone(), BowLook.Clone());
        return c;
    }

    /// <summary> How far the edge trim reaches over the cloth, in metres. </summary>
    public float EdgeReach => Edge switch { EdgeKind.None => 0, EdgeKind.Hem => EdgeWidth, _ => EdgeWidth * 0.75f } / 1000;

    /// <summary> Where stitches or studs sit, in metres from the edge. On a hem they go through it, otherwise they start beside the trim. </summary>
    public float DecorLine
        => MathF.Max(DecorDistance / 1000, Edge is EdgeKind.Piping or EdgeKind.Ring && Decor is not DecorKind.Whipstitch ? EdgeReach + 0.001f + DecorHalf : 0);

    /// <summary> Half the space the decoration takes up across the edge, in metres. </summary>
    public float DecorHalf => Decor switch { DecorKind.CrossStitch or DecorKind.Studs => DecorSize / 2000, _ => DecorThickness / 2000 };

    /// <summary> Lines on the flat outline, each from one end of a stitch to the other. Studs are single points. </summary>
    public IEnumerable<(Vector2 From, Vector2 To)> Layout(Outline o)
    {
        if (Decor is DecorKind.None)
            yield break;
        float size = MathF.Max(DecorSize, 1) / 1000, gap = DecorGap / 1000, line = DecorLine;
        var wide = Decor is DecorKind.Whipstitch ? MathF.Max(DecorThickness / 1000, 0.0005f) : size;
        // The line around the hole is longer than its edge.
        var round = o.Length + MathF.Tau * line;
        var count = Math.Clamp((int)MathF.Round(round / (wide + gap)), 3, 120);
        for (var i = 0; i < count; ++i)
        {
            var at = o.Length * (i + 0.5f) / count;
            var half = MathF.Min(size, round / count * 0.95f) / 2 * o.Length / round;
            switch (Decor)
            {
                case DecorKind.Stitches:
                    yield return (o.Edge(at - half, line), o.Edge(at + half, line));
                    break;
                case DecorKind.Whipstitch:
                    var slant = o.Length / count * 0.25f;
                    yield return (o.Edge(at - slant, -0.0005f), o.Edge(at + slant, MathF.Max(line, 0.002f)));
                    break;
                case DecorKind.CrossStitch:
                    yield return (o.Edge(at - half, line - size / 2), o.Edge(at + half, line + size / 2));
                    yield return (o.Edge(at - half, line + size / 2), o.Edge(at + half, line - size / 2));
                    break;
                default:
                    yield return (o.Edge(at, line), o.Edge(at, line));
                    break;
            }
        }
    }
}
