using Newtonsoft.Json;
using TailTailor.Core;

namespace TailTailor;

/// <summary> How holes look: for everything, and for single pieces. Can be the applied settings or a draft of them. </summary>
public sealed class Looks(HoleStyle all, Dictionary<string, HoleStyle> pieces)
{
    public HoleStyle Default = all;
    public Dictionary<string, HoleStyle> Pieces = pieces;

    public HoleStyle For(int slot, uint equipped) => Pieces.GetValueOrDefault(Config.Key(slot, equipped)) ?? Default;

    public Looks Clone() => new(Default.Clone(), Pieces.ToDictionary(p => p.Key, p => p.Value.Clone()));

    public bool Same(Looks other) => Text() == other.Text();

    private string Text() => JsonConvert.SerializeObject((Default, Pieces.OrderBy(p => p.Key, StringComparer.Ordinal).ToList()));
}
