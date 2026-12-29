using System.Text.RegularExpressions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using TailTailor.Core;
using CsObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace TailTailor;

/// <summary> Everything that touches Penumbra or the game's own character. Call from the framework thread only. </summary>
public sealed partial class Game(IDalamudPluginInterface pi, IObjectTable objects, IDataManager data, IPluginLog log)
{
    public static readonly string[] SlotNames = ["Head", "Body", "Hands", "Legs", "Feet"];
    private static readonly string[] Suffix = ["met", "top", "glv", "dwn", "sho"];
    private const string Tag = "TailTailor";
    // Below Clothing Damage, which uses 9999. It then tears the gear that already has its hole, and its torn version is the one that shows.
    private const int Priority = 9000;
    private Guid _collection;

    [GeneratedRegex(@"^chara/equipment/e(\d{4})/model/c(\d{4})e\d{4}_(met|top|glv|dwn|sho)\.mdl$", RegexOptions.IgnoreCase)]
    private static partial Regex GearPath();

    [GeneratedRegex(@"^chara/human/c(\d{4})/obj/tail/t\d{4}/model/c\d{4}t\d{4}_til\.mdl$", RegexOptions.IgnoreCase)]
    private static partial Regex TailPath();

    /// <param name="Hidden"> Attributes that are switched off on this gear at the moment. </param>
    /// <param name="Shapes"> Which of its shapes are switched on. </param>
    /// <param name="Tail"> The tail model, if there is a tail. </param>
    /// <param name="Hips"> The bare hips, which tell where a tail would be. </param>
    /// <param name="Race"> The race and gender the gear was made for, and the one that wears it. </param>
    /// <param name="RaceTable"> The file that says how the game fits one to the other. </param>
    /// <param name="Materials"> Materials in use, from game path to file. </param>
    public sealed record Source(string GamePath, string ActualPath, List<BareModel> Bodies, HashSet<string> Hidden, Shapes Shapes, BareModel? Tail, BareModel? Hips,
        (ushort Gear, ushort Wearer) Race, string RaceTable, IReadOnlyDictionary<string, string> Bones, Dictionary<string, string> Materials);

    /// <param name="All"> Every shape of the model on screen, on or off. </param>
    public sealed record Shapes(HashSet<string> On, HashSet<string> All);

    /// <param name="Race"> The race and gender this body model was made for. </param>
    public sealed record BareModel(string Path, ushort Race);

    public static uint Equipped(nint player, int slot)
    {
        unsafe
        {
            var h = GetHuman(player);
            return h == null ? 0 : h->EquipmentModels[slot].Id | (uint)h->EquipmentModels[slot].Variant << 16;
        }
    }

    private static unsafe Human* GetHuman(nint player)
    {
        if (player == 0)
            return null;
        var draw = ((CsObject*)player)->DrawObject;
        if (draw == null || draw->Object.GetObjectType() != ObjectType.CharacterBase)
            return null;
        var c = (CharacterBase*)draw;
        return c->GetModelType() == CharacterBase.ModelType.Human ? (Human*)c : null;
    }

    public static unsafe bool Ready(nint player)
    {
        var h = GetHuman(player);
        return h != null && ((CsObject*)player)->RenderFlags == 0;
    }

    public static unsafe ushort Race(nint player)
    {
        var h = GetHuman(player);
        return h == null ? (ushort)0 : h->RaceSexId;
    }

    /// <summary> Whether some of the character's models are still on their way in, so what is shown doesn't match what is worn. </summary>
    public static unsafe bool Loading(nint player)
    {
        var h = GetHuman(player);
        return h == null || h->HasModelInSlotLoaded != 0 || h->HasModelFilesInSlotLoaded != 0;
    }

    /// <summary> File the game has loaded in a slot right now. </summary>
    public static unsafe string LoadedModel(nint player, int slot)
    {
        var h = GetHuman(player);
        if (h == null || slot >= h->SlotCount || h->Models == null)
            return "";
        var m = h->Models[slot];
        return m == null || m->ModelResourceHandle == null ? "" : m->ModelResourceHandle->ResourceHandle.FileName.ToString();
    }

    /// <summary> Load one slot again. The old model stays visible until the new one is ready. </summary>
    public static unsafe void ReloadSlot(nint player, int slot)
    {
        var h = GetHuman(player);
        if (h == null)
            return;
        var model = h->EquipmentModels[slot];
        h->SetEquipmentSlotModel((uint)slot, &model);
    }

    public (int Breaking, int Features)? PenumbraVersion()
    {
        try { return pi.GetIpcSubscriber<(int, int)>("Penumbra.ApiVersion.V5").InvokeFunc(); }
        catch { return null; }
    }

    public bool GlamourerLoaded => pi.InstalledPlugins.Any(p => p is { InternalName: "Glamourer", IsLoaded: true });

    /// <summary> Penumbra's mod folder, or empty when it can't be found. </summary>
    public string ModFolder
    {
        get
        {
            try { return pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory").InvokeFunc() ?? ""; }
            catch { return ""; }
        }
    }

    /// <summary> Names of the running plugins that can show this character to others. </summary>
    public string SyncPlugins
        => string.Join(", ", pi.InstalledPlugins.Where(p => p.IsLoaded && SyncNames.Any(n => p.InternalName.Contains(n, StringComparison.OrdinalIgnoreCase))).Select(p => p.Name));

    private static readonly string[] SyncNames = ["Lightless", "Sundouleia"];

    /// <summary> Have Glamourer reapply the current look, which sync plugins take as a sign to check for changes. </summary>
    public void Announce()
    {
        if (!GlamourerLoaded || objects.LocalPlayer is not { } p)
            return;
        try { pi.GetIpcSubscriber<int, uint, ulong, int>("Glamourer.ReapplyState").InvokeFunc(p.ObjectIndex, 0, 0); }
        catch (Exception e) { log.Verbose($"Glamourer did not reapply: {e.Message}"); }
    }

    /// <summary> Which plugin's own file this is, if it isn't an ordinary one. </summary>
    public static bool FromClothingDamage(string path)
        => path.Contains("ClothingDamage", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(path);

    /// <summary> Find the files behind the gear in a slot, the bare body under it and the tail. Null if no such model is on screen. </summary>
    public Source? Find(int slot)
    {
        var player = objects.LocalPlayer ?? throw new InvalidOperationException("No character is loaded.");
        var paths = pi.GetIpcSubscriber<ushort[], Dictionary<string, HashSet<string>>?[]>("Penumbra.GetGameObjectResourcePaths.V5")
            .InvokeFunc([player.ObjectIndex])[0] ?? throw new InvalidOperationException("Penumbra has no files for your character.");
        var resolve = pi.GetIpcSubscriber<string, string>("Penumbra.ResolvePlayerPath");
        (string Game, string Actual, ushort Race)? gear = null;
        BareModel? tail = null;
        Dictionary<string, string> materials = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (actual, games) in paths)
            foreach (var game in games.Select(g => g.Replace('\\', '/')))
                if (game.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase))
                    materials.TryAdd(game, actual);
                else if (TailPath().Match(game) is { Success: true } t)
                    tail = new BareModel(actual, ushort.Parse(t.Groups[1].Value));
                else if (GearPath().Match(game) is { Success: true } m && m.Groups[3].Value.Equals(Suffix[slot], StringComparison.OrdinalIgnoreCase) && m.Groups[1].Value != "0000")
                    gear = (game, actual, ushort.Parse(m.Groups[2].Value));
        if (gear is not { } g)
            return null;
        var wearer = Race(player.Address);
        List<BareModel> bodies = [];
        foreach (var s in BodySlots(player.Address, slot))
            if (BodyFile(wearer, s) is { } b)
                bodies.Add(b);
        // The listed file is the one on screen, which can lag behind the gear. Ask which file belongs to this gear instead.
        var wanted = resolve.InvokeFunc(g.Game);
        return new Source(g.Game, string.IsNullOrEmpty(wanted) ? g.Actual : wanted, bodies, HiddenAttributes(player.Address, slot), ShapesOf(player.Address, slot), tail, BodyFile(wearer, 3),
            (g.Race, wearer), resolve.InvokeFunc("chara/xls/boneDeformer/human.pbd"), BoneParents(player.Address), materials);
    }

    /// <summary> Long coats and robes hide the slots below them, so those bodies are needed too. </summary>
    private static unsafe List<int> BodySlots(nint player, int slot)
    {
        List<int> r = slot == 0 ? [] : [slot];
        var h = GetHuman(player);
        if (h != null)
            foreach (var other in slot == 1 ? [2, 3, 4] : slot == 3 ? new[] { 4 } : [])
                if (h->Models[other] == null)
                    r.Add(other);
        return r;
    }

    private static unsafe Shapes ShapesOf(nint player, int slot)
    {
        Shapes r = new([], []);
        var h = GetHuman(player);
        if (h == null || h->Models[slot] == null || h->Models[slot]->ModelResourceHandle == null)
            return r;
        var model = h->Models[slot];
        foreach (var (name, index) in model->ModelResourceHandle->Shapes)
        {
            r.All.Add(name.ToString());
            if (index is >= 0 and < 32 && (model->EnabledShapeKeyIndexMask >> index & 1) != 0)
                r.On.Add(name.ToString());
        }
        return r;
    }

    /// <summary> Attributes of a slot's model that the game has switched off at the moment. </summary>
    private static unsafe HashSet<string> HiddenAttributes(nint player, int slot)
    {
        HashSet<string> r = [];
        var h = GetHuman(player);
        if (h == null || h->Models[slot] == null || h->Models[slot]->ModelResourceHandle == null)
            return r;
        var model = h->Models[slot];
        foreach (var (name, index) in model->ModelResourceHandle->Attributes)
            if (index is >= 0 and < 32 && (model->EnabledAttributeIndexMask >> index & 1) == 0)
                r.Add(name.ToString());
        return r;
    }

    // The races the game falls back to when one has no model of its own.
    private static ushort Fallback(ushort race)
        => race switch
        {
            0104 or 0201 => 0101,
            0904 or 1501 => 0901,
            1104 or 1201 or 1204 => 1101,
            1304 or 1404 => 1301,
            _ when race % 10 == 4 => 0104,
            _ when race / 100 % 2 == 0 => 0201,
            _ => 0101,
        };

    /// <summary> The bare body this character shows in a slot, which can be made for another race than the gear. </summary>
    private BareModel? BodyFile(ushort wearer, int slot)
    {
        for (var race = wearer;; race = Fallback(race))
        {
            var game = $"chara/equipment/e0000/model/c{race:D4}e0000_{Suffix[slot]}.mdl";
            var actual = pi.GetIpcSubscriber<string, string>("Penumbra.ResolvePlayerPath").InvokeFunc(game);
            var modded = Path.IsPathRooted(actual) && File.Exists(actual);
            if (modded || (race == 0101 || HasOwnBody(race, slot)) && data.FileExists(actual))
                return new BareModel(actual, race);
            if (race == 0101)
                return null;
        }
    }

    private readonly Dictionary<ushort, ushort> _ownBody = [];

    /// <summary> Whether the game has a bare body of this race's own for a slot. </summary>
    private bool HasOwnBody(ushort race, int slot)
    {
        if (!_ownBody.TryGetValue(race, out var bits))
        {
            var f = data.GetFile($"chara/xls/charadb/equipmentdeformerparameter/c{race:D4}.eqdp")?.Data;
            // Two bytes of name, block size, block count, one offset for each block, then two bytes for each set. Bare skin is set 0.
            if (f is { Length: > 8 } && BitConverter.ToUInt16(f, 4) is var blocks and > 0 && BitConverter.ToUInt16(f, 6) is var first and not ushort.MaxValue)
                bits = BitConverter.ToUInt16(f, 6 + 2 * blocks + 2 * first);
            _ownBody[race] = bits;
        }
        return (bits >> (2 * slot + 1) & 1) != 0;
    }

    /// <summary> Which bone each of the character's bones hangs from. </summary>
    private unsafe Dictionary<string, string> BoneParents(nint player)
    {
        Dictionary<string, string> r = [];
        try
        {
            var h = GetHuman(player);
            if (h == null || h->Skeleton == null)
                return r;
            for (var i = 0; i < h->Skeleton->PartialSkeletonCount; ++i)
            {
                var pose = h->Skeleton->PartialSkeletons[i].GetHavokPose(0);
                if (pose == null || pose->Skeleton == null)
                    continue;
                var s = pose->Skeleton;
                for (var b = 0; b < s->Bones.Length; ++b)
                    if (s->ParentIndices[b] is >= 0 and var p && s->Bones[b].Name.String is { } name && s->Bones[p].Name.String is { } parent)
                        r.TryAdd(name, parent);
            }
        }
        catch (Exception e)
        {
            log.Verbose($"Could not read the skeleton: {e.Message}");
        }
        return r;
    }

    private (string Path, RaceShapes Shapes)? _shapes;

    public Reshape? ReshapeFor(Source s, BareModel body) => ReshapeFor(s, body.Race);

    /// <summary> Safe on any thread. Null if something made for this race already has the gear's shape, or if the conversion isn't known. </summary>
    public Reshape? ReshapeFor(Source s, ushort race)
    {
        if (race == s.Race.Gear)
            return null;
        if (_shapes is not { } known || known.Path != s.RaceTable)
            _shapes = known = (s.RaceTable, new RaceShapes(Load(s.RaceTable)));
        return Reshape.Between(known.Shapes, race, s.Race.Gear, s.Race.Wearer, s.Bones);
    }

    /// <summary> Safe on any thread. </summary>
    public byte[] Load(string path)
        => Path.IsPathRooted(path) ? File.ReadAllBytes(path)
            : data.GetFile(path)?.Data ?? throw new FileNotFoundException($"The game has no file {path}");

    public void Apply(Dictionary<string, string> files)
    {
        var player = objects.LocalPlayer ?? throw new InvalidOperationException("No character is loaded.");
        var (_, _, c) = pi.GetIpcSubscriber<int, (bool, bool, (Guid Id, string Name))>("Penumbra.GetCollectionForObject.V5").InvokeFunc(player.ObjectIndex);
        if (c.Id == Guid.Empty)
            throw new InvalidOperationException("Your character uses Penumbra's empty collection. Assign a collection first.");
        if (_collection != Guid.Empty && _collection != c.Id)
            Remove();
        _collection = c.Id;
        var ec = pi.GetIpcSubscriber<string, Guid, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryMod.V5").InvokeFunc(Tag, c.Id, files, "", Priority);
        if (ec != 0)
            throw new InvalidOperationException($"Penumbra refused the changed model (code {ec}).");
    }

    /// <summary> Which tail the character has. </summary>
    public static unsafe byte TailShape(nint player)
    {
        var h = GetHuman(player);
        return h == null ? (byte)0 : h->Customize.Data[22];
    }

    public void Remove()
    {
        if (_collection == Guid.Empty)
            return;
        try { pi.GetIpcSubscriber<string, Guid, int, int>("Penumbra.RemoveTemporaryMod.V5").InvokeFunc(Tag, _collection, Priority); }
        finally { _collection = Guid.Empty; }
    }

    public void Redraw()
    {
        if (objects.LocalPlayer is { } p)
            pi.GetIpcSubscriber<int, int, object?>("Penumbra.RedrawObject.V5").InvokeAction(p.ObjectIndex, 0);
    }
}
