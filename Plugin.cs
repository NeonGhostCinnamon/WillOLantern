using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace MapSidebar;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/lantern";

    // For the shared theme's icon font.
    internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    internal static ITextureProvider Textures { get; private set; } = null!;
    private readonly HuntAlert huntAlert;
    private readonly TimedAlert timedAlert;
    private readonly UpdateChecker updates;

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IPluginLog log;
    private readonly MapSidebarWindow sidebar;
    private readonly SettingsWindow settings;
    private readonly Farm farm;
    private readonly Gather gather;
    private readonly Fish fish;
    private readonly Navigation navigation;
    private readonly CombatBridge combat;
    private readonly SeenMonsters seen;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IClientState clientState,
        IObjectTable objectTable,
        IFateTable fateTable,
        IGameGui gameGui,
        IDataManager dataManager,
        ICondition condition,
        ITargetManager targetManager,
        IPluginLog log,
        IChatGui chat,
        IToastGui toasts,
        ITextureProvider textures)
    {
        Textures = textures;
        ChatBrand.Data = dataManager;
        this.pluginInterface = pluginInterface;
        PluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.log = log;

        var config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        navigation = new Navigation(pluginInterface, objectTable, condition, clientState, dataManager, config, log);
        Theme.Apply(config);
        Seasons.Decorated = config.SeasonDecorations;
        Seasons.Speed = config.SeasonSpeed;
        Seasons.Rotate = config.SeasonRotate;
        Seasons.Opacity = config.SeasonOpacity;
        Seasons.MinAmount = config.SeasonMinAmount;
        Seasons.MaxAmount = config.SeasonMaxAmount;
        Seasons.Off = config.SeasonsOff;
        Seasons.Own = config.Holidays;
        Seasons.Kept = config.KeptHoliday;
        Seasons.MinSize = config.SeasonMinSize;
        Seasons.MaxSize = config.SeasonMaxSize;
        Seasons.Choice = config.Season;
        log.Information("[Settings] Season: {0} (set to {1}).", Seasons.Current, config.Season);
        settings = new SettingsWindow(pluginInterface, config, log);
        combat = new CombatBridge(pluginInterface, commandManager, log);
        farm = new Farm(navigation, objectTable, clientState, condition, targetManager, combat, config, log);
        huntAlert = new HuntAlert(objectTable, dataManager, chat, toasts, config, log);
        timedAlert = new TimedAlert(dataManager, chat, toasts, config, log);
        settings.Timed = timedAlert;
        settings.Jobs = () => CombatJobs.WithGearsets(dataManager);
        updates = new UpdateChecker(config, chat, log);
        settings.Updates = updates;
        gather = new Gather(navigation, objectTable, clientState, condition, targetManager, gameGui, dataManager, config, log);
        fish = new Fish(navigation, objectTable, clientState, condition, log);
        seen = new SeenMonsters(pluginInterface.GetPluginConfigDirectory(), objectTable, clientState, dataManager, config, log);
        sidebar = new MapSidebarWindow(objectTable, fateTable, gameGui, clientState, dataManager, navigation, farm, gather, fish, settings, commandManager, condition, config, seen, () => pluginInterface.SavePluginConfig(config), log);
        sidebar.Timed = timedAlert;
        settings.Setup = () => SetupCheck.Run(config, navigation, farm, gather);
        if (config.CheckForUpdates)
            _ = updates.Check();
        sidebar.Chat = message => chat.Say(message);

        commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Show or hide the map list. \"/lantern stop\" stops everything; \"/lantern debug\" logs the map layout.",
        });
        pluginInterface.UiBuilder.Draw += Draw;
        pluginInterface.UiBuilder.OpenMainUi += ToggleSidebar;
        pluginInterface.UiBuilder.OpenConfigUi += OpenSettings;

        log.Information("Will-o-Lantern {0} loaded. Use {1} to toggle the sidebar.", Version, CommandName);
    }

    private static string Version => typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "unknown";

    private void OnCommand(string command, string arguments)
    {
        switch (arguments.Trim().ToLowerInvariant())
        {
            case "stop":
                log.Information("[Command] Stop everything.");
                sidebar.StopAll();
                break;
            case "debug":
                sidebar.DebugEnabled = !sidebar.DebugEnabled;
                log.Information("Map layout debug logging {0}.", sidebar.DebugEnabled ? "enabled" : "disabled");
                break;
            default:
                ToggleSidebar();
                break;
        }
    }

    private void Draw()
    {
        seen.Tick();
        huntAlert.Tick();
        timedAlert.Tick();
        updates.Tick();
        navigation.Tick();
        sidebar.Tick();
        farm.Tick();
        gather.Tick();
        fish.Tick();
        sidebar.Draw();
        settings.Draw();
    }

    private void OpenSettings() => settings.Open = true;

    private void ToggleSidebar()
    {
        sidebar.Enabled = !sidebar.Enabled;
        log.Information("Sidebar {0} via UI or {1}.", sidebar.Enabled ? "enabled" : "disabled", CommandName);
    }

    public void Dispose()
    {
        // First, so nothing is drawn or ticked while it is being taken apart.
        pluginInterface.UiBuilder.Draw -= Draw;
        farm.Stop();
        gather.Stop();
        fish.Stop();
        settings.Dispose();
        sidebar.Dispose();
        combat.Dispose();
        seen.Save();
        // "Move to" and attuning would otherwise walk on with nothing watching them.
        if (navigation.Destination != null)
            navigation.Stop();
        pluginInterface.UiBuilder.OpenMainUi -= ToggleSidebar;
        pluginInterface.UiBuilder.OpenConfigUi -= OpenSettings;
        commandManager.RemoveHandler(CommandName);
        log.Information("Will-o-Lantern unloaded.");
    }
}
