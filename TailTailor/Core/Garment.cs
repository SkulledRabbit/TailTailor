using System.Numerics;
using System.Text.RegularExpressions;

namespace TailTailor.Core;

/// <summary> A bare body model that can show through the hole. </summary>
/// <param name="Shapes"> Shapes that are switched on, for gear. </param>
public sealed record BodySource(byte[] Data, Reshape? Reshape = null, IReadOnlySet<string>? Shapes = null);

/// <summary> A material the trims can be made from: its name in the model, and the names their own versions should get. </summary>
public sealed record TrimMaterials(string Source, string? Edge, string? Decor, string? Bow = null);

public sealed record Tailored(byte[] Model, IReadOnlyList<Hole> Holes, bool Colored);

/// <summary> Cuts the tail hole into one piece of gear and sews the trim around it. Always starts from the untouched original. </summary>
public sealed partial class Garment
{
    [GeneratedRegex(@"mt_c\d{4}b\d{4}", RegexOptions.IgnoreCase)]
    private static partial Regex Skin();

    [GeneratedRegex(@"_tt[abc]\.mtrl$")]
    private static partial Regex Own();

    // Skin is fitted a little further out than it's kept, so that its cut edges stay out of sight.
    private const float KeepSkin = 0.03f, FitSkin = 0.1f, LiningWidth = 0.03f, Thickness = 0.001f, ScrapArea = 1e-4f, SpringBack = 0.5f;
    // Mods made before Dawntrail stay within 4 materials for each model. The game itself allows 10.
    private const int MostMaterials = 10;

    private readonly Mdl _gear;
    private readonly List<Mesh> _cloth, _ownSkin;
    private readonly float _sign;
    private readonly IReadOnlySet<string> _hidden;
    private Bvh _whole, _visible;
    private readonly List<(Mesh Mesh, int Triangle)> _owner = [];

    /// <summary> Whether this is a model this plugin made. Names of its border materials give it away. </summary>
    public bool HasTrims => _gear.Meshes.Any(m => Own().IsMatch(m.Material));

    /// <summary> The cloth that shows. </summary>
    public Bvh Visible => _visible;
    public bool HasCloth => _visible.Count > 0;

    public static bool IsSkin(Mesh m) => Skin().IsMatch(m.Material);

    /// <param name="hidden"> Attributes that are switched off for the variant that is worn. </param>
    /// <param name="reshape"> Only to compare it with another piece that was made for a different race. </param>
    /// <param name="shapes"> Shapes that are switched on. </param>
    /// <param name="root"> Where the tail grows. </param>
    public Garment(byte[] gear, IReadOnlySet<string> hidden, Reshape? reshape = null, IReadOnlySet<string>? shapes = null, Vector3? root = null)
    {
        _gear = Mdl.Read(gear);
        foreach (var m in _gear.Meshes)
        {
            m.PromotePositions();
            reshape?.Apply(m);
            if (shapes != null)
                m.Settle(shapes, p => root is not { } r || Vector3.Distance(p, r) < 0.25f);
        }
        _cloth = _gear.Meshes.Where(m => !IsSkin(m)).ToList();
        _ownSkin = _gear.Meshes.Except(_cloth).ToList();
        _sign = Winding(_gear.Meshes);
        _hidden = hidden;
        (_whole, _visible) = Surfaces();
    }

    private (Bvh Whole, Bvh Visible) Surfaces()
    {
        List<Vector3> p = [];
        List<int> t = [];
        _owner.Clear();
        foreach (var m in _cloth)
        {
            var show = m.Subs.Select(s => !s.Attributes.Any(_hidden.Contains)).ToArray();
            for (var i = 0; i < m.TriCount; ++i)
                if (show[m.TriSub[i]])
                {
                    Add(m, i, _sign, p, t);
                    _owner.Add((m, i));
                }
        }
        return (Surface(_cloth, _sign), new Bvh(p, t));
    }

    private static void Add(Mesh m, int i, float sign, List<Vector3> p, List<int> t)
    {
        t.AddRange([p.Count, p.Count + 1, p.Count + 2]);
        p.AddRange([m.Position(m.Tris[3 * i]), m.Position(m.Tris[3 * i + (sign > 0 ? 1 : 2)]), m.Position(m.Tris[3 * i + (sign > 0 ? 2 : 1)])]);
    }

    private static Bvh Surface(IEnumerable<Mesh> meshes, float sign)
    {
        List<Vector3> p = [];
        List<int> t = [];
        foreach (var m in meshes)
            for (var i = 0; i < m.TriCount; ++i)
                Add(m, i, sign, p, t);
        return new Bvh(p, t);
    }

    private static (Bvh All, Bvh Cloth) Surface(BodySource gear)
    {
        var o = Mdl.Read(gear.Data);
        foreach (var m in o.Meshes)
        {
            m.PromotePositions();
            gear.Reshape?.Apply(m);
            if (gear.Shapes != null)
                m.Settle(gear.Shapes, _ => true);
        }
        var sign = Winding(o.Meshes);
        return (Surface(o.Meshes, sign), Surface(o.Meshes.Where(m => !IsSkin(m)), sign));
    }

    private static float Winding(IEnumerable<Mesh> meshes)
    {
        var s = 0f;
        foreach (var m in meshes)
            for (var t = 0; t < m.TriCount; ++t)
            {
                int a = m.Tris[3 * t], b = m.Tris[3 * t + 1], c = m.Tris[3 * t + 2];
                s += Vector3.Dot(Vector3.Cross(m.Position(b) - m.Position(a), m.Position(c) - m.Position(a)), m.Normal(a));
            }
        return s < 0 ? -1 : 1;
    }

    private static List<(string, float)> Weights((Mesh Mesh, int Triangle) o, Vector3 at)
    {
        var (m, t) = o;
        int a = m.Tris[3 * t], b = m.Tris[3 * t + 1], c = m.Tris[3 * t + 2];
        Vector3 pa = m.Position(a), pb = m.Position(b), pc = m.Position(c);
        float wa = Vector3.Cross(pb - at, pc - at).Length(), wb = Vector3.Cross(pc - at, pa - at).Length(), wc = Vector3.Cross(pa - at, pb - at).Length();
        var all = MathF.Max(wa + wb + wc, 1e-14f);
        List<(string, float)> r = [];
        foreach (var (v, share) in new[] { (a, wa / all), (b, wb / all), (c, wc / all) })
            foreach (var (bone, w) in m.Weights(v))
                if (bone < m.Bones.Count)
                    r.Add((m.Bones[bone], w * share));
        return r;
    }

    /// <summary> Materials of the cloth around a point, nearest first. </summary>
    public List<string> MaterialsNear(Vector3 at)
        => _cloth.Where(m => m.TriCount > 0).GroupBy(m => m.Material)
            .OrderBy(g => g.Min(m => Enumerable.Range(0, m.TriCount).Min(i => Vector3.Distance(m.Position(m.Tris[3 * i]), at))))
            .Select(g => g.Key).ToList();

    /// <summary> Roughly where a bow goes on this piece. </summary>
    public Vector3 BowCenter(BowOn bow)
        => bow.Style.BowFree && bow.Hole.BowAt(bow.Style) is var at && Tail.Around(_visible, bow.Hole, at.X, at.Y) is { } f ? f.Center : bow.Hole.Frame.Center;

    public List<Hole> Holes(Tail tail, HoleStyle style) => tail.Holes(_visible, style);

    /// <summary> Whether a piece with these holes lies over another one. Both lists run from the body outwards. </summary>
    public static bool IsOutside(IReadOnlyList<Hole> mine, IReadOnlyList<Hole> other)
        => other.Count == 0 || mine.Count > 0 && Vector3.Dot(mine[^1].Frame.Center - other[^1].Frame.Center, mine[^1].Frame.Normal + other[^1].Frame.Normal) >= 0;

    /// <param name="under"> Other gear worn beneath this piece, with its fit. </param>
    /// <param name="holes"> Can be none, for a piece that only gets a bow. </param>
    /// <param name="beside"> The other piece, in the shape of this one. </param>
    /// <param name="over"> Or other gear worn over it. </param>
    /// <param name="covered"> Whether other gear with a hole is worn over this piece. That one gets the border then. </param>
    public Tailored Build(IReadOnlyList<Hole> holes, HoleStyle style, IEnumerable<BodySource> bodies, BodySource? under, TrimMaterials? materials, bool covered = false, BodySource? over = null, BowOn? bow = null, Bvh? beside = null)
    {
        // Only the outermost hole gets a border. Otherwise every layer would have one, and they'd show through each other.
        // The holes beneath are plain and a little larger, so that their edges don't show.
        var outer = covered || holes.Count == 0 ? null : holes[^1];
        holes = holes.Select(h => h == outer ? h : h with { Outline = h.Outline.Grown(0.004f) }).ToList();
        var (skin, skinSign) = LoadSkin(holes, bodies);
        if (skin.Count > 0)
            Lift(holes, Surface(skin, skinSign), (under ?? over) is { } other ? Surface(other).Cloth : null);
        List<Mesh> cloth = [];
        List<ClothCutter> cut = [];
        List<Vector3> p = [];
        List<int> t = [];
        foreach (var m in _cloth)
        {
            var copy = m.Clone();
            copy.Limit = 400000;
            var c = new ClothCutter(copy, _sign);
            foreach (var h in holes)
                c.Cut(new HoleField(h));
            c.DropScraps(ScrapArea);
            c.Compact();
            c.Collect(p, t);
            cut.Add(c);
        }
        // Every layer has to be cut first, so that the inside of one doesn't come out through another.
        var torn = new Bvh(p, t);
        foreach (var c in cut)
        {
            // Without room for an inside, a plain edge has to do.
            foreach (var width in new[] { LiningWidth, LiningWidth / 4, 0f })
            {
                var done = c.Clone();
                try
                {
                    done.Finish(width, Thickness, torn);
                    done.Mesh.Compact();
                    if (done.Mesh.TriCount > 0)
                        cloth.Add(done.Mesh);
                    break;
                }
                catch (TooManyVertices) when (width > 0) { }
            }
        }

        List<Mesh> trims = [];
        var used = _gear.Meshes.Select(m => m.Material).Distinct().Count() + 1;
        var colored = materials != null && used + (materials.Edge != null ? 1 : 0) + (materials.Decor != null ? 1 : 0) + (materials.Bow != null ? 1 : 0) <= MostMaterials;
        void Sew(Hole h, HoleStyle look, Vector3 center, Func<Trims, Mesh?[]> make)
        {
            // Trims copy the layout of the cloth they lie on. Prefer cloth with the material their own colours are based on.
            var near = _cloth.Where(m => m.TriCount > 0 && (!colored || m.Material == materials!.Source))
                .Select(m => (Mesh: m, Bvh: Surface([m], 1))).Where(m => m.Bvh.Count > 0).Select(m => (m.Mesh, m.Bvh, Hit: m.Bvh.Nearest(center)))
                .Where(m => m.Hit != null).MinBy(m => m.Hit!.Value.Distance);
            if (near.Mesh == null)
                return;
            // They have to show whenever the cloth beneath them does.
            var at = _visible.Nearest(center) is { } v ? _owner[v.Triangle] : (near.Mesh, near.Hit!.Value.Triangle);
            var shown = at.Mesh.Subs[at.Triangle < at.Mesh.TriCount ? at.Mesh.TriSub[at.Triangle] : 0];
            foreach (var m in make(new Trims(h, look, _visible, near.Mesh, near.Bvh, near.Mesh.TriSub[near.Hit!.Value.Triangle], _sign, (tri, x) => Weights(_owner[tri], x))))
                if (m != null)
                {
                    // Except for the mark for small details, which the game hides from further away.
                    m.Subs[0].Attributes = [..shown.Attributes.Where(x => x != "atr_lod")];
                    trims.Add(m);
                }
        }
        if (outer != null)
            Sew(outer, style, outer.Frame.Center, m => [m.Edge(colored ? materials!.Edge : null), m.Decor(colored ? materials!.Decor : null)]);
        if (bow != null)
            Sew(bow.Hole, bow.Style, BowCenter(bow), m => [m.Bow(colored ? materials!.Bow : null, beside)]);

        // The game may leave out materials that don't load, but only the last ones. So the trims' own ones go last.
        var ordered = Body(holes, skin, skinSign, under, torn).Concat(_ownSkin).Concat(cloth).Concat(trims.OrderBy(m => _gear.Meshes.Any(g => g.Material == m.Material) ? 0 : 1)).ToList();
        return new Tailored(new Mdl
        {
            Radius = _gear.Radius, ModelClip = _gear.ModelClip, ShadowClip = _gear.ShadowClip, Flags1 = _gear.Flags1, Flags2 = _gear.Flags2,
            Flags3 = _gear.Flags3, BgMat = _gear.BgMat, BgCrest = _gear.BgCrest, Culling = _gear.Culling, Unknown8 = _gear.Unknown8,
            Unknown9 = _gear.Unknown9, IndexStreaming = _gear.IndexStreaming, EdgeGeometry = _gear.EdgeGeometry, ModelRange = _gear.ModelRange,
            TextureRange = _gear.TextureRange, ElementIds = _gear.ElementIds, Bones = _gear.Bones, Meshes = ordered,
        }.Write(), holes, colored);
    }

    private static bool Within(IReadOnlyList<Hole> holes, Vector3 p, float more) => holes.Any(h => Vector3.Distance(p, h.Frame.Center) < h.Outline.Reach + more);

    /// <summary> The part of the bare body around the holes. </summary>
    private static (List<Mesh> Skin, float Sign) LoadSkin(IReadOnlyList<Hole> holes, IEnumerable<BodySource> bodies)
    {
        List<Mesh> skin = [];
        var sign = 1f;
        foreach (var (data, reshape, _) in bodies)
        {
            var b = Mdl.Read(data);
            sign = Winding(b.Meshes);
            // The first skin material is the body itself. Extras such as piercings would push past the game's material limit.
            foreach (var m in b.Meshes.Where(IsSkin).GroupBy(m => m.Material).MaxBy(g => g.Sum(m => m.Count)) ?? Enumerable.Empty<Mesh>())
            {
                m.PromotePositions();
                reshape?.Apply(m);
                m.Filter(t => Enumerable.Range(0, 3).Any(k => Within(holes, m.Position(m.Tris[3 * t + k]), FitSkin)));
                if (m.TriCount == 0)
                    continue;
                var kept = m.CornerSource.ToHashSet();
                foreach (var name in m.Shapes.Keys.ToArray())
                    if ((m.Shapes[name] = m.Shapes[name].Where(s => kept.Contains(s.Corner)).ToList()).Count == 0)
                        m.Shapes.Remove(name);
                m.Compact();
                skin.Add(m);
            }
        }
        return (skin, sign);
    }

    /// <summary>
    /// Clothes are often a little smaller than the body, which doesn't show until there is a hole. Then skin would come out
    /// through the cloth around it, so that cloth is moved out to lie on the skin. Only done where there is a single layer:
    /// layers lie so close together that moving any of them would push one through another, in large flat patches.
    /// </summary>
    private void Lift(IReadOnlyList<Hole> holes, Bvh skin, Bvh? other)
    {
        const float gap = 0.0015f, most = 0.012f, full = 0.022f, fade = 0.03f, spread = 0.015f;
        Dictionary<(int, int, int), int> index = [];
        List<Vector3> at = [], normal = [];
        foreach (var m in _cloth)
            foreach (var v in m.Tris.Distinct())
            {
                var p = m.Position(v);
                if (!Within(holes, p, full + fade + spread))
                    continue;
                if (!index.TryGetValue(Weld.Key(p), out var i))
                {
                    index[Weld.Key(p)] = i = at.Count;
                    at.Add(p);
                    normal.Add(Vector3.Zero);
                }
                normal[i] += m.Normal(v);
            }
        // Folded edges and linings face all ways, so take the direction the skin faces.
        var need = new float[at.Count];
        for (var i = 0; i < at.Count; ++i)
        {
            if (skin.Nearest(at[i], 0.03f) is not { } h || Vector3.Dot(h.Normal, normal[i]) < 0)
                continue;
            normal[i] = h.Normal;
            var above = Vector3.Dot(at[i] - h.Point, h.Normal);
            if (MathF.Abs(above) >= 0.7f * h.Distance && above < gap && above > -most)
                need[i] = gap - above;
        }
        if (need.All(n => n <= 0))
            return;
        bool Layered(int i)
        {
            const float near = 0.025f;
            if (other?.Nearest(at[i], near) != null)
                return true;
            if (normal[i].LengthSquared() < 1e-10f)
                return false;
            var n = Vector3.Normalize(normal[i]);
            return Hits(n) || Hits(-n);
            bool Hits(Vector3 d) => _whole.Cast(at[i] + d * 2e-4f, d, near) is { } h && MathF.Abs(Vector3.Dot(h.Normal, d)) > 0.3f;
        }
        if (Enumerable.Range(0, at.Count).AsParallel().Any(Layered))
            return;
        var move = new float[at.Count];
        Parallel.For(0, at.Count, i =>
        {
            float sum = 0, weight = 0, top = 0;
            for (var j = 0; j < at.Count; ++j)
            {
                var d = Vector3.Distance(at[i], at[j]) / spread;
                if (d >= 1)
                    continue;
                (sum, weight, top) = (sum + need[j] * (1 - d), weight + 1 - d, MathF.Max(top, need[j] * (1 - d * d)));
            }
            // Never less than this very point needs, and close to what its neighbours do.
            move[i] = MathF.Max(need[i], MathF.Max(top, weight > 0 ? sum / weight : 0));
        });
        foreach (var m in _cloth)
        {
            // Spare vertices that body sliders swap in belong to a corner and move with it.
            Dictionary<int, int> corner = [];
            for (var c = 0; c < m.CornerSource.Count; ++c)
                if (m.CornerSource[c] >= 0)
                    corner.TryAdd(m.CornerSource[c], m.Tris[c]);
            Dictionary<int, Vector3> moved = [];
            foreach (var v in m.Tris.Distinct())
            {
                if (!index.TryGetValue(Weld.Key(m.Position(v)), out var i) || move[i] <= 0)
                    continue;
                var off = holes.Min(h => Vector3.Distance(at[i], h.Frame.Center) - h.Outline.Reach);
                var x = 1 - Math.Clamp((off - full) / fade, 0, 1);
                moved[v] = Vector3.Normalize(normal[i]) * move[i] * x * x * (3 - 2 * x);
            }
            foreach (var (c, v) in m.Shapes.Values.SelectMany(s => s).DistinctBy(s => s.Vertex).ToList())
                if (v < m.Count && corner.TryGetValue(c, out var from) && moved.TryGetValue(from, out var d))
                    moved.TryAdd(v, d);
            foreach (var (v, d) in moved)
                m.SetPosition(v, m.Position(v) + d);
        }
        (_whole, _visible) = Surfaces();
    }

    /// <summary> The skin that shows in the holes, pushed under the cloth where it would still stick out. </summary>
    private List<Mesh> Body(IReadOnlyList<Hole> holes, List<Mesh> skin, float sign, BodySource? under, Bvh torn)
    {
        if (skin.Count == 0)
            return [];

        var beneath = under != null ? Surface(under).All : null;

        var own = _ownSkin.Count > 0 ? Surface(_ownSkin, _sign) : null;
        var body = new Body(skin, sign, _whole, own, false, 0.05f, (tri, at) => Weights(Owner(tri), at));
        var shown = body.Build(torn, SpringBack, x => Within(holes, x, KeepSkin), own, beneath);
        // Nothing beyond the hole itself. Clothing Damage takes skin it finds on gear for skin that was always bare, and leaves it where it is.
        foreach (var m in shown)
            m.Filter(x =>
            {
                Vector3 a = m.Position(m.Tris[3 * x]), b = m.Position(m.Tris[3 * x + 1]), c = m.Position(m.Tris[3 * x + 2]), mid = (a + b + c) / 3;
                var size = MathF.Max(Vector3.Distance(a, mid), MathF.Max(Vector3.Distance(b, mid), Vector3.Distance(c, mid)));
                return holes.Any(h => MathF.Abs(h.Frame.Height(mid)) < h.Depth + 0.02f + size && h.Outline.Distance(h.Frame.In(mid)) < 0.002f + size);
            });
        shown.RemoveAll(m => m.TriCount == 0);
        foreach (var m in shown)
            m.Compact();
        return shown;
    }

    private (Mesh, int) Owner(int triangle)
    {
        foreach (var m in _cloth)
        {
            if (triangle < m.TriCount)
                return (m, triangle);
            triangle -= m.TriCount;
        }
        throw new ArgumentOutOfRangeException(nameof(triangle));
    }
}
