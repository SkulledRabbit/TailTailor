using System.Numerics;
using Dalamud.Bindings.ImGui;
using TailTailor.Core;

namespace TailTailor;

/// <summary> What the settings window needs to know from the rest of the plugin. </summary>
public interface IUiHost
{
    bool Penumbra { get; }
    string Error { get; }
    string SharingProblem { get; }
    uint Equipped(int slot);
    (string Text, bool Problem, bool Busy, bool Hole) Status(int slot);
    /// <summary> Something other than the looks changed, such as which gear gets holes. </summary>
    void Changed();
    void Save();
    bool Trying { get; }
    void TryOn(Looks draft);
    void StopTrying();
    void Applied();
    void Redo();
    string Report();
    string SaveOutfit();
    /// <summary> Half the size of the tail and the offset of the hole, as last measured on the character. </summary>
    (Vector2? Tail, Vector2 Offset) Measured { get; }
}

/// <summary> Everything inside the settings window. </summary>
public sealed class Ui(Config config, IUiHost host)
{
    private enum Scope { All, Top, Bottoms, Options }
    private enum Part { Hole, Border, Stitching, Ribbon }

    private static readonly Vector4 Accent = new(0.91f, 0.47f, 0.53f, 1), Dim = new(0.66f, 0.65f, 0.70f, 1), Warn = new(1, 0.66f, 0.35f, 1), Good = new(0.50f, 0.82f, 0.60f, 1);
    private static readonly Vector4 Back = new(0.095f, 0.09f, 0.115f, 1), Card = new(0.14f, 0.135f, 0.17f, 1), Field = new(0.21f, 0.20f, 0.25f, 1), FieldHot = new(0.27f, 0.255f, 0.32f, 1);
    private static readonly HoleStyle Fresh = new();

    private readonly Picture _picture = new();
    // Changes are made to a copy first. Every version shown for real is sent to all paired players, so that only happens when asked for.
    private Looks _draft = config.Looks.Clone();
    private bool _dirty;
    private Scope _scope;
    private Part _part;
    private bool _changed, _now, _close;
    private float _u = 1, _foot;
    private string _saved = "";

    public static Vector2 FirstSize => new(780, 680);
    public static Vector2 LeastSize => new(640, 500);

    public void Draw()
    {
        // Everything is measured in this, so it grows with the font size the player chose.
        _u = ImGui.GetFontSize() / 17;
        _changed = _now = false;
        (_picture.Tail, _picture.Offset) = host.Measured;
        var colors = Theme();
        try
        {
            Header();
            Tabs();
            ImGui.Dummy(new Vector2(0, 2 * _u));
            // Always there, so that nothing jumps when the first change is made.
            _foot = ImGui.GetFrameHeight() + 18 * _u;
            switch (_scope)
            {
                case Scope.All:
                    Edit(_draft.Default);
                    break;
                case Scope.Options:
                    Options();
                    break;
                default:
                    One(_scope is Scope.Top ? 1 : 3);
                    break;
            }
            if (_changed)
            {
                _dirty = !_draft.Same(config.Looks);
                if (_dirty)
                    host.TryOn(_draft.Clone());
                else
                    host.StopTrying();
            }
            else if (_dirty && !host.Trying)
            {
                // The window was closed with changes left in it, and is open again.
                host.TryOn(_draft.Clone());
            }
            Footer();
        }
        finally
        {
            ImGui.PopStyleVar(6);
            ImGui.PopStyleColor(colors);
        }
        if (!_now)
            return;
        host.Save();
        host.Changed();
    }

    private void Footer()
    {
        ImGui.SetCursorPosY(ImGui.GetWindowContentRegionMax().Y - ImGui.GetFrameHeight());
        var draw = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        draw.AddLine(at - new Vector2(0, 9 * _u), at + new Vector2(ImGui.GetContentRegionAvail().X, -9 * _u), C(Field));
        ImGui.AlignTextToFramePadding();
        if (_dirty)
        {
            ImGui.TextColored(Warn, "Preview, not applied or shared yet");
            Tip("Your character shows the changes as you make them. Until you apply or discard, paired players may see this gear without its hole.");
        }
        else
            ImGui.TextColored(Dim, "Everything is applied");
        if (!_dirty)
            return;

        float Wide(string t) => ImGui.CalcTextSize(t).X + 26 * _u;
        const string discard = "Discard", apply = "Apply";
        ImGui.SameLine(ImGui.GetContentRegionMax().X - Wide(discard) - Wide(apply) - 8 * _u);
        if (ImGui.Button(discard, new Vector2(Wide(discard), 0)))
        {
            _draft = config.Looks.Clone();
            _dirty = false;
            host.StopTrying();
        }
        Tip("Go back to how it was.");
        ImGui.SameLine(0, 8 * _u);
        ImGui.PushStyleColor(ImGuiCol.Button, Accent);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(1, 0.6f, 0.65f, 1));
        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.12f, 0.07f, 0.09f, 1));
        if (ImGui.Button(apply, new Vector2(Wide(apply), 0)))
        {
            config.Looks = _draft.Clone();
            _dirty = false;
            host.Save();
            host.Applied();
        }
        ImGui.PopStyleColor(3);
        Tip("Keeps it and shares it with paired players, once.");
    }

    private int Theme()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6 * _u);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 6 * _u);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10 * _u);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 6 * _u);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(9, 5) * _u);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 7) * _u);
        (ImGuiCol, Vector4)[] colors =
        [
            (ImGuiCol.ChildBg, Card), (ImGuiCol.FrameBg, Field), (ImGuiCol.FrameBgHovered, FieldHot), (ImGuiCol.FrameBgActive, FieldHot),
            (ImGuiCol.Button, Field), (ImGuiCol.ButtonHovered, FieldHot), (ImGuiCol.ButtonActive, Accent with { W = 0.6f }),
            (ImGuiCol.SliderGrab, Accent), (ImGuiCol.SliderGrabActive, new Vector4(1, 0.6f, 0.65f, 1)), (ImGuiCol.CheckMark, Accent),
            (ImGuiCol.Header, Accent with { W = 0.35f }), (ImGuiCol.HeaderHovered, Accent with { W = 0.45f }), (ImGuiCol.PopupBg, Back), (ImGuiCol.Text, new Vector4(0.94f, 0.93f, 0.96f, 1)),
        ];
        foreach (var (c, v) in colors)
            ImGui.PushStyleColor(c, v);
        return colors.Length;
    }

    private static uint C(Vector4 c) => ImGui.GetColorU32(c);

    // ---- Small building blocks ----

    private void Tip(string? text)
    {
        if (text == null || !ImGui.IsItemHovered())
            return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(300 * _u);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    private static void Faint(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Dim);
        ImGui.PushTextWrapPos();
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    private bool Switch(string label, ref bool on, string? tip = null)
    {
        var size = new Vector2(34, 19) * _u;
        var at = ImGui.GetCursorScreenPos();
        var text = ImGui.CalcTextSize(label);
        var hit = ImGui.InvisibleButton(label, new Vector2(size.X + 8 * _u + text.X, MathF.Max(size.Y, text.Y)));
        if (hit)
            on = !on;
        Tip(tip);
        var draw = ImGui.GetWindowDrawList();
        var down = (MathF.Max(size.Y, text.Y) - size.Y) / 2;
        var a = at + new Vector2(0, down);
        draw.AddRectFilled(a, a + size, C(on ? Accent : ImGui.IsItemHovered() ? FieldHot : Field), size.Y / 2);
        draw.AddCircleFilled(a + new Vector2(on ? size.X - size.Y / 2 : size.Y / 2, size.Y / 2), size.Y / 2 - 3 * _u, C(on ? Vector4.One : Dim));
        draw.AddText(at + new Vector2(size.X + 8 * _u, (MathF.Max(size.Y, text.Y) - text.Y) / 2), C(on ? new Vector4(0.94f, 0.93f, 0.96f, 1) : Dim), label);
        return hit;
    }

    private void SettingSwitch(string label, ref bool on, string? tip = null) => _changed |= Switch(label, ref on, tip);

    /// <summary> A row with its name on the left and a slider filling the rest. Right-click puts it back. </summary>
    private void Slide(string label, ref float value, float min, float max, string format, float normal, string? tip = null)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        Tip(tip);
        ImGui.SameLine(130 * _u);
        ImGui.SetNextItemWidth(-1);
        _changed |= ImGui.SliderFloat($"##{label}", ref value, min, max, format, ImGuiSliderFlags.AlwaysClamp);
        Back_(ref value, normal);
        Tip((tip == null ? "" : tip + "\n") + "Right-click to reset, Ctrl+click to type.");
    }

    private void Back_(ref float value, float normal)
    {
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && value != normal)
            (value, _changed) = (normal, true);
    }

    /// <summary> Buttons that belong together, of which one is chosen. </summary>
    private bool Segments<T>(string id, ref T value, params (T Value, string Name)[] options) where T : struct, Enum
    {
        var draw = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, 32 * _u);
        draw.AddRectFilled(at, at + size, C(Field), 8 * _u);
        var wide = size.X / options.Length;
        var hit = false;
        for (var i = 0; i < options.Length; ++i)
        {
            var a = at + new Vector2(wide * i, 0);
            ImGui.SetCursorScreenPos(a);
            if (ImGui.InvisibleButton($"{id}{i}", new Vector2(wide, size.Y)))
                (value, hit) = (options[i].Value, true);
            var on = value.Equals(options[i].Value);
            if (on || ImGui.IsItemHovered())
                draw.AddRectFilled(a + new Vector2(3 * _u), a + new Vector2(wide, size.Y) - new Vector2(3 * _u), C(on ? Accent : FieldHot), 6 * _u);
            var t = ImGui.CalcTextSize(options[i].Name);
            draw.AddText(a + (new Vector2(wide, size.Y) - t) / 2, C(on ? new Vector4(0.12f, 0.07f, 0.09f, 1) : new Vector4(0.85f, 0.84f, 0.89f, 1)), options[i].Name);
        }
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(size);
        return hit;
    }

    /// <summary> Choices shown as small pictures of the hole. </summary>
    private bool Tiles<T>(HoleStyle now, ref T value, Action<HoleStyle, T> set, params (T Value, string Name)[] options) where T : struct, Enum
    {
        var draw = ImGui.GetWindowDrawList();
        var gap = 7 * _u;
        var wide = MathF.Min((ImGui.GetContentRegionAvail().X - gap * (options.Length - 1)) / options.Length, 96 * _u);
        var line = ImGui.GetTextLineHeight();
        var size = new Vector2(wide, wide * 0.8f + line + 7 * _u);
        var hit = false;
        for (var i = 0; i < options.Length; ++i)
        {
            if (i > 0)
                ImGui.SameLine(0, gap);
            var at = ImGui.GetCursorScreenPos();
            var on = value.Equals(options[i].Value);
            if (ImGui.InvisibleButton($"tile{typeof(T).Name}{i}", size) && !on)
                (value, hit) = (options[i].Value, true);
            var hot = ImGui.IsItemHovered();
            draw.AddRectFilled(at, at + size, C(hot ? FieldHot : Field), 8 * _u);
            var style = now.Clone();
            set(style, options[i].Value);
            draw.PushClipRect(at, at + size, true);
            _picture.Tile(draw, style, at + new Vector2(wide / 2, wide * 0.42f), wide * 0.36f, typeof(T) == typeof(BowKind));
            draw.PopClipRect();
            var name = options[i].Name;
            var t = ImGui.CalcTextSize(name);
            draw.AddText(at + new Vector2((wide - t.X) / 2, size.Y - line - 4 * _u), C(on ? new Vector4(1, 0.8f, 0.83f, 1) : Dim), name);
            if (on)
                draw.AddRect(at, at + size, C(Accent), 8 * _u, ImDrawFlags.None, 2 * _u);
        }
        _changed |= hit;
        return hit;
    }

    private void Title(string text)
    {
        ImGui.Dummy(new Vector2(0, 1 * _u));
        ImGui.PushStyleColor(ImGuiCol.Text, Accent);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    // ---- The parts of the window ----

    private void Header()
    {
        if (!host.Penumbra)
            ImGui.TextColored(Warn, "Penumbra isn't running. Tail Tailor needs it to change your gear.");
        _now |= Switch("Tail holes", ref config.Enabled);
        if (config.Enabled)
        {
            ImGui.SameLine(0, 22 * _u);
            _now |= Switch("Tops", ref config.Tops);
            ImGui.SameLine(0, 22 * _u);
            _now |= Switch("Bottoms", ref config.Bottoms);
        }
        const string redo = "Redo";
        ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.CalcTextSize(redo).X - 18 * _u);
        if (ImGui.Button(redo))
            host.Redo();
        Tip("Makes the holes again. Use it when you changed the mod of something you're wearing.");

        var draw = ImGui.GetWindowDrawList();
        foreach (var slot in new[] { 1, 3 })
        {
            var (text, problem, busy, hole) = host.Status(slot);
            var at = ImGui.GetCursorScreenPos();
            var line = ImGui.GetTextLineHeight();
            draw.AddCircleFilled(at + new Vector2(6 * _u, line / 2), 4 * _u, C(problem ? Warn : busy ? Accent : hole ? Good : Dim));
            ImGui.SetCursorScreenPos(at + new Vector2(18 * _u, 0));
            ImGui.TextUnformatted(slot == 1 ? "Top" : "Bottoms");
            ImGui.SameLine(96 * _u);
            Faint(text);
        }
        if (host.Error.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Warn);
            ImGui.TextWrapped(host.Error);
            ImGui.PopStyleColor();
        }
        ImGui.Dummy(new Vector2(0, 2 * _u));
    }

    private void Tabs() => Segments("scope", ref _scope, (Scope.All, "All gear"), (Scope.Top, "This top"), (Scope.Bottoms, "These bottoms"), (Scope.Options, "Options"));

    private void One(int slot)
    {
        var equipped = host.Equipped(slot);
        if ((equipped & 0xFFFF) == 0)
        {
            Faint("You aren't wearing anything here.");
            return;
        }
        var key = Config.Key(slot, equipped);
        var own = _draft.Pieces.TryGetValue(key, out var style);
        if (Switch($"Own settings for this piece ({key})", ref own, "Used whenever you wear this model. Everything else keeps following \"All gear\"."))
        {
            if (own)
                _draft.Pieces[key] = style = _draft.Default.Clone();
            else
                _draft.Pieces.Remove(key);
            _changed = true;
        }
        if (!own || style == null)
        {
            Faint("This piece looks the way you set it in \"All gear\". Turn this on to give it a look or position of its own.");
            return;
        }
        ImGui.SameLine(0, 22 * _u);
        SettingSwitch("Make a hole in it", ref style.Enabled);
        if (style.Enabled)
            Edit(style);
    }

    private void Edit(HoleStyle s)
    {
        var room = ImGui.GetContentRegionAvail();
        var left = MathF.Min(room.X * 0.45f, 360 * _u);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * _u);
        if (ImGui.BeginChild("place", new Vector2(left, -_foot), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            Placement(s);
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("look", new Vector2(0, -_foot), true))
        {
            Segments("part", ref _part, (Part.Hole, "Hole"), (Part.Border, "Border"), (Part.Stitching, "Stitching"), (Part.Ribbon, "Ribbon"));
            ImGui.Dummy(new Vector2(0, 1 * _u));
            ImGui.PushID((int)_part);
            switch (_part)
            {
                case Part.Hole: Hole(s); break;
                case Part.Border: Border(s); break;
                case Part.Stitching: Stitching(s); break;
                default: Ribbon(s); break;
            }
            ImGui.PopID();
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    /// <summary> Where the bow is, in centimetres from the top edge of the hole before it's moved. </summary>
    private Vector2 BowAt(HoleStyle s)
        => s.BowFree ? new Vector2(s.BowRight, s.BowUp) : (_picture.HoleAt(s) + s.BowPlace(_picture.Shape(s)).At - _picture.BowStart(s)) * 100;

    /// <summary> Give the bow a place of its own. It no longer follows the hole then. </summary>
    private void MoveBow(HoleStyle s, Vector2 to)
        => (s.BowFree, s.BowRight, s.BowUp, _changed) = (true, Math.Clamp(to.X, -Far, Far), Math.Clamp(to.Y, -Far, Far), true);

    private const float Far = 20;

    /// <summary> The picture with a slider standing beside it and one lying below it, which move the hole or the bow that way. </summary>
    private void Placement(HoleStyle s)
    {
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##start", s.Place is Place.Tail ? "From where my tail comes out" : "From my lower back"))
        {
            foreach (var p in new[] { Place.Tail, Place.LowerBack })
                if (ImGui.Selectable(p is Place.Tail ? "From where my tail comes out" : "From my lower back", s.Place == p) && s.Place != p)
                    (s.Place, _changed) = (p, true);
            ImGui.EndCombo();
        }
        // The page on the right decides what is moved here.
        var bow = s.Ribbon is not BowKind.None && _part is Part.Ribbon;

        var bar = 26 * _u;
        var gap = 8 * _u;
        var line = ImGui.GetTextLineHeight();
        var room = ImGui.GetContentRegionAvail();
        var below = bar + line + ImGui.GetFrameHeight() + 4 * gap;
        var size = new Vector2(room.X - bar - gap, MathF.Max(120 * _u, MathF.Min(room.Y - below, room.X * 1.4f)));
        var what = bow ? "bow" : "hole";
        var now = bow ? BowAt(s) : new Vector2(s.OffsetRight, s.OffsetUp);
        void Put(Vector2 to)
        {
            if (bow)
                MoveBow(s, to);
            else
                (s.OffsetRight, s.OffsetUp, _changed) = (Math.Clamp(to.X, -15, 15), Math.Clamp(to.Y, -15, 15), true);
        }
        var far = bow ? Far : 15;

        var at = ImGui.GetCursorScreenPos();
        var up = now.Y;
        if (ImGui.VSliderFloat("##up", new Vector2(bar, size.Y), ref up, -far, far, "", ImGuiSliderFlags.AlwaysClamp))
            Put(now with { Y = up });
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && now.Y != 0)
            Put(now with { Y = 0 });
        Tip($"Moves the {what} up and down.\nRight-click to center, Ctrl+click to type.");
        var draw = ImGui.GetWindowDrawList();
        var middle = at + new Vector2(0, size.Y / 2);
        draw.AddLine(middle + new Vector2(bar, 0), middle + new Vector2(bar + 4 * _u, 0), C(Dim), 1.5f * _u);

        var corner = at + new Vector2(bar + gap, 0);
        ImGui.SetCursorScreenPos(corner);
        ImGui.InvisibleButton("picture", size);
        var scale = _close ? 2600 * _u : size.Y / 0.36f;
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 1) && ImGui.GetIO().MouseDelta is var d && d != Vector2.Zero)
            Put(now + new Vector2(d.X, -d.Y) / scale * 100);
        if (ImGui.IsItemHovered() && !ImGui.IsItemActive())
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        Tip(ImGui.IsItemActive() ? null : $"You from behind. Drag to move the {what}.");
        draw.PushClipRect(corner, corner + size, true);
        _picture.Big(draw, s, corner, size, scale, _close, bow ? _picture.BowStart(s) + BowAt(s) / 100 : _picture.HoleAt(s));
        draw.PopClipRect();
        draw.AddRect(corner, corner + size, C(Field), 6 * _u, ImDrawFlags.None, 1.5f * _u);

        ImGui.SetCursorScreenPos(corner + new Vector2(0, size.Y + gap));
        ImGui.SetNextItemWidth(size.X);
        now = bow ? BowAt(s) : new Vector2(s.OffsetRight, s.OffsetUp);
        var right = now.X;
        if (ImGui.SliderFloat("##right", ref right, -far, far, "", ImGuiSliderFlags.AlwaysClamp))
            Put(now with { X = right });
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && now.X != 0)
            Put(now with { X = 0 });
        Tip($"Moves the {what} left and right, seen from behind.\nRight-click to center, Ctrl+click to type.");

        static string Way(float v, string more, string less) => MathF.Abs(v) < 0.05f ? "" : $"{MathF.Abs(v):0.0} cm {(v > 0 ? more : less)}";
        var where = string.Join(", ", new[] { Way(now.Y, "up", "down"), Way(now.X, "right", "left") }.Where(w => w.Length > 0));
        Faint((bow ? "Bow: " : "Hole: ") + (bow && !s.BowFree ? "follows the hole until you move it" : where.Length > 0 ? where : "not moved"));
        if (ImGui.Button(bow ? "Back to the hole" : "Center"))
        {
            if (bow)
                (s.BowFree, s.BowUp, s.BowRight, _changed) = (false, 0, 0, true);
            else
                (s.OffsetUp, s.OffsetRight, _changed) = (0, 0, true);
        }
        ImGui.SameLine(0, 14 * _u);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 5 * _u);
        Switch("Close-up", ref _close);
    }

    private void Hole(HoleStyle s)
    {
        Title("Shape");
        Tiles(s, ref s.Shape, (x, v) => (x.Shape, x.Edge, x.Decor, x.Rotate) = (v, EdgeKind.None, DecorKind.None, 0),
            (HoleShape.Oval, "Round"), (HoleShape.Square, "Square"), (HoleShape.Teardrop, "Drop"), (HoleShape.Slit, "Slit"), (HoleShape.Heart, "Heart"));
        Title("Size");
        if (s.Place is Place.Tail)
            SettingSwitch("Fit it to my tail", ref s.FitTail, "Measures how thick your tail is where it goes through the cloth.");
        if (s.FitTail && s.Place is Place.Tail)
        {
            Slide("Room around it", ref s.Room, -10, 40, "%.0f mm", Fresh.Room, "Higher makes the hole larger.");
        }
        else
        {
            Slide("Width", ref s.Width, 1, 25, "%.1f cm", Fresh.Width);
            Slide("Height", ref s.Height, 1, 25, "%.1f cm", Fresh.Height);
        }
        Title("Cut");
        Slide("Turn", ref s.Rotate, -180, 180, "%.0f°", 0);
        Slide("Ragged edge", ref s.Ragged, 0, 1, "%.2f", 0, "0 is a clean cut.");
    }

    private void Border(HoleStyle s)
    {
        if (Tiles(s, ref s.Edge, Sew, (EdgeKind.None, "None"), (EdgeKind.Hem, "Hem"), (EdgeKind.Piping, "Piping"), (EdgeKind.Ring, "Ring")))
            Sew(s, s.Edge);
        if (s.Edge is EdgeKind.None)
            return;
        Slide("Width", ref s.EdgeWidth, 1, 30, "%.1f mm", s.Edge switch { EdgeKind.Ring => 5, EdgeKind.Piping => 4, _ => 7 });
        Slide("Thickness", ref s.EdgeHeight, 0.3f, 15, "%.1f mm", s.Edge is EdgeKind.Hem ? 1.5f : 4);
        Look(s.EdgeLook);

        // Something sensible to start from. Everything can still be changed afterwards.
        static void Sew(HoleStyle x, EdgeKind v)
        {
            (x.EdgeWidth, x.EdgeHeight) = v switch { EdgeKind.Ring => (5, 4), EdgeKind.Piping => (4, 4), _ => (7, 1.5f) };
            x.Edge = v;
            x.EdgeLook.LikeCloth = v is not EdgeKind.Ring;
            x.EdgeLook.Finish = v is EdgeKind.Ring ? Finish.Metal : Finish.Fabric;
        }
    }

    private void Stitching(HoleStyle s)
    {
        Tiles(s, ref s.Decor, (x, v) => x.Decor = v,
            (DecorKind.None, "None"), (DecorKind.Stitches, "Running"), (DecorKind.Whipstitch, "Whip"), (DecorKind.CrossStitch, "Cross"), (DecorKind.Studs, "Studs"));
        if (s.Decor is DecorKind.None)
            return;
        if (s.Decor is not DecorKind.Whipstitch)
            Slide("Size", ref s.DecorSize, 1, 20, "%.1f mm", Fresh.DecorSize);
        Slide("Gap", ref s.DecorGap, 0.5f, 30, "%.1f mm", Fresh.DecorGap);
        if (s.Decor is not DecorKind.Studs)
            Slide("Thread", ref s.DecorThickness, 0.4f, 5, "%.1f mm", Fresh.DecorThickness);
        Slide(s.Decor is DecorKind.Whipstitch ? "Length" : "From the edge", ref s.DecorDistance, 1, 30, "%.1f mm", Fresh.DecorDistance);
        Look(s.DecorLook);
    }

    private void Ribbon(HoleStyle s)
    {
        if (Tiles(s, ref s.Ribbon, (x, v) => x.Tie(v), (BowKind.None, "None"), (BowKind.Small, "Small bow"), (BowKind.Big, "Big bow")))
            s.Tie(s.Ribbon);
        if (s.Ribbon is BowKind.None)
            return;
        var big = s.Ribbon is BowKind.Big;
        if (big)
            Slide("Size", ref s.BowSize, 10, 36, "%.1f cm", 18);
        else
            Slide("Size", ref s.BowSize, 3, 12, "%.1f cm", 7);
        Slide("Fullness", ref s.BowFullness, 0.5f, 1.6f, "%.2f", 1, "How wide and puffy the loops are.");
        Title("Loose ends");
        Slide("Length", ref s.BowTails, 0, 30, s.BowTails <= 0 ? "None" : "%.1f cm", big ? 15 : 5, "0 leaves them out.");
        if (s.BowTails > 0)
            Slide("Spread", ref s.BowSpread, 0, 90, "%.0f°", big ? 38 : 62, "Higher keeps them further away from your tail.");
        Title("Position");
        var follow = !s.BowFree;
        if (Switch("Follow the hole", ref follow, "Off, the bow has a place of its own and stays there when you move the hole."))
        {
            if (follow)
                (s.BowFree, s.BowUp, s.BowRight, _changed) = (false, 0, 0, true);
            else
            {
                MoveBow(s, BowAt(s));
            }
        }
        if (follow)
        {
            Slide("Around the hole", ref s.BowAround, -180, 180, "%.0f°", 0, "0 is on top, 90 is right, 180 is below.");
            Slide("Distance", ref s.BowDistance, -20, 60, "%.0f mm", Fresh.BowDistance);
        }
        else
        {
            Faint("Move it with the picture and the sliders beside it.");
        }
        Slide("Turn", ref s.BowTurn, -180, 180, "%.0f°", 0);
        Look(s.BowLook);
        ImGui.Dummy(new Vector2(0, 2 * _u));
        Faint("When your top and bottoms both have a hole, only the outer one gets the border and bow.");
    }

    private void Look(Look look)
    {
        Title("Material");
        SettingSwitch("Same as the cloth", ref look.LikeCloth, "Uses the texture and dyes of the cloth around the hole.");
        if (look.LikeCloth)
            return;
        _changed |= Segments("finish", ref look.Finish, (Finish.Fabric, "Fabric"), (Finish.Leather, "Leather"), (Finish.Metal, "Metal"), (Finish.Glowing, "Glow"));
        Swatches(look);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Any colour");
        ImGui.SameLine(130 * _u);
        ImGui.SetNextItemWidth(-1);
        _changed |= ImGui.ColorEdit3("##colour", ref look.Color, ImGuiColorEditFlags.DisplayHex);
    }

    private static readonly (string Name, Vector3 Color)[] Metals =
    [
        ("Gold", new(0.92f, 0.71f, 0.30f)), ("Rose gold", new(0.91f, 0.60f, 0.53f)), ("Silver", new(0.84f, 0.85f, 0.88f)), ("Steel", new(0.52f, 0.55f, 0.60f)),
        ("Bronze", new(0.60f, 0.42f, 0.23f)), ("Copper", new(0.82f, 0.46f, 0.31f)), ("Black", new(0.07f, 0.07f, 0.08f)), ("White", new(0.97f, 0.97f, 0.97f)),
    ];
    private static readonly (string Name, Vector3 Color)[] Cloths =
    [
        ("White", new(0.95f, 0.95f, 0.95f)), ("Cream", new(0.90f, 0.86f, 0.75f)), ("Black", new(0.08f, 0.08f, 0.09f)), ("Red", new(0.75f, 0.12f, 0.20f)),
        ("Pink", new(0.95f, 0.62f, 0.72f)), ("Navy", new(0.15f, 0.20f, 0.42f)), ("Lilac", new(0.68f, 0.57f, 0.85f)), ("Brown", new(0.42f, 0.27f, 0.17f)),
    ];

    /// <summary> Common colours to click on. </summary>
    private void Swatches(Look look)
    {
        var draw = ImGui.GetWindowDrawList();
        var metal = look.Finish is Finish.Metal;
        var list = metal ? Metals : Cloths;
        var gap = 7 * _u;
        var d = MathF.Min(30 * _u, (ImGui.GetContentRegionAvail().X - gap * (list.Length - 1)) / list.Length);
        var chosen = "";
        for (var i = 0; i < list.Length; ++i)
        {
            var (name, c) = list[i];
            if (i > 0)
                ImGui.SameLine(0, gap);
            var at = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"swatch{i}", new Vector2(d)))
                (look.Color, _changed) = (c, true);
            Tip(name);
            var on = Vector3.Distance(look.Color, c) < 0.01f;
            if (on)
                chosen = name;
            var mid = at + new Vector2(d / 2);
            if (on || ImGui.IsItemHovered())
                draw.AddCircle(mid, d / 2, C(on ? Accent : Dim), 0, 2 * _u);
            var r = d / 2 - 4 * _u;
            draw.AddCircleFilled(mid, r + 1, C(new Vector4(c * 0.45f + new Vector3(0.12f), 1)));
            draw.AddCircleFilled(mid, r, C(new Vector4(c, 1)));
            if (metal)
                draw.AddCircleFilled(mid - new Vector2(r * 0.28f), r * 0.38f, C(new Vector4(Vector3.Lerp(c, Vector3.One, 0.55f), 0.75f)));
        }
        Faint(chosen.Length > 0 ? chosen : "Own colour");
    }

    private void Options()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12) * _u);
        if (ImGui.BeginChild("options", new Vector2(0, -_foot), true))
        {
            Title("When to make holes");
            // This doesn't change how anything looks, so nothing has to be made again.
            if (Switch("Also when I change mods in Penumbra", ref config.FollowMods, "Off, holes are only made when you change gear or settings."))
                host.Save();
            if (Switch("Redraw my character if the game doesn't show the hole", ref config.AllowRedraw))
                host.Save();
            Title("Other players");
            _now |= Switch("Let players I'm paired with see it", ref config.Share, "Keeps the changed models in Penumbra's mod folder, where Lightless Sync and Sundouleia look for files.");
            if (host.SharingProblem.Length > 0)
                ImGui.TextColored(Warn, host.SharingProblem);
            Title("Pieces with their own settings");
            if (_draft.Pieces.Count == 0)
                Faint("None yet. Add one in \"This top\" or \"These bottoms\".");
            foreach (var key in _draft.Pieces.Keys.Order().ToList())
            {
                ImGui.PushID(key);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(key);
                ImGui.SameLine(130 * _u);
                if (ImGui.Button("Remove"))
                {
                    _draft.Pieces.Remove(key);
                    _changed = true;
                }
                ImGui.PopID();
            }
            Title("Something wrong?");
            if (ImGui.Button("Copy report"))
                ImGui.SetClipboardText(host.Report());
            Tip("Technical details to send along with a question. Contains file names, not your character's name.");
            ImGui.SameLine();
            if (ImGui.Button("Save outfit files"))
            {
                try { _saved = host.SaveOutfit(); ImGui.SetClipboardText(_saved); }
                catch (Exception e) { _saved = e.Message; }
            }
            Tip("Puts the models of what you're wearing into one zip, so that a problem with this outfit can be looked into.");
            if (_saved.Length > 0)
                Faint(_saved + "\nThis path was copied, too.");
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }
}
