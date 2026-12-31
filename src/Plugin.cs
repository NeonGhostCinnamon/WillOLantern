using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace MapSidebar;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/lantern";

    // For the shared theme's icon font.
    internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    internal static ICommandManager Commands { get; private set; } = null!;
    internal static ITextureProvider Textures { get; private set; } = null!;
    private readonly HuntAlert huntAlert;
    private readonly TimedAlert timedAlert;
    private readonly UpdateChecker updates;

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IPluginLog log;
    private readonly MapSidebarWindow sidebar;
    private readonly SettingsWindow settings;
    private readonly WelcomeWindow welcome;
    private readonly IClientState clientState;
    private readonly Extras extras;
    private readonly Reporter reporter;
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
        ITextureProvider textures,
        IGamepadState gamepad)
    {
        Textures = textures;
        ChatBrand.Data = dataManager;
        this.pluginInterface = pluginInterface;
        PluginInterface = pluginInterface;
        this.commandManager = commandManager;
        Commands = commandManager;
        this.log = log;

        var saved = pluginInterface.GetPluginConfig() as Configuration;
        var config = saved ?? new Configuration();
        this.clientState = clientState;
        looks = config;
        Hint.Start(config, () => pluginInterface.SavePluginConfig(config), log);
        if (!config.LookShortened)
        {
            if (config.LookSeconds == 5)
                config.LookSeconds = new Configuration().LookSeconds;
            config.LookShortened = true;
            pluginInterface.SavePluginConfig(config);
        }

        // Early, so problems while the rest loads are seen too.
        reporter = new Reporter(pluginInterface, config, objectTable, dataManager, log);

        // The old usual wait for an untimed monster was too short; one you chose yourself is left alone.
        if (config.RespawnSeconds == 90)
            config.RespawnSeconds = 120;
        // A window background saved as the old usual grey goes back to the theme's, solid: see-through, the map lightened
        // it past the cards. A colour of your own is left alone.
        if (config.StatusBack is { } back && Math.Abs(back.X - (43f / 255f)) < 0.002f && Math.Abs(back.Y - (43f / 255f)) < 0.002f
            && Math.Abs(back.Z - (52f / 255f)) < 0.002f)
            config.StatusBack = null;
        // Every sound is off until you turn it on. Ones saved as on, from when they started that way, go off once.
        if (!config.SoundsQuieted)
        {
            (config.RunSound, config.HuntAlertSound, config.HuntSSound, config.FateAlertSound, config.TellSound, config.TimedAlertSound)
                = (false, false, null, false, false, false);
            foreach (var timer in config.TimerOptions.Values)
                timer.Sound = false;
            config.SoundsQuieted = true;
            if (saved != null)
                pluginInterface.SavePluginConfig(config);
            log.Information("[Settings] Sounds are now off until turned on.");
        }

        navigation = new Navigation(pluginInterface, objectTable, condition, clientState, dataManager, config, log);
        Theme.Apply(config);
        config.HolidayDecorations ??= config.SeasonDecorations;
        Seasons.SeasonsOn = config.SeasonDecorations;
        Seasons.HolidaysOn = config.HolidayDecorations.Value;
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
        huntAlert = new HuntAlert(objectTable, dataManager, chat, toasts, config, log, fateTable, clientState);
        timedAlert = new TimedAlert(dataManager, chat, toasts, config, log);
        settings.Timed = timedAlert;
        settings.Jobs = () => CombatJobs.WithGearsets(dataManager);
        updates = new UpdateChecker(config, chat, log);
        settings.Updates = updates;
        gather = new Gather(navigation, objectTable, clientState, condition, targetManager, gameGui, dataManager, config, log);
        fish = new Fish(navigation, objectTable, clientState, condition, log);
        seen = new SeenMonsters(pluginInterface.GetPluginConfigDirectory(), objectTable, clientState, dataManager, config, log);
        farm.Dead = seen.DeadSpots;
        sidebar = new MapSidebarWindow(objectTable, fateTable, gameGui, clientState, dataManager, navigation, farm, gather, fish, settings, commandManager, condition, config, seen, () => pluginInterface.SavePluginConfig(config), log);
        sidebar.Fates = new FateRunner(navigation, objectTable, fateTable, clientState, condition, targetManager, gameGui, combat,
            config, pluginInterface, log);
        sidebar.Timed = timedAlert;
        sidebar.Gamepad = gamepad;
        // Will-o-Worker hands its hunting steps to Lantern through these.
        pluginInterface.GetIpcProvider<uint, uint, int, string>("WillOLantern.Hunt.Start").RegisterFunc(sidebar.HuntForWorker);
        pluginInterface.GetIpcProvider<bool>("WillOLantern.Hunt.Active").RegisterFunc(() => sidebar.Hunting);
        pluginInterface.GetIpcProvider<uint, object>("WillOLantern.Hunt.Stop").RegisterAction(id => sidebar.StopHuntForWorker(id));
        extras = new Extras(pluginInterface, config, chat, objectTable, condition, dataManager, log);
        extras.Check = () => SetupCheck.Run(config, navigation, farm, gather);
        extras.StopRuns = sidebar.StopAll;
        sidebar.Extras = extras;
        sidebar.Patrol = new Patrol(navigation, objectTable, dataManager, clientState, log);
        settings.Extras = extras;
        settings.Reporter = reporter;
        extras.Clean = reporter.Clean;
        settings.Alarms = () => sidebar.DrawAlarms();
        settings.TimerWarnings = () => sidebar.DrawTimerWarnings();
        settings.SkyCardOptions = () => sidebar.DrawSkyCardOptions();
        settings.PanelShows = () => sidebar.DrawPanelShows(settings.Check);
        sidebar.RingLooks = settings.RingMenu;
        settings.CheckFashion = () => sidebar.CheckFashionNow();
        settings.Seen = seen;
        settings.FoodName = id => dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id)?.Name.ExtractText() ?? "No such item";
        settings.Setup = () => SetupCheck.Run(config, navigation, farm, gather);
        welcome = new WelcomeWindow(config, settings, () => pluginInterface.SavePluginConfig(config), saved == null);
        settings.WhatsNew = () => welcome.Show(false);
        sidebar.Welcome = welcome;
        sidebar.Toast = message => toasts.ShowQuest(message);
        if (config.CheckForUpdates)
            _ = updates.Check();
        sidebar.Chat = message => chat.Say(message);

        commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Show or hide the map list. Also: stop, pause, resume, fate.",
        });
        clientState.CfPop += OnQueuePop;
        pluginInterface.UiBuilder.Draw += Draw;
        pluginInterface.UiBuilder.OpenMainUi += ToggleSidebar;
        pluginInterface.UiBuilder.OpenConfigUi += OpenSettings;

        log.Information("Will-o-Lantern {0} loaded. Use {1} to toggle the sidebar.", Version, CommandName);
    }

    private void OnQueuePop(Lumina.Excel.Sheets.ContentFinderCondition duty) => sidebar.StopForDuty("your queue popped");

    private static string Version => typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "unknown";

    private void OnCommand(string command, string arguments)
    {
        switch (arguments.Trim().ToLowerInvariant())
        {
            case "stop":
                log.Information("[Command] Stop everything.");
                sidebar.ClearJobs();
                sidebar.StopAll();
                break;
            case "pause":
                sidebar.PauseRuns(true);
                break;
            case "resume":
                sidebar.PauseRuns(false);
                break;
            case "fate":
                sidebar.DoNearestFate();
                break;
            case "welcome":
                welcome.Show(true);
                break;
            case "changes":
                welcome.Show(false);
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

    private readonly Configuration looks;

    // The first frame after loading is the slow one, so where its time goes is written to the log once.
    private bool firstFrameTimed;

    private void Draw()
    {
        var watch = firstFrameTimed ? null : System.Diagnostics.Stopwatch.StartNew();
        var parts = string.Empty;
        void Took(string what)
        {
            if (watch == null)
                return;
            parts += $" {what} {watch.ElapsedMilliseconds} ms;";
            watch.Restart();
        }

        Hint.FrameStart();
        reporter.Tick();
        seen.Tick();
        huntAlert.Tick();
        timedAlert.Tick();
        updates.Tick();
        sidebar.YieldTick();
        navigation.Tick();
        Took("watchers");
        // What Lantern draws is in the font you picked; menus switch back, and settings are drawn after.
        var font = Fonts.Push(looks.Font);
        sidebar.Tick();
        sidebar.FollowTicks();
        if (!sidebar.Yielding)
        {
            farm.Tick();
            gather.Tick();
            fish.Tick();
        }

        Took("ticks");
        sidebar.Timing = watch == null ? null : Took;
        sidebar.Drawing = true;
        sidebar.Draw();
        sidebar.Drawing = false;
        sidebar.Timing = null;
        sidebar.DrawFreePet();
        Took("rest");
        sidebar.DrawJobOffer();
        font?.Dispose();
        settings.Draw();
        if (clientState.IsLoggedIn)
        {
            welcome.Draw();
            sidebar.DrawFashionWindow();
        }
        Hint.Draw();
        Took("settings and welcome");
        if (watch != null)
            log.Information("[Perf] First frame:{0}", parts);
        firstFrameTimed = true;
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
        clientState.CfPop -= OnQueuePop;
        Fonts.Clear();
        pluginInterface.GetIpcProvider<uint, uint, int, string>("WillOLantern.Hunt.Start").UnregisterFunc();
        pluginInterface.GetIpcProvider<bool>("WillOLantern.Hunt.Active").UnregisterFunc();
        pluginInterface.GetIpcProvider<uint, object>("WillOLantern.Hunt.Stop").UnregisterAction();
        farm.Stop();
        gather.Stop();
        fish.Stop();
        settings.Dispose();
        sidebar.Dispose();
        extras.Dispose();
        reporter.Dispose();
        MapSidebarWindow.DisposeParcelIcons();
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
