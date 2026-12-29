using System.Diagnostics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using TailTailor.Core;

namespace TailTailor;

/// <summary> Notices when a top or bottoms are put on, has the hole made in the background and shows the result. </summary>
public sealed class Tailor : IDisposable
{
    public readonly record struct Outfit(int Slot, uint Equipped, uint Other, ushort Race, byte Tail);

    /// <summary> One piece of gear and what was made of it. </summary>
    public sealed class Piece
    {
        public required Outfit Outfit;
        public bool Waiting;
        public string GamePath = "";
        /// <summary> The changed model, or null to show the original. </summary>
        public string? Model;
        public Dictionary<string, string> Files = [];
        public string Note = "";
        public bool Problem;
        public long Ms;
        /// <summary> The hole with the border, if it's on this piece. </summary>
        public Hole? Hole;
        // Counts up while waiting for the game to show Model, or the original when it is null.
        public int WaitFrames = -1;
        public int Tries;
    }

    private const int Remembered = 12;
    private const string Hidden = "Hidden by another piece";
    public static readonly int[] Slots = [1, 3];

    private readonly Config _config;
    private readonly Game _game;
    private readonly IFramework _framework;
    private readonly IObjectTable _objects;
    private readonly IClientState _client;
    private readonly ICondition _condition;
    private readonly IPluginLog _log;
    private readonly Store _store;
    private readonly string _folder;
    private readonly ICallGateSubscriber<object?> _penumbraStarted;
    private readonly ICallGateSubscriber<int, Guid, string, bool, object?> _modChanged;

    private readonly Dictionary<int, Piece> _worn = [];
    // Outfits worn before, oldest first. Their files stay in place, so putting them on again shows the hole right away.
    private readonly List<Piece> _known = [];
    // Files behind gear that this plugin has replaced since. Asking Penumbra again would only give back the changed one.
    private readonly Dictionary<string, string> _originals = new(StringComparer.OrdinalIgnoreCase);
    // Shapes that were on. A changed model can lose some of their names, and then nothing on screen tells any more.
    private readonly Dictionary<string, HashSet<string>> _shapes = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _published = [];
    private Task<List<(Piece Piece, Result Result)>>? _job;
    private int _frame;
    private DateTime _changed = DateTime.UtcNow, _notBefore;
    private DateTime? _settingsAt, _redoAt;
    private bool _backAt;
    private volatile bool _penumbraRestarted, _modsChanged;

    // Settings that are being tried on, and what was made with the applied ones, to go back to without making it again.
    private Looks? _trial;
    private List<Piece> _applied = [];

    public bool Trying => _trial != null;

    private HoleStyle Look(int slot, uint equipped) => (_trial ?? _config.Looks).For(slot, equipped);

    private bool Wants(int slot, uint equipped) => _config.Enabled && (slot == 1 ? _config.Tops : _config.Bottoms) && Look(slot, equipped).Enabled;

    public string LastError { get; private set; } = "";
    public string SharingProblem => _config.Share ? _store.Problem : "";
    /// <summary> The hole that was made last, for the picture to match. </summary>
    public Hole? Seen { get; private set; }
    public Piece? Worn(int slot) => _worn.GetValueOrDefault(slot);

    private sealed record Result(string? Model, Dictionary<string, string> Files, string Note, bool Problem, long Ms, Hole? Hole = null);
    private sealed record Work(Piece Piece, Game.Source Source, HoleStyle Style, (string Path, ushort Race, HashSet<string> Shapes)? Neighbor, Rival? Rival, string? Mods);
    /// <summary> The other piece, if it gets a hole too, to find out which of them is on the outside. </summary>
    private sealed record Rival(Game.Source Source, HoleStyle Style);

    public Tailor(Config config, Game game, IFramework framework, IObjectTable objects, IClientState client, ICondition condition, IPluginLog log, string folder)
    {
        (_config, _game, _framework, _objects, _client, _condition, _log) = (config, game, framework, objects, client, condition, log);
        _folder = folder;
        _store = new Store(Path.Combine(folder, "cache"), m => log.Verbose(m));
        framework.Update += Tick;
        client.Logout += LoggedOut;
        _penumbraStarted = Plugin.Interface.GetIpcSubscriber<object?>("Penumbra.Initialized");
        _penumbraStarted.Subscribe(PenumbraStarted);
        _modChanged = Plugin.Interface.GetIpcSubscriber<int, Guid, string, bool, object?>("Penumbra.ModSettingChanged.V5");
        _modChanged.Subscribe(ModChanged);
    }

    private void PenumbraStarted() => _penumbraRestarted = true;

    // Number 6 is a temporary mod, which is what this plugin itself and Clothing Damage add.
    private void ModChanged(int kind, Guid _, string __, bool ___)
    {
        if (kind != 6 && _config.FollowMods)
            _modsChanged = true;
    }

    private void LoggedOut(int _, int __)
    {
        _worn.Clear();
        _applied.Clear();
        _known.Clear();
        _originals.Clear();
        try { Publish(); }
        catch (Exception e) { _log.Verbose($"Could not clean up on logout: {e.Message}"); }
    }

    /// <summary> Make everything again a moment after the last change, so that dragging a slider doesn't do it a hundred times. </summary>
    public void SettingsChanged() => _settingsAt = DateTime.UtcNow.AddSeconds(0.5);

    /// <summary>
    /// Show a draft on the character. Its files are kept out of Penumbra's mod folder, which is the only place sync plugins
    /// take files from, so nothing is uploaded while someone is still trying things.
    /// </summary>
    public void TryOn(Looks draft)
    {
        // Right after going back, what was made before is still waiting to be used again.
        if (_trial == null && !_backAt)
            _applied = [.._known];
        _backAt = false;
        _trial = draft;
        // Called for every step of a slider, so wait until it rests.
        _settingsAt = DateTime.UtcNow.AddSeconds(0.4);
    }

    /// <summary> Go back to the applied settings, with the very files that were used before. </summary>
    public void StopTrying()
    {
        if (_trial == null)
            return;
        _trial = null;
        _settingsAt = null;
        _backAt = true;
    }

    /// <summary> The draft became the applied settings. </summary>
    public void Applied()
    {
        (_trial, _applied, _backAt) = (null, [], false);
        _settingsAt = DateTime.UtcNow;
    }

    /// <summary> Forget everything, including which files belong to the gear. For when its mod was changed. </summary>
    public void Redo() => _redoAt = DateTime.UtcNow;

    private void Fail(string where, Exception e)
    {
        LastError = $"{where}: {e.Message}";
        _log.Error(e, where);
    }

    private void Tick(IFramework _)
    {
        try
        {
            ++_frame;
            if (_job is { IsCompleted: true } done)
            {
                _job = null;
                if (done.IsCompletedSuccessfully)
                    Finish(done.Result);
                else if (done.Exception != null)
                    Fail("Making the hole failed", done.Exception.GetBaseException());
            }
            // Between changes of clothes this is all that happens: two numbers are compared a few times each second.
            if (_frame % 10 != 0 && _worn.Values.All(p => p is { Waiting: false, WaitFrames: < 0 }))
                return;
            if (_objects.LocalPlayer is not { } player || !_client.IsLoggedIn || !Game.Ready(player.Address))
            {
                _changed = DateTime.UtcNow;
                return;
            }
            WatchRequests();
            WatchGear(player.Address);
            WatchReload(player.Address);
            if (_job == null && DateTime.UtcNow > _notBefore && _worn.Values.Any(p => p.Waiting) && Settled(player.Address))
                Start();
        }
        catch (Exception e)
        {
            Fail("Update failed", e);
            foreach (var p in _worn.Values.Where(p => p.Waiting))
                (p.Waiting, p.Problem, p.Note) = (false, true, e.Message);
        }
    }

    private void WatchRequests()
    {
        if (_penumbraRestarted)
        {
            _penumbraRestarted = false;
            _published = [];
            _redoAt = DateTime.UtcNow;
        }
        if (_modsChanged)
        {
            _modsChanged = false;
            _redoAt = DateTime.UtcNow.AddSeconds(1);
        }
        // Results of a job that is still running would be out of date.
        if (_job != null)
            return;
        if (_redoAt is { } r && DateTime.UtcNow >= r)
        {
            _redoAt = _settingsAt = null;
            LastError = "";
            _known.Clear();
            _applied.Clear();
            _backAt = false;
            _originals.Clear();
            _shapes.Clear();
            foreach (var slot in _worn.Keys.ToList())
                _worn[slot] = new Piece { Outfit = _worn[slot].Outfit, Waiting = true, WaitFrames = _worn[slot].Model != null ? 0 : -1 };
            Publish();
        }
        else if (_backAt)
        {
            _backAt = false;
            LastError = "";
            _known.Clear();
            _known.AddRange(_applied);
            _applied = [];
            foreach (var slot in _worn.Keys.ToList())
            {
                var now = _worn[slot];
                var piece = _known.FirstOrDefault(p => p.Outfit with { Other = 0 } == now.Outfit with { Other = 0 } && (p.Outfit.Other == now.Outfit.Other || p.Outfit.Other == 0 || now.Outfit.Other == 0))
                 ?? new Piece { Outfit = now.Outfit, Waiting = true, GamePath = now.GamePath, Model = now.Model, Files = now.Files };
                piece.WaitFrames = 0;
                _worn[slot] = piece;
            }
            Publish();
        }
        else if (_settingsAt is { } s && DateTime.UtcNow >= s)
        {
            _settingsAt = null;
            LastError = "";
            _known.Clear();
            // The old version stays on until the new one is ready.
            foreach (var slot in _worn.Keys.ToList())
                _worn[slot] = new Piece { Outfit = _worn[slot].Outfit, Waiting = true, GamePath = _worn[slot].GamePath, Model = _worn[slot].Model, Files = _worn[slot].Files };
        }
    }

    private void WatchGear(nint player)
    {
        var (race, tail) = (Game.Race(player), Game.TailShape(player));
        var changed = false;
        foreach (var slot in Slots)
        {
            var equipped = Game.Equipped(player, slot);
            // Each depends on the other: which one gets the border, and how close they lie together.
            var outfit = new Outfit(slot, equipped, Game.Equipped(player, 4 - slot), race, tail);
            if (_worn.TryGetValue(slot, out var now) && now.Outfit == outfit)
                continue;
            _changed = DateTime.UtcNow;
            changed = true;
            var had = now?.Model != null;
            var piece = _known.FirstOrDefault(p => p.Outfit == outfit);
            if (piece != null)
            {
                _known.Remove(piece);
                _known.Add(piece);
            }
            else
            {
                piece = new Piece { Outfit = outfit, Waiting = true };
                // Only the other piece changed, so the hole made before still fits until there is a better one.
                if (now != null && now.Outfit with { Other = outfit.Other } == outfit)
                    (piece.GamePath, piece.Model, piece.Files) = (now.GamePath, now.Model, now.Files);
            }
            piece.WaitFrames = piece.Model != null || had ? 0 : -1;
            _worn[slot] = piece;
        }
        if (!changed)
            return;
        _notBefore = default;
        // A coat that was taken off may have been hiding this one.
        foreach (var p in _worn.Values.Where(p => p.Note == Hidden))
            (p.Waiting, p.Note) = (true, "");
        Publish();
    }

    /// <summary> While clothes are being changed, the game and Penumbra can still report the old model for the new gear. </summary>
    private bool Settled(nint player)
    {
        if (_worn.Values.Any(p => p is { Waiting: true, Model: null, WaitFrames: >= 0 and < 240 }))
            return false;
        var since = DateTime.UtcNow - _changed;
        // Don't wait long for a model that never arrives.
        return since > TimeSpan.FromSeconds(0.4) && (!Game.Loading(player) || since > TimeSpan.FromSeconds(3));
    }

    private Game.Source Remember(Game.Source s)
    {
        var on = s.Shapes.On.ToHashSet();
        if (_shapes.GetValueOrDefault(s.GamePath) is { } before && _store.Owns(s.ActualPath))
            on.UnionWith(before.Where(n => !s.Shapes.All.Contains(n)));
        _shapes[s.GamePath] = on;
        return s with { Shapes = s.Shapes with { On = on } };
    }

    /// <summary> The file this gear had before any plugin changed it. Null if there is no way to know. </summary>
    private string? Original(Game.Source s)
    {
        if (!_store.Owns(s.ActualPath) && !Game.FromClothingDamage(s.ActualPath))
            return _originals[s.GamePath] = s.ActualPath;
        return _originals.GetValueOrDefault(s.GamePath);
    }

    private void Start()
    {
        List<Work> work = [];
        var mods = _config.Share && !Trying ? _game.ModFolder : null;
        foreach (var piece in _worn.Values.Where(p => p.Waiting).ToList())
        {
            var (slot, equipped) = (piece.Outfit.Slot, piece.Outfit.Equipped);
            if (!Wants(slot, equipped) || (equipped & 0xFFFF) == 0)
            {
                Settle(piece, new Result(null, [], (equipped & 0xFFFF) == 0 ? "Nothing worn here" : "Switched off", false, 0));
                continue;
            }
            if (_game.Find(slot) is not { } found)
            {
                Settle(piece, new Result(null, [], Hidden, false, 0));
                continue;
            }
            var source = Remember(found);
            if (Original(source) is not { } original)
            {
                if (Game.FromClothingDamage(source.ActualPath))
                {
                    piece.Note = "Torn by Clothing Damage. The hole comes once it's repaired.";
                    _notBefore = DateTime.UtcNow.AddSeconds(3);
                }
                else if (++piece.Tries < 5)
                {
                    // A version from before is still in the way.
                    (piece.Model, piece.Files) = (null, []);
                    _known.RemoveAll(k => k.GamePath == source.GamePath);
                    Publish();
                    _notBefore = DateTime.UtcNow.AddSeconds(0.5);
                }
                else
                {
                    Settle(piece, new Result(null, [], "The original model could not be found. Try the Redo button.", true, 0));
                }
                continue;
            }
            piece.GamePath = source.GamePath;
            (string, ushort, HashSet<string>)? neighbor = null;
            Rival? rival = null;
            var style = Look(slot, equipped);
            if ((piece.Outfit.Other & 0xFFFF) != 0 && _game.Find(4 - slot) is { } beside && Original(beside) is { } path)
            {
                var other = Remember(beside);
                neighbor = (path, other.Race.Gear, other.Shapes.On);
                if (Wants(4 - slot, piece.Outfit.Other))
                    rival = new Rival(other with { ActualPath = path }, Look(4 - slot, piece.Outfit.Other).Clone());
            }
            work.Add(new Work(piece, source with { ActualPath = original }, style.Clone(), neighbor, rival, mods));
        }
        Publish();
        if (work.Count > 0)
            _job = Task.Run(() => work.Select(w => (w.Piece, Make(w))).ToList());
    }

    /// <summary> Runs in the background. </summary>
    private Result Make(Work w)
    {
        var watch = Stopwatch.StartNew();
        Result None(string why, bool problem = false) => new(null, [], why, problem, watch.ElapsedMilliseconds);
        try
        {
            var s = w.Source;
            var tail = FindTail(s, w.Style);
            if (tail == null)
                return None("Could not tell where a tail would be", true);

            var garment = new Garment(_game.Load(s.ActualPath), s.Hidden, null, s.Shapes.On, tail.Root);
            if (garment.HasTrims)
                return None("This already has a border from before. Press Redo.", true);
            if (!garment.HasCloth)
                return None("There is no cloth on this piece");
            var holes = garment.Holes(tail, w.Style);
            var (covered, bow, beside) = Arrange(w, holes);
            if (holes.Count == 0 && bow == null)
                return None(tail.Real ? "Your tail doesn't go through this piece" : "There is no cloth at the lower back");

            var name = Game.SlotNames[w.Piece.Outfit.Slot];
            Dictionary<string, string> files = [];
            string New(string type, byte[] data)
            {
                var file = _store.NewFile(name, w.Mods, type);
                File.WriteAllBytes(file, data);
                return file;
            }

            // Without a hole of its own, this piece only carries the bow.
            var bare = covered || holes.Count == 0;
            var edgeOwn = !bare && w.Style is { Edge: not EdgeKind.None, EdgeLook.LikeCloth: false };
            var decorOwn = !bare && w.Style is { Decor: not DecorKind.None, DecorLook.LikeCloth: false };
            var bowOwn = bow is { Style.BowLook.LikeCloth: false };
            var materials = edgeOwn || decorOwn || bowOwn ? Materials() : null;
            var isTop = w.Piece.Outfit.Slot == 1;
            var neighbor = w.Neighbor is { } u ? new BodySource(_game.Load(u.Path), _game.ReshapeFor(s, u.Race), u.Shapes) : null;
            var made = garment.Build(holes, w.Style, s.Bodies.Select(b => new BodySource(_game.Load(b.Path), _game.ReshapeFor(s, b.Race))).ToList(),
                isTop ? neighbor : null, materials, covered, isTop ? null : neighbor, bow, beside);
            var model = New("mdl", made.Model);
            files[s.GamePath] = model;
            var note = holes.Count == 0 ? "Carries the bow" : holes.Count == 1 ? "Hole made" : $"{holes.Count} holes made, one for each layer";
            if (holes.Count > 0 && !tail.Real && w.Style.Place is Place.Tail)
                note += " at the lower back, because no tail was found. Start from \"Lower back\" to set its size";
            if (covered)
                note += ", plain because the piece over it has the border";
            if (!covered && holes.Count > 0 && bow == null && w.Style.Ribbon is not BowKind.None)
                note += ". The bow is on the other piece";
            if ((edgeOwn || decorOwn || bowOwn) && !made.Colored)
                note += ". This gear's material can't be recoloured, so the border looks like the cloth";
            return new Result(model, files, note, false, watch.ElapsedMilliseconds, bare ? null : holes[^1]);

            TrimMaterials? Materials()
            {
                foreach (var material in garment.MaterialsNear(bare ? garment.BowCenter(bow!) : holes[^1].Frame.Center))
                {
                    var plain = material[(material.LastIndexOf('/') + 1)..];
                    var (path, file) = s.Materials.FirstOrDefault(m => m.Key.EndsWith("/" + plain, StringComparison.OrdinalIgnoreCase));
                    if (path == null || !path.Contains("/material/"))
                        continue;
                    try
                    {
                        var data = _game.Load(file);
                        var white = path[..path.IndexOf("/material/", StringComparison.Ordinal)] + "/texture/tailtailor_white.tex";
                        if (Material.Colored(data, w.Style.EdgeLook, white) is not { } edge || Material.Colored(data, w.Style.DecorLook, white) is not { } decor || Material.Colored(data, (bow?.Style ?? w.Style).BowLook, white) is not { } ribbon)
                            continue;
                        string Own(string end) => plain[..^".mtrl".Length] + end + ".mtrl";
                        var folder = path[..(path.LastIndexOf('/') + 1)];
                        var before = material[..^plain.Length];
                        if (edgeOwn)
                            files[folder + Own("_tta")] = New("mtrl", edge.File);
                        if (decorOwn)
                            files[folder + Own("_ttb")] = New("mtrl", decor.File);
                        if (bowOwn)
                            files[folder + Own("_ttc")] = New("mtrl", ribbon.File);
                        if (edge.UsesWhite)
                            files[white] = New("tex", Material.White());
                        return new TrimMaterials(material, edgeOwn ? before + Own("_tta") : null, decorOwn ? before + Own("_ttb") : null,
                            bowOwn ? before + Own("_ttc") : null);
                    }
                    catch (Exception e)
                    {
                        _log.Warning(e, $"Could not make a border material from {file}");
                    }
                }
                return null;
            }
        }
        catch (Exception e)
        {
            _log.Error(e, $"Making a hole in {Game.SlotNames[w.Piece.Outfit.Slot]} failed");
            return None(e.Message, true);
        }
    }

    private Tail? FindTail(Game.Source s, HoleStyle style)
    {
        var hips = s.Hips != null ? Tail.FromHips(_game.Load(s.Hips.Path), _game.ReshapeFor(s, s.Hips.Race)) : null;
        if (style.Place is Place.Tail && s.Tail != null)
            try { return Tail.FromModel(_game.Load(s.Tail.Path), _game.ReshapeFor(s, s.Tail.Race), hips) ?? hips; }
            catch (Exception e) { _log.Warning(e, "Could not read the tail, so the lower back is used"); }
        return hips;
    }

    /// <summary>
    /// Whether the other piece is worn over this one at the tail, and whether the bow goes on this one. Shirts can be tucked in, so
    /// the outer one isn't always the top. Both pieces work this out in the same way, in the shape of the top, so that they agree.
    /// </summary>
    private (bool Covered, BowOn? Bow, Bvh? Beside) Arrange(Work w, List<Hole> own)
    {
        var alone = own.Count > 0 && w.Style.Ribbon is not BowKind.None ? new BowOn(w.Style, own[^1]) : null;
        if (w.Rival == null)
            return (false, alone, null);
        var isTop = w.Piece.Outfit.Slot == 1;
        try
        {
            (Garment Garment, List<Hole> Holes) In(Game.Source shape, Game.Source gear, HoleStyle style)
            {
                var tail = FindTail(shape, style) ?? throw new InvalidOperationException("No tail or hips.");
                var g = new Garment(_game.Load(gear.ActualPath), gear.Hidden, _game.ReshapeFor(shape, gear.Race.Gear), gear.Shapes.On, tail.Root);
                return (g, g.HasCloth ? g.Holes(tail, style) : []);
            }
            var (top, legs) = isTop ? ((w.Source, w.Style), (w.Rival.Source, w.Rival.Style)) : ((w.Rival.Source, w.Rival.Style), (w.Source, w.Style));
            var a = In(top.Source, top.Source, top.Style);
            var b = In(top.Source, legs.Source, legs.Style);
            var pair = Pair.Compare(a.Garment, a.Holes, top.Style, b.Garment, b.Holes, legs.Style);
            // The other piece in the shape of this one, for the bow to lie on.
            var other = isTop ? b : In(w.Source, w.Rival.Source, w.Rival.Style);
            var covered = own.Count > 0 && pair.TopOutside != isTop;
            if (pair.BowOnTop != isTop)
                return (covered, null, null);
            if (pair.TopOutside == isTop && own.Count > 0)
                return (covered, alone, other.Garment.Visible);
            if (other.Holes.Count == 0)
                return (covered, null, null);
            // The hole with the border is in the other piece, so its settings count.
            var style = w.Rival.Style.Clone();
            var to = (pair.At - other.Holes[^1].BowStart) * 100;
            (style.BowFree, style.BowRight, style.BowUp) = (true, to.X, to.Y);
            return (covered, new BowOn(style, other.Holes[^1]), other.Garment.Visible);
        }
        catch (Exception e)
        {
            _log.Warning(e, "Could not compare top and bottoms, so the top counts as the outer one");
            return (!isTop, isTop ? alone : null, null);
        }
    }

    private void Settle(Piece piece, Result r)
    {
        var had = piece.Model;
        (piece.Waiting, piece.Model, piece.Files, piece.Note, piece.Problem, piece.Ms, piece.Hole) = (false, r.Model, r.Files, r.Note, r.Problem, r.Ms, r.Hole);
        if (r.Hole != null)
            Seen = r.Hole;
        if (had != r.Model)
            piece.WaitFrames = 0;
        // Problems aren't remembered, so that putting the piece on again gives it another try.
        if (r.Problem || r.Note == Hidden || _known.Contains(piece))
            return;
        _known.Add(piece);
        while (_known.Count > Remembered && _known.FirstOrDefault(k => !_worn.ContainsValue(k)) is { } old)
            _known.Remove(old);
    }

    private void Finish(List<(Piece Piece, Result Result)> made)
    {
        // Gear that was taken off in the meantime is kept too, for when it's put on again.
        foreach (var (piece, result) in made)
            Settle(piece, result);
        Publish();
    }

    /// <summary> Tell Penumbra which files to use, if that has changed. </summary>
    private void Publish()
    {
        Dictionary<string, string> files = [];
        foreach (var p in _known.Where(k => !_worn.ContainsValue(k)))
            foreach (var (game, file) in p.Files)
                files[game] = file;
        // What is worn right now decides.
        foreach (var p in _worn.Values)
        {
            if (p.Model == null && p.GamePath.Length > 0)
                files.Remove(p.GamePath);
            foreach (var (game, file) in p.Files)
                files[game] = file;
        }
        if (files.Count == _published.Count && files.All(f => _published.GetValueOrDefault(f.Key) == f.Value))
            return;
        if (files.Count > 0)
            _game.Apply(files);
        else
            _game.Remove();
        _published = files;
    }

    private void WatchReload(nint player)
    {
        // Penumbra needs a few frames to update before the game can pick up a new model.
        const int settle = 6, retry = 45, giveUp = 240;
        foreach (var (slot, p) in _worn)
        {
            if (p.WaitFrames < 0)
                continue;
            var loaded = Game.LoadedModel(player, slot).Replace('\\', '/');
            var good = p.Model != null ? loaded.Contains(Path.GetFileName(p.Model), StringComparison.OrdinalIgnoreCase) : !_store.Owns(loaded);
            // Clothing Damage shows its own version on top. Trying to get rid of that would only make both reload forever.
            if (good || Game.FromClothingDamage(loaded))
            {
                if (p.WaitFrames > 40)
                    _game.Announce();
                p.WaitFrames = -1;
                _store.CleanUp(_known.Concat(_applied).Concat(_worn.Values).SelectMany(k => k.Files.Values).ToHashSet(StringComparer.OrdinalIgnoreCase));
                continue;
            }
            if (++p.WaitFrames is settle or retry)
            {
                Game.ReloadSlot(player, slot);
            }
            else if (p.WaitFrames >= giveUp)
            {
                p.WaitFrames = giveUp;
                if (_config.AllowRedraw && !_condition[ConditionFlag.InCombat])
                {
                    _game.Redraw();
                    p.WaitFrames = -1;
                }
            }
        }
    }

    public string Status(int slot)
        => Worn(slot) is not { } p ? "Waiting for your character"
            : p.Waiting ? p.Note.Length > 0 ? p.Note : _job != null ? "Sewing..." : "Waiting for your clothes to finish loading"
            : p.WaitFrames >= 0 ? "Waiting for the game to show it" : p.Note;

    /// <summary> Copy the files of what is worn into one zip, to look into a problem with exactly this outfit. Returns where it is. </summary>
    public string SaveOutfit()
    {
        var to = Path.Combine(_folder, "outfit.zip");
        File.Delete(to + ".new");
        using var zip = System.IO.Compression.ZipFile.Open(to + ".new", System.IO.Compression.ZipArchiveMode.Create);
        var notes = new List<string> { Report(), "" };
        void Add(string name, string path)
        {
            try
            {
                var data = _game.Load(path);
                using var e = zip.CreateEntry(name).Open();
                e.Write(data);
            }
            catch (Exception e) { notes.Add($"{name}: {e.Message}"); }
        }
        foreach (var slot in Slots)
        {
            if (_game.Find(slot) is not { } s)
                continue;
            var name = Game.SlotNames[slot];
            notes.Add($"{name}: gear race {s.Race.Gear:D4}, wearer {s.Race.Wearer:D4}, hidden [{string.Join(" ", s.Hidden)}], shapes on [{string.Join(" ", Remember(s).Shapes.On)}]");
            Add($"{name}.mdl", Original(s) ?? s.ActualPath);
            if (Worn(slot)?.Model is { } made)
                Add($"{name}_changed.mdl", made);
            foreach (var (b, i) in s.Bodies.Select((b, i) => (b, i)))
                Add($"{name}_body{i}_c{b.Race:D4}.mdl", b.Path);
            if (slot == 1 || Worn(1)?.Model == null)
            {
                if (s.Tail != null)
                    Add($"tail_c{s.Tail.Race:D4}.mdl", s.Tail.Path);
                if (s.Hips != null)
                    Add($"hips_c{s.Hips.Race:D4}.mdl", s.Hips.Path);
                Add("human.pbd", s.RaceTable);
                notes.Add("bones " + string.Join(" ", s.Bones.Select(b => $"{b.Key}<{b.Value}")));
            }
        }
        notes.Add(Newtonsoft.Json.JsonConvert.SerializeObject((_trial ?? _config.Looks).Default));
        using (var e = new StreamWriter(zip.CreateEntry("notes.txt").Open()))
            e.Write(string.Join("\n", notes));
        zip.Dispose();
        File.Move(to + ".new", to, true);
        return to;
    }

    public string Report()
    {
        List<string> lines = [$"Tail Tailor {typeof(Tailor).Assembly.GetName().Version}, Penumbra {_game.PenumbraVersion()?.ToString() ?? "not running"}, sync plugins: {(_game.SyncPlugins is { Length: > 0 } s ? s : "none")}, last error: {(LastError.Length > 0 ? LastError : "none")}"];
        var player = _objects.LocalPlayer?.Address ?? 0;
        foreach (var slot in Slots)
        {
            if (Worn(slot) is not { } p)
                continue;
            lines.Add($"{Config.Key(slot, p.Outfit.Equipped)}: race {p.Outfit.Race:D4}, tail {p.Outfit.Tail}, {Status(slot)}, {p.Ms} ms, on screen: {Game.LoadedModel(player, slot)}");
            try
            {
                if (_game.Find(slot) is { } f)
                    lines.Add($"    {f.GamePath} | {Path.GetFileName(_originals.GetValueOrDefault(f.GamePath) ?? f.ActualPath)} | tail: {(f.Tail != null ? $"{Path.GetFileName(f.Tail.Path)} (c{f.Tail.Race:D4})" : "none")} | bodies: {string.Join(", ", f.Bodies.Select(b => $"{Path.GetFileName(b.Path)} (c{b.Race:D4})"))} | hidden: {string.Join(" ", f.Hidden)} | shapes: {string.Join(" ", f.Shapes.All.Select(n => f.Shapes.On.Contains(n) ? n + "*" : n))}");
                if (p.Hole is { } h)
                    lines.Add($"    root {h.Root}, hole {h.Frame.Center} facing {h.Frame.Normal}, offset {h.Offset}, tail {h.Natural}, reach {h.Outline.Reach:F3}");
            }
            catch (Exception e) { lines.Add($"    {e.Message}"); }
            lines.AddRange(p.Files.Select(f => $"    {f.Key} -> {Path.GetFileName(f.Value)}"));
        }
        return string.Join("\n", lines);
    }

    public void Dispose()
    {
        _framework.Update -= Tick;
        _client.Logout -= LoggedOut;
        _penumbraStarted.Unsubscribe(PenumbraStarted);
        _modChanged.Unsubscribe(ModChanged);
        _store.Dispose();
        if (_published.Count == 0)
            return;
        try
        {
            _game.Remove();
            _game.Redraw();
        }
        catch (Exception e)
        {
            _log.Warning(e, "Could not restore the gear while unloading");
        }
    }
}
