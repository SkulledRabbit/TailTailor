using Dalamud.Configuration;
using TailTailor.Core;

namespace TailTailor;

[Serializable]
public sealed class Config : IPluginConfiguration
{
    public int Version { get; set; } = 2;
    public bool Enabled = true;
    public bool Tops = true, Bottoms = true;
    public HoleStyle Default = new();
    /// <summary> Pieces with settings of their own, by slot and model number. </summary>
    public Dictionary<string, HoleStyle> Pieces = [];
    public bool Share = true;
    public bool FollowMods;
    public bool AllowRedraw = true;

    /// <summary> Put right what older versions saved. </summary>
    public void Fill()
    {
        foreach (var s in Pieces.Values.Append(Default))
        {
            if (s.Bow is true && s.Ribbon is BowKind.None)
            {
                var size = s.BowSize;
                s.Tie(size > 11 ? BowKind.Big : BowKind.Small);
                s.BowSize = Math.Clamp(size, 3, 36);
            }
            s.Bow = null;
            s.BowFullness = Math.Clamp(s.BowFullness, 0.5f, 1.6f);
        }
        Version = 2;
    }

    public static string Key(int slot, uint equipped) => $"{Game.SlotNames[slot]} e{equipped & 0xFFFF:D4}";

    /// <summary> The applied looks. </summary>
    [Newtonsoft.Json.JsonIgnore]
    public Looks Looks
    {
        get => new(Default, Pieces);
        set => (Default, Pieces) = (value.Default, value.Pieces);
    }
}
