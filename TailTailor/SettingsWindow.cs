using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace TailTailor;

public sealed class SettingsWindow : Window, IUiHost
{
    private readonly Tailor _tailor;
    private readonly Game _game;
    private readonly Action _save;
    private readonly Ui _ui;

    public SettingsWindow(Config config, Tailor tailor, Game game, Action save)
        : base("Tail Tailor###TailTailor", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        (_tailor, _game, _save) = (tailor, game, save);
        _ui = new Ui(config, this);
        Size = Ui.FirstSize;
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = Ui.LeastSize, MaximumSize = new System.Numerics.Vector2(1600, 1600) };
    }

    public override void Draw() => _ui.Draw();

    public bool Penumbra => _game.PenumbraVersion() != null;
    public string Error => _tailor.LastError;
    public string SharingProblem => _tailor.SharingProblem;
    public uint Equipped(int slot) => _tailor.Worn(slot)?.Outfit.Equipped ?? 0;

    public (string Text, bool Problem, bool Busy, bool Hole) Status(int slot)
        => _tailor.Worn(slot) is { } p ? (_tailor.Status(slot), p.Problem, p.Waiting || p.WaitFrames >= 0, p.Model != null) : (_tailor.Status(slot), false, false, false);

    public void Changed() => _tailor.SettingsChanged();
    public void Save() => _save();
    public bool Trying => _tailor.Trying;
    public void TryOn(Looks draft) => _tailor.TryOn(draft);
    public void StopTrying() => _tailor.StopTrying();
    public void Applied() => _tailor.Applied();
    // The draft is kept for when the window is opened again, but the character goes back to normal.
    public override void OnClose() => _tailor.StopTrying();
    public void Redo() => _tailor.Redo();
    public string Report() => _tailor.Report();
    public string SaveOutfit() => _tailor.SaveOutfit();
    public (System.Numerics.Vector2? Tail, System.Numerics.Vector2 Offset) Measured => _tailor.Seen is { } h ? (h.Natural, h.Offset) : (null, default);
}
