using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace TailTailor;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/tailtailor";

    [PluginService] internal static IDalamudPluginInterface Interface { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static IClientState Client { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private readonly WindowSystem _windows = new("TailTailor");
    private readonly Config _config;
    private readonly Tailor _tailor;
    private readonly SettingsWindow _settings;

    public Plugin()
    {
        _config = Interface.GetPluginConfig() as Config ?? new Config();
        _config.Fill();
        var game = new Game(Interface, Objects, Data, Log);
        _tailor = new Tailor(_config, game, Framework, Objects, Client, Condition, Log, Interface.GetPluginConfigDirectory());
        _settings = new SettingsWindow(_config, _tailor, game, () => Interface.SavePluginConfig(_config));
        _windows.AddWindow(_settings);
        Interface.UiBuilder.Draw += _windows.Draw;
        Interface.UiBuilder.OpenConfigUi += _settings.Toggle;
        Interface.UiBuilder.OpenMainUi += _settings.Toggle;
        Commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Open settings. Also: on, off, redo, report" });
    }

    private void OnCommand(string _, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "on" or "off":
                _config.Enabled = args.Trim().Equals("on", StringComparison.OrdinalIgnoreCase);
                Interface.SavePluginConfig(_config);
                _tailor.SettingsChanged();
                break;
            case "redo":
                _tailor.Redo();
                break;
            case "report":
                Log.Information(_tailor.Report());
                Chat.Print("Tail Tailor: the report is in /xllog.");
                break;
            default:
                _settings.Toggle();
                break;
        }
    }

    public void Dispose()
    {
        Commands.RemoveHandler(Command);
        Interface.UiBuilder.Draw -= _windows.Draw;
        Interface.UiBuilder.OpenConfigUi -= _settings.Toggle;
        Interface.UiBuilder.OpenMainUi -= _settings.Toggle;
        _windows.RemoveAllWindows();
        _tailor.Dispose();
    }
}
