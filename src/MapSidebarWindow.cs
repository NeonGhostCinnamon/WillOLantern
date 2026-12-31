using Dalamud.Interface;
using System.Diagnostics;
using Dalamud.Interface.ManagedFontAtlas;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Fates;
using Dalamud.Game.ClientState.Objects;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>
/// Draws the entity sidebar next to the world map (AreaMap addon) and marks the
/// locations of selected entries on the map.
/// </summary>
public sealed partial class MapSidebarWindow
{
    private const string AddonName = "AreaMap";
    private const float SidebarWidth = 240f;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(500);

    // Fraction of the addon rectangle that holds the map image. Calibrate in-game if markers are offset.
    private const float MapLeftFrac = 0f, MapTopFrac = 0f, MapWidthFrac = 1f, MapHeightFrac = 1f;

    private readonly IObjectTable objectTable;
    private readonly IFateTable fateTable;
    private readonly IGameGui gameGui;
    private readonly IClientState clientState;
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private readonly Navigation navigation;
    private readonly Farm farm;
    private readonly Gather gather;
    private readonly Fish fish;
    private readonly Attune attune;
    private readonly Dalamud.Plugin.Services.ICommandManager commands;
    private readonly Dalamud.Plugin.Services.ICondition condition;
    private readonly PluginSwitch switcher;

    public Action<string>? Chat { set => switcher.Say = value; }

    private TimedAlert timedWindows = null!;
    public TimedAlert Timed { set => timedWindows = value; }

    // The stop command of the plugin a job was last handed to.
    private string handedStop = string.Empty;
    private readonly SettingsWindow settings;
    private readonly Configuration config;
    private readonly SeenMonsters seen;
    private readonly System.Action saveConfig;

    // Result of the last Move to / Stop, shown under the search box.
    private string navStatus = string.Empty;

    // The last "Move to", kept so it can be paused and resumed.
    private List<MapEntity>? movingGroup;
    private bool movePaused;

    private readonly Stopwatch refreshTimer = Stopwatch.StartNew();
    private readonly HashSet<string> selectedGroups = new();

    // The ticked entries in the order they go: as ticked, until moved.
    private readonly List<string> tickOrder = new();

    private List<string> InOrder()
    {
        tickOrder.RemoveAll(k => !selectedGroups.Contains(k));
        tickOrder.AddRange(selectedGroups.Where(k => !tickOrder.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList());
        return tickOrder;
    }

    private int RankWhere(Func<List<MapEntity>, bool> matches)
    {
        var order = InOrder();
        var at = order.FindIndex(k => groupedEntities.TryGetValue(k, out var group) && matches(group));
        return at < 0 ? int.MaxValue : at;
    }

    // Group key shown in the "More info" window, or null when closed.
    private string? infoKey;
    private string? infoBuiltFor;
    private List<InfoSection> infoSections = new();

    // Text typed in the search box; lists show only entries whose name contains it.
    private string searchText = string.Empty;
    private bool colorsChanged;

    // Each list's own name filter.
    private readonly Dictionary<EntityCategory, string> filters = new();
    private readonly Dictionary<string, List<MapEntity>> groupedEntities = new();

    private List<MapEntity> entities = new();
    private bool wasMapOpen;
    private uint lastMapId;
    private ushort mapSizeFactor = 100;
    private short mapOffsetX;
    private short mapOffsetY;

    public bool Enabled { get; set; } = true;

    private readonly MapDebugLogger debugLogger;
    private readonly MapOverlay overlay;

    /// <summary>When true, the AreaMap node layout is logged whenever it changes.</summary>
    public bool DebugEnabled
    {
        get => debugLogger.Enabled;
        set => debugLogger.Enabled = value;
    }

    public MapSidebarWindow(
        IObjectTable objectTable,
        IFateTable fateTable,
        IGameGui gameGui,
        IClientState clientState,
        IDataManager dataManager,
        Navigation navigation,
        Farm farm,
        Gather gather,
        Fish fish,
        SettingsWindow settings,
        Dalamud.Plugin.Services.ICommandManager commands,
        Dalamud.Plugin.Services.ICondition condition,
        Configuration config,
        SeenMonsters seen,
        System.Action saveConfig,
        IPluginLog log)
    {
        this.objectTable = objectTable;
        this.fateTable = fateTable;
        this.gameGui = gameGui;
        this.clientState = clientState;
        this.dataManager = dataManager;
        this.log = log;
        this.navigation = navigation;
        this.farm = farm;
        this.gather = gather;
        this.fish = fish;
        attune = new Attune(navigation, objectTable, clientState, condition, log);
        repairing = new RepairJob(navigation, objectTable, condition, gameGui, log);
        this.commands = commands;
        this.condition = condition;
        switcher = new PluginSwitch(config, saveConfig, commands, log);
        fish.NameOf = ItemName;
        fish.Say = message => switcher.Say?.Invoke(message);
        farm.Rank = name => RankWhere(g => g.Any(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
        gather.Rank = baseId => RankWhere(g => g.Any(e => e.DataId == baseId
            && e.Category is EntityCategory.Mining or EntityCategory.Botany));
        this.settings = settings;
        this.config = config;
        this.seen = seen;
        this.saveConfig = saveConfig;
        RestoreSelection();
        debugLogger = new MapDebugLogger(log);
        overlay = new MapOverlay(gameGui, objectTable, clientState, dataManager, debugLogger) { Looks = config };
    }

    // Set for the first frame only, to note where its time goes.
    public System.Action<string>? Timing;

    public void Draw()
    {
        if (!Enabled)
            return;

        var mapOpen = TryGetMapRect(out var mapPos, out var mapSize);
        if (mapOpen != wasMapOpen)
        {
            log.Information("World map {State}.", mapOpen ? "opened" : "closed");
            wasMapOpen = mapOpen;
        }

        // Kept open, both windows stay up with the map closed, where it last was.
        if (!mapOpen && !(config.KeepWithoutMap && clientState.IsLoggedIn))
            return;

        if (mapOpen)
            lastMapRect = (mapPos, mapSize);
        else
        {
            var screen = ImGui.GetMainViewport();
            (mapPos, mapSize) = lastMapRect ?? (screen.Pos + (screen.Size * 0.3f), new Vector2(600f, 600f) * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        }

        RefreshMapData();
        Timing?.Invoke("map data");
        RefreshEntitiesIfDue();
        Timing?.Invoke("entries");
        CaptureDebug();

        SyncSlots();
        if (mapOpen)
        {
            overlay.Draw(SelectedPoints(), DeadPoints(), config.ShowZones, config.ShowRespawnRing,
                config.ShowRoute ? navigation.Route() : System.Array.Empty<Vector3>());
            Timing?.Invoke("markers");
            var (menuMin, menuMax) = overlay.ViewRect() ?? (mapPos, mapPos + mapSize);
            MenuDock.Map(menuMin, menuMax);
        }

        DrawSidebar(mapPos, mapSize);
        Timing?.Invoke("list");
        DrawStatusPanel(mapPos, mapSize);
        Timing?.Invoke("Lantern panel");
        DrawInfoWindow();
        DrawFishWindow();
        // Save colours once the mouse is let go, not on every step of a drag.
        if (colorsChanged && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            colorsChanged = false;
            saveConfig();
        }

        if ((!Icons.PickingFor || Icons.FromList) && Icons.DrawPicker(config, DrawStyle))
            saveConfig();
    }

    private unsafe void CaptureDebug()
    {
        if (!debugLogger.Enabled)
            return;

        debugLogger.Capture(gameGui.GetAddonByName<AtkUnitBase>(AddonName));
    }

    private bool TryGetMapRect(out Vector2 pos, out Vector2 size)
    {
        pos = Vector2.Zero;
        size = Vector2.Zero;

        unsafe
        {
            var addon = gameGui.GetAddonByName<AtkUnitBase>(AddonName);
            if (addon == null || !addon->IsVisible)
                return false;

            pos = new Vector2(addon->X, addon->Y);
            size = new Vector2(addon->GetScaledWidth(true), addon->GetScaledHeight(true));

            // The window is larger than the frame you see (it has room for a shadow). Node 53 is the framed body:
            // its sides and bottom are the frame's, and the frame's top is 6 units down, above the title strip.
            var body = addon->GetNodeById(53);
            if (body != null)
            {
                const float FrameTop = 6f;
                var scale = addon->Scale;
                pos += new Vector2(body->X, FrameTop) * scale;
                size = new Vector2(body->Width, body->Y + body->Height - FrameTop) * scale;
            }
        }

        return true;
    }

    private void RefreshMapData()
    {
        var mapId = clientState.MapId;
        if (mapId == lastMapId || mapId == 0)
            return;

        lastMapId = mapId;
        try
        {
            // The Map sheet row for the current map holds the scale/offset used to project world coords.
            var map = dataManager.GetExcelSheet<Map>().GetRowOrDefault(mapId);
            if (!map.HasValue)
            {
                log.Warning("No Map sheet row for MapId {0}; using default projection values.", mapId);
                return;
            }

            mapSizeFactor = map.Value.SizeFactor;
            mapOffsetX = map.Value.OffsetX;
            mapOffsetY = map.Value.OffsetY;
            log.Information("Map changed to MapId {0}. sizeFactor={1}, offset=({2},{3}).",
                mapId, mapSizeFactor, mapOffsetX, mapOffsetY);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to read map data for MapId {0}", mapId);
        }
    }

    private void RefreshEntitiesIfDue()
    {
        if (refreshTimer.Elapsed < RefreshInterval)
            return;

        refreshTimer.Restart();
        try
        {
            // Whole-map static data (NPCs, monsters, gathering, fishing), plus live FATEs.
            // Copy the cached list so the additions below don't change the cache.
            entities = new List<MapEntity>(MapDataSource.Load(clientState.TerritoryType, dataManager, log));
            entities.AddRange(seen.Extra(clientState.TerritoryType, entities));
            entities.AddRange(Unlisted(clientState.TerritoryType, entities));
            HideGoneNpcs(entities);
            var live = EntityCollector.CollectFates(fateTable, log);

            // A running FATE replaces its static entry, marked active and at its live position.
            var fateLevels = entities.Where(e => e.Category == EntityCategory.Fate)
                .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Level, StringComparer.OrdinalIgnoreCase);
            var running = live.Where(e => e.Category == EntityCategory.Fate).Select(e => e.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            entities.RemoveAll(e => e.Category == EntityCategory.Fate && running.Contains(e.Name));
            entities.AddRange(live.Select(e => e.Category != EntityCategory.Fate ? e : new MapEntity
            {
                Category = e.Category,
                Name = e.Name,
                DataId = e.DataId,
                World = e.World,
                Active = true,
                Level = fateLevels.GetValueOrDefault(e.Name),
            }));

            // Boss FATEs are listed whether or not they're up, at every place they can appear.
            foreach (var special in SpecialFates.In(clientState.TerritoryType, dataManager, log))
            {
                if (running.Contains(special.Name))
                    continue;

                entities.RemoveAll(e => e.Category == EntityCategory.Fate && string.Equals(e.Name, special.Name, StringComparison.OrdinalIgnoreCase));
                entities.AddRange(special.Spots.Select(spot => new MapEntity
                {
                    Category = EntityCategory.Fate,
                    Name = special.Name,
                    DataId = spot.Id,
                    World = spot.At,
                    Level = special.Level,
                }));
            }
            groupedEntities.Clear();
            lockNotes.Clear();
            suggestedFor = null;
            foreach (var entity in entities)
            {
                if (entity.Unusual && !config.ShowAllMonsters)
                    continue;
                if (entity.Category == EntityCategory.Fate && config.ActiveFatesOnly && !entity.Active && SpecialFates.Named(entity.Name) == null)
                    continue;

                if (!groupedEntities.TryGetValue(entity.GroupKey, out var list))
                    groupedEntities[entity.GroupKey] = list = new List<MapEntity>();
                list.Add(entity);
            }

            // Once one has been seen for real, its doubtful spot goes.
            foreach (var list in groupedEntities.Values.Where(l => l.Any(e => !e.Doubtful)))
                list.RemoveAll(e => e.Doubtful);

            TickAetherCurrents();

            log.Debug("Refreshed entities: {0} total, {1} groups.", entities.Count, groupedEntities.Count);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Entity refresh failed");
        }
    }

    private const float NarrowestList = 200f;
    private const float WidestList = 600f;

    // A strip down the outer edge of the docked window. (Undocked, the window resizes by itself.)
    private void DrawWidthGrip(bool leftEdge)
    {
        var after = ImGui.GetCursorScreenPos();
        var at = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var grip = 7f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var from = new Vector2(leftEdge ? at.X : at.X + size.X - grip, at.Y);

        ImGui.PushClipRect(at, at + size, false);
        ImGui.SetCursorScreenPos(from);
        ImGui.InvisibleButton("##widthgrip", new Vector2(grip, size.Y));
        var held = ImGui.IsItemActive();
        if (held || ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
            ImGui.GetWindowDrawList().AddRectFilled(from, from + new Vector2(grip / 2f, size.Y),
                ImGui.GetColorU32(Theme.AccentText with { W = held ? 0.9f : 0.5f }));
        }

        if (held)
            config.ListWidth = Math.Clamp(config.ListWidth + (ImGui.GetIO().MouseDelta.X * (leftEdge ? -1f : 1f)), NarrowestList, WidestList);
        if (ImGui.IsItemDeactivated())
        {
            saveConfig();
            log.Information("[Lists] Window width set to {0}.", (int)config.ListWidth);
        }

        ImGui.PopClipRect();
        ImGui.SetCursorScreenPos(after);
    }

    // In a dungeon, trial or raid: which place was last looked up, what it is, and whether you've opened the list there.
    private uint dutyPlace;
    private bool dutyKind;
    private bool dutyOpened;
    private bool wasMinimized;

    // Inside a dungeon, trial or raid.
    private bool InDuty
    {
        get
        {
            var place = clientState.TerritoryType;
            if (place != dutyPlace)
            {
                dutyPlace = place;
                dutyOpened = false;
                // By the game's own English names: Dungeons, Deep Dungeons, Trials, Raids, Ultimate Raids and the like.
                var kind = dataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>(Dalamud.Game.ClientLanguage.English)
                    .GetRowOrDefault(place)?.ContentFinderCondition.ValueNullable?.ContentType.ValueNullable?.Name.ExtractText() ?? string.Empty;
                dutyKind = kind.Contains("Dungeon", StringComparison.OrdinalIgnoreCase) || kind.Contains("Raid", StringComparison.OrdinalIgnoreCase)
                    || kind.Contains("Trial", StringComparison.OrdinalIgnoreCase);
            }

            return dutyKind && condition[ConditionFlag.BoundByDuty];
        }
    }

    private bool InDutyToClose => InDuty && config.MinimizeInDuties;

    private bool wasInDuty;

    // Only when something of Lantern's is going: stopping the path otherwise would also stop another plugin's walking.
    public void StopForDuty(string why)
    {
        var going = farm.Name != null || gather.Active || fish.Active || Fates.Active || attune.Active || Patrol.Active
            || repairing.Active || Handing || choices.Count > 0 || awaiting != null || askedQuestionable || errand != null
            || markJob != null || travel != null || (movingGroup != null && navigation.Destination != null);
        if (!going)
            return;

        log.Information("[Duty] Stopping everything: {0}.", why);
        ClearJobs();
        StopAll();
        navStatus = "Stopped for your duty.";
    }

    // Your own choice, except in a dungeon, trial or raid, where it's closed until you open it.
    private bool Minimized => InDutyToClose ? !dutyOpened : config.ListMinimized;

    private (Vector2, Vector2)? lastMapRect;

    private bool Undocked => config.Dock == SidebarDock.Undocked || config.FreeFromMap;

    private void DrawSidebar(Vector2 mapPos, Vector2 mapSize)
    {
        // Opening up again puts an undocked window back to its size.
        var minimized = Minimized;
        if (wasMinimized && !minimized)
            restoreOnce = true;
        wasMinimized = minimized;
        using var theme = Theme.Scope();
        // Its own header instead of a title bar, like the other Will-o windows. Minimizing keeps the marks on the map.
        // Only the lists inside scroll, never the window itself (the width grip would otherwise give it a scrollbar).
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar
            | ImGuiWindowFlags.NoScrollWithMouse;
        var id = "Will-o-Lantern##MapSidebar";
        if (Undocked)
        {
            // Its own window id, so ImGui remembers where you put it and how big you made it.
            id = "Will-o-Lantern##MapSidebarFree";
            ImGui.SetNextWindowPos(new Vector2(mapPos.X - SidebarWidth - 8f, mapPos.Y), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(new Vector2(SidebarWidth, Math.Max(mapSize.Y, 200f)), ImGuiCond.FirstUseEver);
        }
        else
        {
            var broad = Math.Clamp(config.ListWidth, NarrowestList, WidestList);
            var wide = Minimized ? MinimizedWidth : broad;
            var x = config.Dock == SidebarDock.Left ? mapPos.X - wide - 8f : mapPos.X + mapSize.X + 8f;
            ImGui.SetNextWindowPos(new Vector2(x, mapPos.Y), ImGuiCond.Always);
            // Height follows the map; width is yours, dragged by the grip on the side away from the map.
            ImGui.SetNextWindowSize(new Vector2(broad, Math.Max(mapSize.Y, 200f)), ImGuiCond.Always);
            flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
        }

        // "Reset default position" opens a minimized list, once.
        if (config.ExpandList)
        {
            config.ExpandList = false;
            config.ListMinimized = false;
            dutyOpened = true;
            saveConfig();
        }

        // It also puts the undocked window back beside the map, the next time that window is shown.
        if (config.ResetListPosition && Undocked)
        {
            config.ResetListPosition = false;
            saveConfig();
            ImGui.SetNextWindowPos(new Vector2(mapPos.X - SidebarWidth - 8f, mapPos.Y), ImGuiCond.Always);
            ImGui.SetNextWindowSize(new Vector2(SidebarWidth, Math.Max(mapSize.Y, 200f)), ImGuiCond.Always);
        }

        // Minimized, the window is a narrow bar standing beside the map. The undocked size comes back afterwards.
        if (Minimized)
        {
            ImGui.SetNextWindowSize(new Vector2(MinimizedWidth, 0f), ImGuiCond.Always);
            flags |= ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoScrollbar;
        }
        else if (restoreOnce && restoreSize is { } size && Undocked)
        {
            ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        }

        if (!Minimized)
            restoreOnce = false;

        var open = ImGui.Begin(id, flags);
        if (!open)
        {
            ImGui.End();
            return;
        }

        if (!Minimized && !Undocked)
            DrawWidthGrip(config.Dock == SidebarDock.Left);

        if (!Minimized && !restoreOnce)
            restoreSize = ImGui.GetWindowSize();

        Seasons.Decorate();
        if (Minimized)
            DrawUprightTitle();
        else
            DrawTitle();
        if (Minimized)
        {
            ImGui.End();
            return;
        }

        Timing?.Invoke("title");
        DrawWhereAndWhen();
        Timing?.Invoke("card");

        // The quickbar and search stay put; the lists below scroll in their own area.
        var newer = settings.Updates?.Newer;
        DrawQuickBar(ImGui.GetFrameHeight());
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        ImGui.InputTextWithHint("##search", "Search...", ref searchText, 128);
        // Enter fills in the first suggestion.
        if (ImGui.IsItemDeactivated() && ImGui.IsKeyPressed(ImGuiKey.Enter) && Suggestions().Count > 0)
            Pick(Suggestions()[0].Term);
        Theme.ClearBox(ref searchText);
        DrawAdvice();
        DrawJobList();

        // Room is kept at the bottom for the update notice when there is one.
        Hint.Row();
        if (ImGui.BeginChild("##listbody", new Vector2(0f, newer == null ? 0f : -ImGui.GetFrameHeightWithSpacing())))
            DrawListBody();
        ImGui.EndChild();
        if (newer != null)
        {
            var failed = UpdateFailure();
            var label = failed != null ? "Update didn't work, try again"
                : updateAsked ? $"Updating to v{newer}..." : $"Update available (v{newer})";
            if (Theme.LinkButton("##getupdate", FontAwesomeIcon.ArrowCircleUp, label, width: ImGui.GetContentRegionAvail().X)
                && (!updateAsked || failed != null))
                UpdateNow();
            if (ImGui.IsItemHovered())
                Hint.Text(failed ?? (HasPatchwisp ? "Update now with Will-o-Patchwisp" : "Open the plugin installer"));
            DrawPatchwispOffer();
        }

        ImGui.End();
    }

    public WelcomeWindow? Welcome { get; set; }

    // Updates are Patchwisp's job when it's there.
    private static bool HasPatchwisp =>
        Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "WillOPatchwisp" && p.IsLoaded);

    private static bool PatchwispInstalled =>
        Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "WillOPatchwisp");

    private const string WillOPluginsList = "https://raw.githubusercontent.com/NeonGhostCinnamon/WillOPlugins/HEAD/repo.json";

    // Set once Patchwisp has taken the update on. Lantern is reloaded when it's done.
    private bool updateAsked;

    // One click: Patchwisp does the updating. An older Patchwisp can't be asked, so its window opens instead.
    private void UpdateNow()
    {
        if (HasPatchwisp)
        {
            try
            {
                updateAsked = Plugin.PluginInterface.GetIpcSubscriber<string, bool>("WillOPatchwisp.Update").InvokeFunc("WillOLantern");
                if (updateAsked)
                    return;
            }
            catch (Dalamud.Plugin.Ipc.Exceptions.IpcError)
            {
                updateAsked = false;
            }
        }

        OpenUpdater();
    }

    private string? UpdateFailure()
    {
        if (!updateAsked)
            return null;

        try
        {
            var why = Plugin.PluginInterface.GetIpcSubscriber<string, string>("WillOPatchwisp.UpdateState").InvokeFunc("WillOLantern");
            return why.Length > 0 ? why : null;
        }
        catch (Dalamud.Plugin.Ipc.Exceptions.IpcError)
        {
            return "Will-o-Patchwisp was closed.";
        }
    }

    private void OpenUpdater()
    {
        if (HasPatchwisp && Plugin.Commands.ProcessCommand("/patchwisp"))
            return;

        // Offered once, to someone who doesn't have it at all.
        if (!PatchwispInstalled && !config.SkipPatchwisp)
            ImGui.OpenPopup("##wantpatchwisp");
        else
            OpenOwnUpdate();
    }

    private static void OpenOwnUpdate() =>
        Plugin.PluginInterface.OpenPluginInstallerTo(Dalamud.Interface.PluginInstallerOpenKind.InstalledPlugins, "Will-o-Lantern");

    private void DrawPatchwispOffer()
    {
        if (!ImGui.BeginPopup("##wantpatchwisp"))
            return;

        ImGui.TextColored(Theme.AccentText, "Get Will-o-Patchwisp?");
        ImGui.TextUnformatted("It shows what changed in your plugins,\nand updates them.");
        ImGui.TextColored(Theme.Muted, "Not listed? Add the Will-o-Plugins repository first.");
        if (Theme.Button("Yes, show me"))
        {
            Plugin.PluginInterface.OpenPluginInstallerTo(Dalamud.Interface.PluginInstallerOpenKind.AllPlugins, "Will-o-Patchwisp");
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (Theme.Button("No thanks"))
        {
            config.SkipPatchwisp = true;
            saveConfig();
            OpenOwnUpdate();
            ImGui.CloseCurrentPopup();
        }

        if (Theme.Button("Copy repository link"))
            ImGui.SetClipboardText(WillOPluginsList);
        Hint.MenuRow();
        ImGui.EndPopup();
    }

    // Two rings, half a turn apart, growing off the last button and fading as they go.
    private static void Ripple()
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        for (var ring = 0; ring < 2; ring++)
        {
            var gone = (float)((ImGui.GetTime() / 2.0 + (ring * 0.5)) % 1.0);
            var grow = new Vector2((max.X - min.X) * 0.35f * gone);
            draw.AddRect(min - grow, max + grow, ImGui.GetColorU32(new Vector4(1f, 0.84f, 0.3f, 0.9f * (1f - gone))),
                (3f + (3f * gone)) * scale, ImDrawFlags.None, 2f * scale);
        }
    }

    // Opens and closes the settings; pink while they're open.
    private void DrawCog(float size)
    {
        if (Theme.IconCircle("##settingscog", FontAwesomeIcon.Cog, settings.Open ? Theme.AccentText : Theme.Text, size) && quickDrag == null)
            settings.Open = !settings.Open;
        if (ImGui.IsItemHovered() && quickDrag == null)
            Hint.Text("Settings\nRight-click to reset positions");
        CogMenu();
    }

    private void CogMenu()
    {
        MenuDock.Next();
        if (!ImGui.BeginPopupContextItem("##cogmenu"))
            return;

        using var plain = Fonts.Plain();
        MenuTitle("Settings");
        if (MenuRow(FontAwesomeIcon.WindowRestore, "Reset the settings window's position"))
        {
            settings.Recentre();
            log.Information("[Settings] Window moved back to the middle.");
        }

        if (MenuRow(FontAwesomeIcon.Undo, "Put this button back in its place"))
        {
            // After the other built-in buttons, ahead of your own.
            var order = config.QuickOrder.Where(k => k != "cog").ToList();
            var before = order.FindLastIndex(k => k is "jump" or "timers" or "self" or "tips");
            order.Insert(before + 1, "cog");
            config.QuickOrder = order;
            saveConfig();
        }

        plain?.Dispose();
        Hint.MenuRow();
        ImGui.EndPopup();
    }

    private void DrawListBody()
    {
        if (picked != null && searchText != picked)
        {
            picked = null;
            outlined.Clear();
        }

        DrawSuggestions();
        DrawElsewhere();

        if (!config.HasRightClicked)
            Theme.Wrapped("Tip: right-click an entry for more options", Theme.Muted);

        if (!config.ShowStatusPanel)
        {
            if (selectedGroups.Count > 0)
                DrawSelectedActions();
            DrawMovement();
        }


        ImGui.Separator();

        DrawSections();
        DrawExtraSections();
    }

    /// <summary>
    /// A small panel on the map itself: what Lantern is doing, with its controls, and for each ticked entry how many
    /// spots are on the map and when a dead one is back.
    /// </summary>
    private void DrawStatusPanel(Vector2 mapPos, Vector2 mapSize)
    {
        var ticked = InOrder().Where(groupedEntities.ContainsKey).Select(k => groupedEntities[k]).ToList();
        if (!config.ShowStatusPanel || Minimized)
            return;

        using var theme = Theme.Scope();
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var width = config.StatusWidth * scale;
        // The top right corner of the map picture, not of the game window around it.
        var free = config.FreeFromMap;
        var (viewMin, viewMax) = (free || !wasMapOpen ? null : overlay.ViewRect()) ?? (mapPos, mapPos + mapSize);
        var inset = 4f * scale;
        var rightSide = config.StatusCorner is MapCorner.UpperRight or MapCorner.LowerRight;
        var bottom = config.StatusCorner is MapCorner.LowerLeft or MapCorner.LowerRight;
        // The pivot holds that corner of the panel in place however tall it grows.
        ImGui.SetNextWindowPos(new Vector2(rightSide ? viewMax.X - inset : viewMin.X + inset, bottom ? viewMax.Y - inset : viewMin.Y + inset) + new Vector2(config.StatusOffsetX, config.StatusOffsetY),
            free ? ImGuiCond.FirstUseEver : ImGuiCond.Always, new Vector2(rightSide ? 1f : 0f, bottom ? 1f : 0f));
        ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0f), new Vector2(width, Math.Max(mapSize.Y - (100f * scale), 120f)));
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing;
        // Free of the map it is dragged about and remembers where, under an id of its own.
        if (!free)
            flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings;
        // Bare: a faint see-through card with no title or border.
        ImGui.PushStyleColor(ImGuiCol.WindowBg, PanelBack);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, (config.Look("panel").Rounding ?? 4f) * scale);
        ImGui.PushStyleColor(ImGuiCol.Border, config.PanelEdge ?? Black);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, config.PanelEdgeWidth * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12f, 10f) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(1f, 1f));
        var open = ImGui.Begin(free ? "Will-o-Lantern status##MapStatusFree" : "Will-o-Lantern status##MapStatus", flags);
        ImGui.PopStyleVar(4);
        ImGui.PopStyleColor(2);

        if (open)
        {
            var framed = config.Look("panel");
            if (framed.StrokeWidth is > 0f)
            {
                var wide = framed.StrokeWidth.Value * scale;
                var out_ = new Vector2((config.PanelEdgeWidth * scale * 0.5f) + (wide / 2f));
                var frame = ImGui.GetWindowDrawList();
                frame.PushClipRectFullScreen();
                frame.AddRect(ImGui.GetWindowPos() - out_, ImGui.GetWindowPos() + ImGui.GetWindowSize() + out_,
                    ImGui.GetColorU32(framed.Stroke ?? Black), (framed.Rounding ?? 4f) * scale, ImDrawFlags.None, wide);
                frame.PopClipRect();
            }

            MenuDock.Lantern(ImGui.GetWindowPos(), ImGui.GetWindowSize());
            Theme.Backing = PanelBack with { W = 1f };
            ImGui.PushStyleColor(ImGuiCol.Text, PanelText);
            var running = PanelRunning;
            if (config.PanelSmall)
            {
                DrawSmallPanel(ticked);
                ImGui.PopStyleColor();
                Theme.Backing = null;
                DrawStatusMenu();
                ImGui.End();
                return;
            }

            DrawMovement();
            // While a job runs the window shows only the job.
            var now = running ? PanelCardOpen(0, "Now") : default;
            if (running)
            {
                DrawNowTitle();
                DrawRunning(ticked);
            }
            else
            {
                runEdits.Clear();
                var bills = TickedBills();
                if (ticked.Count == 0 && bills.Count == 0 && navStatus.Length == 0 && summary == null && movingGroup == null && !attune.Active && !repairing.Active && !Handing)
                    PanelLine("Waiting to light the way", PanelText, "status", "Status line");
                if (config.PanelShowBills && !Manual && bills.Count > 0)
                    DrawPanelBills(bills);
                if (config.PanelShowTimers)
                    DrawPanelTimers();
                if (config.PanelShowSummary)
                    DrawSummary();
                if (config.PanelShowTicked && ticked.Count > 0)
                {
                    DrawTicked(ticked);
                }

                if (config.PanelShowButtons && ticked.Count > 0)
                    DrawPanelActions(ticked);
                // Ticked entries have their own ×, so this is only for what has none here.
                if ((ticked.Count == 0 || !config.PanelShowTicked)
                    && (selectedGroups.Count > 0 || (config.PanelShowBills && !Manual && bills.Count > 0))
                    && PanelLink("Unselect everything##panelnothing"))
                    UntickEverything();
                else if (ImGui.IsItemHovered() && ticked.Count == 0)
                    Tip("Untick every entry and hunt bill.");
            }

            DrawPanelControls();
            if (running)
            {
                PanelCardClose(0, now);
                DrawNextJobs(ticked);
            }

            if (gather.Active && PanelLink("Gathering settings##panelgathersettings"))
                settings.ShowGathering();
            if (gather.Active)
                Tip("Open the gathering settings.");

            if (config.StatusExpanded)
            {
                DrawSession();
            }

            ImGui.PopStyleColor();
            Theme.Backing = null;
            DrawStatusMenu();
        }

        ImGui.End();
    }

    private Vector4 PanelBack => config.StatusBack
        // The list's colour, solid: see-through, the pale map would lighten it.
        ?? Theme.Background with { W = 1f };

    private Vector4 PanelText => config.StatusText ?? Vector4.One;

    private Vector4 PanelMuted => PanelText with { W = PanelText.W * 0.72f };

    private Vector4 PanelAccent => config.StatusAccent ?? Theme.BrandPink;

    private bool panelColorsChanged;

    private static readonly Vector4 Black = new(0f, 0f, 0f, 1f);

    // An outline's box: its switch, and when on, its colour and thickness.
    private static bool EdgeRows(string name, string what, string picture, string id, ref Vector4 color, ref float width)
    {
        var changed = false;
        Looks.Next = picture == "box" ? new() { Colour = color with { W = 1f }, Thickness = width }
            : new() { Colour = Theme.Field, Stroke = color with { W = 1f }, StrokeWidth = width };
        if (Looks.Section(name, what, picture, true, width > 0f, out var toggled))
        {
            if (toggled)
                (width, changed) = (1f, true);
            changed |= Looks.Colour($"Colour##{id}colour", ref color, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar);
            if (Sliders.Reset($"{id}colour"))
                (color, changed) = (Black, true);
            changed |= Sliders.Float($"Thickness##{id}", ref width, 0.5f, 3f, "%.1f", 180f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale, out _, 1f);
        }
        else if (toggled)
        {
            (width, changed) = (0f, true);
        }

        Looks.End();
        return changed;
    }

    private Dalamud.Interface.ManagedFontAtlas.IFontHandle? PanelFont(int percent, int own = 0)
    {
        // Not built for every step of a drag.
        var face = own != 0 ? own : config.StatusFont != 0 ? config.StatusFont : config.Font;
        return (percent == 100 && config.StatusFont == 0 && own == 0) || ImGui.IsMouseDown(ImGuiMouseButton.Left) ? null : Fonts.Get(face, percent);
    }

    public void Dispose()
    {
        // A job asked of WahTools couldn't be shown or stopped from here after a reload, so it ends now.
        if (handedStop == Handoff.WahCatch)
            Handoff.Stop(handedStop, commands, log);
        GatherIpc.Cancel(null, log);
        // Gives TextAdvance back and stops the fighting.
        stoppedHere = true;
        Fates.Stop();
        Patrol.Stop();
    }

    // The text right-clicked this frame, and the one whose options are open.
    private (string Key, string Label, Vector4 Color)? textClicked;
    private (string Key, string Label, Vector4 Color) editing;

    // A line of the panel's text. The key says which of its own settings it follows.
    private void PanelLine(string text, Vector4 color, string key, string label, bool timer = false, float? wrapAt = null)
    {
        var style = config.PanelStyles.GetValueOrDefault(key)
            ?? (key.StartsWith("name|", StringComparison.Ordinal) ? config.PanelStyles.GetValueOrDefault("name") : null);
        if (style?.Off == true)
        {
            ImGui.Dummy(Vector2.Zero);
            return;
        }

        color = style?.Color ?? color;
        // Only the words take the chosen size; buttons, boxes and the menu stay as they are.
        using var sized = PanelFont(config.StatusTextSize * (style?.Size ?? 100) / 100, style?.Font ?? 0) is { Available: true } chosen
            ? chosen.Push()
            : null;

        if (wrapAt is { } limit)
            ImGui.PushTextWrapPos(limit);
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
        if (wrapAt != null)
            ImGui.PopTextWrapPos();
        if (ImGui.IsItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right))
            textClicked = (key, label, color);

        var own = style is { EdgeWidth: > 0f } && style.EdgeOn != false;
        var timed = timer && config.TimerEdgeWidth > 0f;
        var shared = timed ? config.TimerEdgeWidth : config.TextEdgeWidth;
        var width = (style?.EdgeOn == false ? 0f : own ? style!.EdgeWidth : style?.EdgeOn == true ? Math.Max(shared, 1f) : shared)
            * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var weight = style?.Weight ?? config.Look("panel").Weight ?? 0f;
        if (width <= 0f && weight <= 0f)
            return;

        var at = ImGui.GetItemRectMin();
        // Wrapped at the same place as above; 0 means the window's right edge.
        var wrap = wrapAt is { } edge
            ? ImGui.GetWindowPos().X + (edge > 0f ? edge : ImGui.GetWindowContentRegionMax().X) - at.X
            : 0f;
        var list = ImGui.GetWindowDrawList();
        var font = ImGui.GetFont();
        var size = ImGui.GetFontSize();
        var outline = ImGui.GetColorU32((own ? style!.Edge : timed ? config.TimerEdge : config.TextEdge) ?? Black);
        Looks.Words(list, font, size, at, ImGui.GetColorU32(color), text, outline,
            width / Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale, weight, wrap);
    }

    private bool cogClicked;

    // The options for the one line of text that was right-clicked, at the top of the window's menu.
    private void DrawTextOptions()
    {
        if (!config.PanelStyles.TryGetValue(editing.Key, out var style))
            style = new PanelTextStyle();
        var changed = false;
        Looks.Next = new()
        {
            Size = style.Size, Colour = style.Color ?? editing.Color, Stroke = style.Edge ?? config.TextEdge,
            StrokeWidth = style.EdgeOn == false ? 0f : style.EdgeWidth > 0f ? style.EdgeWidth : config.TextEdgeWidth,
            Font = style.Font, Weight = style.Weight ?? 0f,
        };
        Looks.Section(editing.Label, "just this line", "Aa");
        var color = style.Color ?? editing.Color;
        if (Looks.Colour("Colour##line", ref color, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar))
        {
            style.Color = color;
            changed = true;
        }

        if (Sliders.Reset("line"))
            (style.Color, changed) = (null, true);

        var whole = Plugin.PluginInterface.UiBuilder.DefaultFontSpec.SizePx * config.StatusTextSize / 100f;
        var points = (int)Math.Round(whole * style.Size / 100f);
        ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        // Anything out of range is a number still being typed.
        if (ImGui.InputInt("Size (px)##line", ref points, 1) && points >= whole * 0.7f - 0.5f && points <= whole * 2f + 0.5f)
        {
            style.Size = Math.Clamp((int)Math.Round(points * 100f / whole), 70, 200);
            changed = true;
        }

        if (Sliders.Reset("linesize"))
            (style.Size, changed) = (100, true);

        Looks.End();

        var shared = Math.Max(config.TextEdgeWidth, config.TimerEdgeWidth);
        var on = style.EdgeOn ?? (style.EdgeWidth > 0f || shared > 0f);
        Looks.Next = new() { Colour = Theme.Field, Stroke = style.Edge ?? config.TextEdge, StrokeWidth = Math.Max(style.EdgeWidth > 0f ? style.EdgeWidth : shared, 1f) };
        var lined = Looks.Section("Outline", "the edge around this line", "Aa", true, on, out var toggled);
        if (toggled)
        {
            on = lined;
            style.EdgeOn = on;
            if (on && style.EdgeWidth <= 0f)
                style.EdgeWidth = 1f;
            changed = true;
        }

        if (on)
        {
            var edge = style.Edge ?? config.TextEdge ?? Black;
            if (Looks.Colour("Colour##lineedge", ref edge, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar))
            {
                style.Edge = edge;
                style.EdgeOn = true;
                if (style.EdgeWidth <= 0f)
                    style.EdgeWidth = 1f;
                changed = true;
            }

            if (Sliders.Reset("lineedge"))
                (style.Edge, changed) = (null, true);

            var width = style.EdgeWidth > 0f ? style.EdgeWidth : Math.Max(shared, 1f);
            if (Sliders.Float("Thickness##line", ref width, 0.5f, 3f, "%.1f", 180f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale, out _, 1f))
            {
                style.EdgeWidth = width;
                style.EdgeOn = true;
                changed = true;
            }
        }

        Looks.End();

        if (changed)
        {
            config.PanelStyles[editing.Key] = style;
            panelColorsChanged = true;
        }

        ImGui.Separator();
    }

    private bool editingText;

    // Right-click anywhere on the panel.
    private void DrawStatusMenu()
    {
        // Save once the mouse is let go, not on every step of a drag.
        if (panelColorsChanged && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            panelColorsChanged = false;
            saveConfig();
        }

        // Anywhere on the window, over text, buttons and number boxes too.
        var rightClicked = textClicked != null || (ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
            && ImGui.IsMouseReleased(ImGuiMouseButton.Right));
        if (cogClicked || rightClicked)
        {
            editingText = textClicked != null;
            if (textClicked is { } clicked)
                editing = clicked;
            // A click on some words opens on their own tab.
            menuTabs["panelline"] = 0;
            textClicked = null;
            cogClicked = false;
            ImGui.OpenPopup("##statusmenu");
        }

        MenuDock.Next();
        if (!ImGui.BeginPopup("##statusmenu"))
            return;

        using var plain = Fonts.Plain();

        var names = editingText ? new[] { "This text", "All text", "Box", "Position", "Show" } : new[] { "All text", "Box", "Position", "Show" };
        MenuTitle("Editing: Lantern window");
        var picked = TabRow(editingText ? "panelline" : "panel", names);
        // 0 is the text that was clicked, when one was.
        var tab = editingText ? picked : picked + 1;
        PanelPreview(tab == 0);
        if (tab == 0)
            DrawTextOptions();

        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        const ImGuiColorEditFlags Flags = ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar;
        if (tab == 1)
        {
            Looks.Next = new()
            {
                Size = config.StatusTextSize, Colour = PanelText, Stroke = config.TextEdge, StrokeWidth = config.TextEdgeWidth,
                Font = config.StatusFont, Weight = config.Look("panel").Weight ?? 0f,
            };
            Looks.Section("Text", "the words on the window", "Aa");
            var face = config.StatusFont;
            ImGui.SetNextItemWidth(150f * scale);
            if (Fonts.Combo("Font##panelfont", ref face, "Same as Lantern"))
            {
                config.StatusFont = face;
                saveConfig();
            }

            var normal = Plugin.PluginInterface.UiBuilder.DefaultFontSpec.SizePx;
            var pixels = (int)Math.Round(normal * config.StatusTextSize / 100f);
            ImGui.SetNextItemWidth(150f * scale);
            // Anything out of range is a number still being typed.
            if (ImGui.InputInt("Size (px)##panelpx", ref pixels, 1) && pixels >= normal * 0.7f - 0.5f && pixels <= normal * 2f + 0.5f)
            {
                config.StatusTextSize = Math.Clamp((int)Math.Round(pixels * 100f / normal), 70, 200);
                panelColorsChanged = true;
            }

            if (Sliders.Reset("panelpx"))
                (config.StatusTextSize, panelColorsChanged) = (new Configuration().StatusTextSize, true);

            var text = PanelText;
            if (Looks.Colour("Text colour", ref text, Flags))
            {
                config.StatusText = text;
                panelColorsChanged = true;
            }

            if (Sliders.Reset("paneltext"))
                (config.StatusText, panelColorsChanged) = (null, true);
            Looks.End();

            var textEdge = config.TextEdge ?? Black;
            var textWidth = config.TextEdgeWidth;
            if (EdgeRows("Text outline", "the edge around the words", "Aa", "text", ref textEdge, ref textWidth))
            {
                config.TextEdge = textEdge;
                config.TextEdgeWidth = textWidth;
                // All text means all of it: strokes set on single lines give way.
                foreach (var style in config.PanelStyles.Values)
                {
                    style.EdgeOn = null;
                    style.Edge = null;
                    style.EdgeWidth = 0f;
                }

                panelColorsChanged = true;
            }

            Looks.Next = new() { Colour = PanelAccent, Stroke = config.TimerEdge, StrokeWidth = config.TimerEdgeWidth, Font = config.StatusFont };
            Looks.Section("Timers", "the countdowns", "1:27");
            var accent = PanelAccent;
            if (Looks.Colour("Colour##paneltimercolour", ref accent, Flags))
            {
                config.StatusAccent = accent;
                panelColorsChanged = true;
            }

            if (Sliders.Reset("paneltimer"))
                (config.StatusAccent, panelColorsChanged) = (null, true);
            Looks.End();

            var accentEdge = config.TimerEdge ?? Black;
            var accentWidth = config.TimerEdgeWidth;
            if (EdgeRows("Timer outline", "the edge around the countdowns", "1:27", "timer", ref accentEdge, ref accentWidth))
            {
                config.TimerEdge = accentEdge;
                config.TimerEdgeWidth = accentWidth;
                panelColorsChanged = true;
            }
        }

        if (tab == 2)
        {
            Looks.Next = new() { Colour = PanelBack, Rounding = config.Look("panel").Rounding ?? 4f };
            Looks.Section("Background", "behind the words", "box");
            var back = PanelBack;
            if (Looks.Colour("Colour##panelbackcolour", ref back, Flags))
            {
                config.StatusBack = back;
                panelColorsChanged = true;
            }

            if (Sliders.Reset("panelback"))
                (config.StatusBack, panelColorsChanged) = (null, true);

            var wide = config.StatusWidth;
            if (Sliders.Int("Width##size", ref wide, 140, 500, "%d", 230f * scale, out _, new Configuration().StatusWidth))
            {
                config.StatusWidth = Math.Clamp(wide, 140, 500);
                panelColorsChanged = true;
            }

            Looks.End();

            var backEdge = config.PanelEdge ?? Black;
            var backWidth = config.PanelEdgeWidth;
            if (EdgeRows("Border", "the line around the window", "box", "box", ref backEdge, ref backWidth))
            {
                config.PanelEdge = backEdge;
                config.PanelEdgeWidth = backWidth;
                panelColorsChanged = true;
            }
        }

        if (tab == 3)
        {
            // In the same order as MapCorner.
            var chosen = (int)config.StatusCorner;
            ImGui.SetNextItemWidth(150f * scale);
            if (Chevrons.Combo("Corner##corner", ref chosen, "Upper left\0Upper right\0Lower right\0Lower left\0"))
            {
                config.StatusCorner = (MapCorner)chosen;
                saveConfig();
                log.Information("[Lists] Map panel moved to {0}.", config.StatusCorner);
            }

            // Fine adjustment from that corner, in screen pixels. Ctrl makes the arrows step by 10.
            var (across, down) = (config.StatusOffsetX, config.StatusOffsetY);
            var nudged = Sliders.Pad("nudge", ref across, ref down, -1000, 1000, -1000, 1000, ImGui.GetIO().KeyCtrl ? 10 : 1, out var settled);
            if (nudged)
                (config.StatusOffsetX, config.StatusOffsetY) = (across, down);
            if (nudged || settled)
                panelColorsChanged = true;

            if ((config.StatusOffsetX != 0 || config.StatusOffsetY != 0) && ImGui.MenuItem("Back to the corner"))
            {
                config.StatusOffsetX = config.StatusOffsetY = 0;
                saveConfig();
            }
        }

        if (tab == 4)
            DrawPanelShows();
        RingLooksItem();

        if (MenuFoot("Puts this tab back as it started"))
            UsualPanel(tab);

        if (ImGui.MenuItem("All settings..."))
            settings.Open = true;
        plain?.Dispose();
        Hint.MenuRow();
        ImGui.EndPopup();
    }

    /// <summary>What the Lantern window lists when nothing is running; in its right-click menu and in Settings.</summary>
    /// <summary>Draws the respawn ring's settings, which live with the other settings.</summary>
    public System.Action? RingLooks { get; set; }

    private void RingLooksItem()
    {
        if (RingLooks == null || !ImGui.BeginMenu("Respawn ring look"))
            return;

        RingLooks();
        ImGui.EndMenu();
    }

    // "row" draws each as Settings does, which also saves it.
    public void DrawPanelShows(Action<string, bool, Action<bool>>? row = null)
    {
        void Show(string label, bool value, Action<bool> set)
        {
            if (row != null)
            {
                row(label, value, set);
                return;
            }

            if (!ImGui.Checkbox(label, ref value))
                return;
            set(value);
            saveConfig();
        }

        Show("Timers##panelshow", config.PanelShowTimers, v => config.PanelShowTimers = v);
        // Bills and the farm and gather buttons only appear with automation on.
        if (!Manual)
            Show("Hunt bills##panelshow", config.PanelShowBills, v => config.PanelShowBills = v);
        Show("What's ticked##panelshow", config.PanelShowTicked, v => config.PanelShowTicked = v);
        Show(Manual ? "Move to and Unselect buttons##panelshow" : "Farm, Gather and Unselect buttons##panelshow", config.PanelShowButtons, v => config.PanelShowButtons = v);
        if (!Manual)
            Show("Last run##panelshow", config.PanelShowSummary, v => config.PanelShowSummary = v);
        Show("This session##panelshow", config.StatusExpanded, v => config.StatusExpanded = v);
    }

    // What a name on the panel is, for the heading of its options.
    private static string NameKind(EntityCategory category) => category switch
    {
        EntityCategory.Monster => "Monster name",
        EntityCategory.HuntMark => "Hunt mark name",
        EntityCategory.Fate => "FATE name",
        EntityCategory.Mining or EntityCategory.Botany => "Gathering spot name",
        EntityCategory.Fishing => "Fishing spot name",
        EntityCategory.AetherCurrent => "Aether current name",
        _ => "NPC name",
    };

    // How many kills each monster is farmed for, by name; 0 or missing is no limit.
    private readonly Dictionary<string, int> huntAmounts = new(StringComparer.OrdinalIgnoreCase);
    // Which drop each monster is farmed for; 0 or missing counts kills.
    private readonly Dictionary<string, uint> huntDrops = new(StringComparer.OrdinalIgnoreCase);
    // The row being dragged to another place in the order.
    private string? dragRow;

    private string ItemTitle(uint id) => dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id)?.Name.ExtractText()
        is { Length: > 0 } name ? name : $"Item {id}";

    // With several things ticked, each folds behind a chevron; these are the ones you've opened.
    private readonly HashSet<string> openTicked = new(StringComparer.OrdinalIgnoreCase);

    private bool Fold(string id, bool folds)
    {
        if (!folds)
            return true;

        var open = openTicked.Contains(id);
        if (Theme.AccentIcon($"##fold{id}", open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight,
                Theme.AccentText, Theme.AccentText, ImGui.GetFrameHeight()))
        {
            open = !open;
            if (open)
                openTicked.Add(id);
            else
                openTicked.Remove(id);
        }

        ImGui.SameLine(0f, 2f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        return open;
    }

    // One row per ticked monster, place or item: a dot in its colour, its name, and how many of it to do.
    private void DrawTicked(List<List<MapEntity>> ticked)
    {
        if (ticked.Count == 0)
            return;

        const int Most = 8;
        var cards = new List<System.Action>();
        var several = ticked.Count > 1 || (wants.TryGetValue(ticked[0][0].GroupKey, out var first) && first.Items.Count > 1);

        foreach (var group in ticked.Take(Most))
        {
            var key = group[0].GroupKey;
            var category = group[0].Category;
            var fishing = category == EntityCategory.Fishing;
            var chosen = wants.TryGetValue(key, out var want) ? ItemsAt(group).Where(want.Items.Contains).ToList() : new List<uint>();

            foreach (var item in chosen)
            {
                cards.Add(() =>
                {
                    var amount = itemAmounts.GetValueOrDefault(item, want!.Amount);
                    var id = $"item{item}";
                    var card = TargetOpen(group, ItemTitle(item), group[0].Name, $"name|{key}", NameKind(category), key,
                        several ? amount : null, "items", id, ticked.Count > 1, out var open, out var gone);
                    if (open || !several)
                    {
                        if (CountRow(id, ref amount, 1, "items", null))
                            itemAmounts[item] = amount;
                        if (fishing)
                            DrawFishTip(item);
                        else if (!Manual)
                            DrawFallback(item, ItemsAt(group));
                    }

                    TargetClose(card, ColorFor(group[0]));
                    if (gone)
                        UntickItem(key, item);
                });
            }

            if (chosen.Count > 0)
                continue;

            if (category is not (EntityCategory.Monster or EntityCategory.HuntMark))
            {
                cards.Add(() =>
                {
                    var card = TargetOpen(group, group[0].Name, string.Empty, $"name|{key}", NameKind(category), key,
                        null, string.Empty, key, ticked.Count > 1, out _, out var gone);
                    TargetClose(card, ColorFor(group[0]));
                    if (gone)
                        Untick(new List<string> { key });
                });
                continue;
            }

            // One farmed for something it drops is listed as that item.
            var drop = huntDrops.GetValueOrDefault(group[0].Name);
            cards.Add(() => DrawHuntRow(group, ticked.Count, drop, several));
        }

        dropRows.Clear();
        if (ticked.Count > 1)
        {
            ImGui.TextColored(PanelMuted, $"{ticked.Count} ticked");
            var clearAll = RightLink("Clear all##ticked");
            Tip("Untick everything in the list.");
            if (clearAll)
            {
                UntickEverything();
                return;
            }
        }

        foreach (var card in cards)
            card();

        if (ticked.Count > Most)
            PanelLine($"+{ticked.Count - Most}", PanelMuted, "counts", "Counts");

        if (dragRow != null && DropRow(dragRow) is { } onto)
            MoveTicked(dragRow, onto);
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            dragRow = null;
    }

    // The top of a target's card: its mark and name, the line under it, and the × that unticks it. With several
    // ticked, its amount is a pill that opens the row for changing it.
    private Card TargetOpen(List<MapEntity> group, string name, string under, string styleKey, string label, string key,
        int? amount, string unit, string openId, bool movable, out bool open, out bool gone)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var card = CardOpen();
        ImGui.Indent(card.Inside);
        Narrow(card.Pad);

        var from = ImGui.GetCursorPos();
        var right = from.X + ImGui.GetContentRegionAvail().X;
        var side = ImGui.GetFrameHeight() * 0.8f;
        var pill = amount is { } n ? (n == 0 ? "\u221e" : $"{n}") + $" {unit}" : string.Empty;
        var pillWide = pill.Length > 0 ? ImGui.CalcTextSize(pill).X + (14f * scale) : 0f;
        var taken = side + pillWide + (pill.Length > 0 ? 12f * scale : 6f * scale);

        var mark = ImGui.GetCursorScreenPos();
        var middle = mark + new Vector2(6f * scale, ImGui.GetTextLineHeight() / 2f);
        var tint = ImGui.GetColorU32(ColorFor(group[0]));
        if (!Icons.Draw(ImGui.GetWindowDrawList(), middle, 6f * scale, IconOf(key), tint, 0, 0f))
            ImGui.GetWindowDrawList().AddCircleFilled(middle, 4f * scale, tint);
        ImGui.SetCursorPosX(from.X + (18f * scale));
        PanelLine(name, key == dragRow ? PanelAccent : PanelText, styleKey, label, false, right - taken);
        if (under.Length > 0)
        {
            ImGui.SetCursorPosX(from.X + (18f * scale));
            PanelLine(under, PanelMuted, "counts", "Counts", false, right - taken);
        }

        var after = ImGui.GetCursorPos();
        var overButton = false;
        open = openTicked.Contains(openId);
        if (pill.Length > 0)
        {
            ImGui.SetCursorPos(new Vector2(right - side - pillWide - (6f * scale), from.Y));
            var at = ImGui.GetCursorScreenPos();
            var box = new Vector2(pillWide, side);
            if (ImGui.InvisibleButton($"##pill{openId}{key}", box))
            {
                if (!openTicked.Remove(openId))
                    openTicked.Add(openId);
                open = !open;
            }

            overButton = ImGui.IsItemHovered();
            if (overButton)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                Hint.Text(open ? "Close" : "Change how many");
            }

            var draw = ImGui.GetWindowDrawList();
            draw.AddRect(at, at + box, ImGui.GetColorU32(open ? PanelAccent : PanelMuted with { W = 0.5f }), side / 2f);
            draw.AddText(at + ((box - ImGui.CalcTextSize(pill)) / 2f), ImGui.GetColorU32(PanelText), pill);
        }

        ImGui.SetCursorPos(new Vector2(right - side, from.Y));
        gone = Theme.AccentIcon($"##drop{key}{openId}", FontAwesomeIcon.Times, PanelMuted, PanelAccent, side);
        if (ImGui.IsItemHovered())
        {
            Hint.Text("Unselect this one");
            overButton = true;
        }

        ImGui.SetCursorPos(new Vector2(from.X, Math.Max(after.Y, from.Y + side + ImGui.GetStyle().ItemSpacing.Y)));

        if (movable)
        {
            dropRows.Add((key, card.Start.Y));
            var over = !overButton && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
                && ImGui.IsMouseHoveringRect(card.Start, new Vector2(card.Start.X + card.Width, ImGui.GetCursorScreenPos().Y));
            if (over && dragRow == null)
                Hint.Text("Drag to change the order");
            if (over && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                dragRow = key;
        }

        return card;
    }

    private void TargetClose(Card card, Vector4 stripe)
    {
        Narrow(-card.Pad);
        ImGui.Unindent(card.Inside);
        CardClose(card, stripe);
    }

    // Minus and plus at the ends, the number between them (drag it, or double-click to type), and where there's
    // a choice of what to count, an arrow for it.
    private bool CountRow(string id, ref int value, int least, string unit, System.Action? choices)
    {
        var button = ImGui.GetFrameHeight();
        var gap = 3f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var room = ImGui.GetContentRegionAvail().X;
        var before = value;
        var step = ImGui.GetIO().KeyShift ? 10 : 1;
        var minus = ImGui.Button($"-##{id}", new Vector2(button, button));
        Tip("Fewer (hold Shift for 10)");
        if (minus)
            value -= step;
        ImGui.SameLine(0f, gap);
        ImGui.SetNextItemWidth(room - (button * (choices == null ? 2 : 3)) - (gap * (choices == null ? 2 : 3)));
        ImGui.DragInt($"##n{id}", ref value, 0.2f, least, 9999, value == 0 ? "No limit" : $"%d {unit}");
        Tip(least == 0 ? "How many before it stops. \u221e is no limit. Drag, or double-click to type." : "How many to get. Drag, or double-click to type.");
        if (choices != null)
        {
            ImGui.SameLine(0f, gap);
            choices();
        }

        ImGui.SameLine(0f, gap);
        var plus = ImGui.Button($"+##{id}", new Vector2(button, button));
        Tip("More (hold Shift for 10)");
        if (plus)
            value += step;

        value = Math.Clamp(value, least, 9999);
        return value != before;
    }

    private string HeadingOf(List<MapEntity> group)
    {
        if (wants.TryGetValue(group[0].GroupKey, out var want) && ItemsAt(group).Any(want.Items.Contains))
            return "Items";
        if (group[0].Category is not (EntityCategory.Monster or EntityCategory.HuntMark))
            return "Others";
        return huntDrops.GetValueOrDefault(group[0].Name) == 0 ? "Monsters" : "Items";
    }

    // Unticks entries along with what was picked in them, so it doesn't come back with the next tick.
    private void Untick(List<string> keys)
    {
        foreach (var key in keys)
        {
            if (groupedEntities.TryGetValue(key, out var group))
                huntDrops.Remove(group[0].Name);
            if (wants.TryGetValue(key, out var want))
                want.Items.Clear();
            markedByItem.Remove(key);
            selectedGroups.Remove(key);
        }

        log.Information("[Lists] Unticked {0} from the Lantern window; {1} left.", keys.Count, selectedGroups.Count);
    }

    // The header's button: every entry, in this zone or another, and the hunt bills.
    private void UntickEverything()
    {
        Untick(selectedGroups.ToList());
        if (config.PanelShowBills && !Manual)
            UntickAllBills();
    }

    // A muted line to click, at the right end of the line before it.
    private bool RightLink(string label)
    {
        var text = label.Split("##")[0];
        var size = ImGui.CalcTextSize(text);
        var right = ImGui.GetWindowContentRegionMax().X - size.X;
        ImGui.SameLine();
        ImGui.SetCursorPosX(Math.Max(right, ImGui.GetCursorPosX()));
        var at = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(label, size);
        ImGui.GetWindowDrawList().AddText(at, ImGui.GetColorU32(ImGui.IsItemHovered() ? PanelAccent : PanelMuted), text);
        return clicked;
    }

    // A short note at the right end of a closed row.
    // At a row's right end: what there is to say, then the \u00d7 that unticks just this one.
    private bool RowClose(string id, string aside)
    {
        var size = ImGui.GetFrameHeight() * 0.8f;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var wide = size + (aside.Length > 0 ? ImGui.CalcTextSize(aside).X + gap : 0f);
        var right = ImGui.GetWindowContentRegionMax().X - wide;
        ImGui.SameLine();
        ImGui.SetCursorPosX(Math.Max(right, ImGui.GetCursorPosX()));
        if (aside.Length > 0)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(PanelMuted, aside);
            ImGui.SameLine();
        }

        var clicked = Theme.AccentIcon($"##drop{id}", FontAwesomeIcon.Times, PanelMuted, PanelAccent, size);
        if (ImGui.IsItemHovered())
            Hint.Text("Unselect this one");
        return clicked;
    }

    // One ticked item off; the last one out of a spot takes the spot with it.
    private void UntickItem(string key, uint item)
    {
        if (!wants.TryGetValue(key, out var want))
            return;

        want.Items.Remove(item);
        log.Information("[Lists] Unticked {0} from the Lantern window.", ItemName(item));
        if (want.Items.Count == 0)
            Untick(new List<string> { key });
    }

    private void DrawHuntRow(List<MapEntity> group, int rows, uint drop, bool several)
    {
        var key = group[0].GroupKey;
        var category = group[0].Category;
        var name = drop == 0 ? group[0].Name : ItemTitle(drop);
        var kills = huntAmounts.GetValueOrDefault(group[0].Name);
        var up = group.Count(e => e.HasPosition) - seen.DeadSpots(group).Count;
        var unit = drop == 0 ? "kills" : "items";
        var id = $"kill{key}";
        var under = drop == 0 ? $"{up} up" : $"from {group[0].Name} \u00b7 {up} up \u00b7 have {SessionStats.Carried(drop)}";

        var card = TargetOpen(group, name, under, $"name|{key}", NameKind(category), key, several ? kills : null, unit, id,
            rows > 1, out var open, out var gone);

        if (open || !several)
        {
            var monsters = group.Select(e => e.DataId).Distinct().ToList();
            var picked = drop;
            System.Action? choices = !monsters.Any(m => MonsterDrops.Of(m).Any()) ? null : () =>
            {
                if (DropArrow(group[0].Name, monsters, ref picked))
                    huntDrops[group[0].Name] = picked;
            };
            if (CountRow(id, ref kills, 0, unit, choices))
                huntAmounts[group[0].Name] = kills;
        }

        void Note(string text, Vector4 colour, string styleKey, string label) =>
            PanelLine(text, colour, styleKey, label, false, ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);

        if (category == EntityCategory.HuntMark && SpecialMarks.For(group[0].DataId, dataManager) is { } special)
        {
            Note(MarkLine(group[0].DataId, special), PanelAccent, "items", "Item notes");
            if (!Manual && (special.Work != SpecialMarks.Work.None || MarkFates.For(group[0].DataId, dataManager) != null)
                && Theme.SmallButton($"Do that##panel{key}"))
                DoMark(key, group);
            Tip("Do what makes this mark appear.");
        }

        var waits = config.ShowRespawnRing ? seen.Waits(group).ToList() : null;
        var mark = config.ShowRespawnRing ? seen.MarkNote(group) : string.Empty;
        if (mark.Length > 0 || waits is { Count: > 0 })
        {
            Note(mark.Length > 0 ? mark : $"next back {Clock(waits!.Min())}", PanelAccent, "timers", "Respawn timers");
            Tip(mark.Length > 0 ? "What is known about this mark." : "When the next dead one should be back.");
        }

        TargetClose(card, ColorFor(group[0]));
        if (gone)
            Untick(new List<string> { key });
    }

    // The arrow beside the number: what to count, kills or one of the drops.
    private bool DropArrow(string id, IEnumerable<uint> monsters, ref uint item)
    {
        var side = ImGui.GetFrameHeight();
        if (Theme.AccentIcon($"##count{id}", FontAwesomeIcon.ChevronDown, PanelMuted, PanelAccent, side))
            ImGui.OpenPopup($"##countpick{id}");
        if (ImGui.IsItemHovered())
            Hint.Text(item == 0 ? "Counting kills. Click to count a drop." : $"Counting {ItemTitle(item)}");

        var picked = item;
        if (ImGui.BeginPopup($"##countpick{id}"))
        {
            foreach (var choice in monsters.SelectMany(MonsterDrops.Of).Distinct().Prepend(0u))
            {
                if (ImGui.Selectable(choice == 0 ? "Count kills" : $"Count {ItemTitle(choice)}##{choice}", item == choice))
                    picked = choice;
            }

            Hint.MenuRow();
            ImGui.EndPopup();
        }

        if (picked == item)
            return false;

        item = picked;
        log.Information("[Farm] {0} chosen to count for {1}.", picked == 0 ? "Kills" : ItemTitle(picked), id);
        return true;
    }

    // What the control just drawn does, on hover.
    private static void Tip(string text)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Hint.Text(text);
    }

    private static string Clock(TimeSpan wait) => $"{(int)wait.TotalMinutes}:{wait.Seconds:00}";

    // Where each draggable row starts, noted as they're drawn: letting go anywhere on a row counts.
    private readonly List<(string Id, float Top)> dropRows = new();

    // While dragging, a line shows where the row will land. Returns the row it was let go on.
    private string? DropRow(string dragging)
    {
        var mouse = ImGui.GetMousePos();
        var left = ImGui.GetWindowPos().X;
        var bottom = ImGui.GetCursorScreenPos().Y;
        var slack = ImGui.GetFrameHeight();
        if (dropRows.Count == 0 || mouse.X < left || mouse.X > left + ImGui.GetWindowSize().X
            || mouse.Y < dropRows[0].Top - slack || mouse.Y > bottom + slack)
            return null;

        var onto = Math.Max(dropRows.FindLastIndex(r => r.Top <= mouse.Y), 0);
        var from = dropRows.FindIndex(r => r.Id == dragging);
        if (from < 0 || dropRows[onto].Id == dragging)
            return null;

        // Above the row when moving up, under it when moving down.
        var at = onto < from ? dropRows[onto].Top : onto + 1 < dropRows.Count ? dropRows[onto + 1].Top : bottom;
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.GetWindowDrawList().AddLine(new Vector2(left + (6f * scale), at - scale),
            new Vector2(left + ImGui.GetWindowSize().X - (6f * scale), at - scale), ImGui.GetColorU32(Theme.AccentText), 2f * scale);
        return ImGui.IsMouseReleased(ImGuiMouseButton.Left) ? dropRows[onto].Id : null;
    }

    private void MoveTicked(string moved, string onto)
    {
        var to = tickOrder.IndexOf(onto);
        if (to < 0 || moved == onto || !tickOrder.Remove(moved))
            return;

        tickOrder.Insert(to, moved);
        log.Information("[Lists] Order is now {0}.", string.Join(", ", tickOrder));
    }

    // The dot and the name. Dragging one onto another row changes which goes first.
    private void RowName(string name, string key, List<MapEntity> group, int rows, string styleKey, string label)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.AlignTextToFramePadding();
        var at = ImGui.GetCursorScreenPos();
        var middle = at + new Vector2(6f * scale, ImGui.GetFrameHeight() / 2f);
        var tint = ImGui.GetColorU32(ColorFor(group[0]));
        if (!Icons.Draw(ImGui.GetWindowDrawList(), middle, 6f * scale, IconOf(key), tint, 0, 0f))
            ImGui.GetWindowDrawList().AddCircleFilled(middle, 4f * scale, tint);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (18f * scale));
        PanelLine(name, PanelText, styleKey, label);
        if (rows < 2)
            return;

        dropRows.Add((key, at.Y));
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem))
            return;

        if (dragRow == null)
            Hint.Text("Drag to change the order");
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            dragRow = key;
    }

    private void RowNote(string text, Vector4 color, string key, string label)
    {
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (14f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale));
        PanelLine(text, color, key, label);
    }

    // Minus, the number (drag it, or double-click to type) and plus, at the right end of the row. Shift steps by 10.
    private bool Stepper(string id, ref int value, int least, string unit)
    {
        var button = ImGui.GetFrameHeight();
        var box = ImGui.GetFontSize() * 2.6f;
        var gap = 2f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var width = (2 * button) + box + (2 * gap) + Math.Max(ImGui.CalcTextSize("kills").X, ImGui.CalcTextSize("items").X) + ImGui.GetStyle().ItemSpacing.X;
        var right = ImGui.GetWindowContentRegionMax().X;
        ImGui.SameLine();
        // Beside the name when there is room, on a line of its own when there isn't.
        if (ImGui.GetCursorPosX() > right - width)
            ImGui.NewLine();
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), right - width));

        var changed = StepperBox(id, ref value, least);
        ImGui.SameLine();
        ImGui.TextColored(PanelMuted, unit);
        return changed;
    }

    private bool StepperBox(string id, ref int value, int least)
    {
        var button = ImGui.GetFrameHeight();
        var box = ImGui.GetFontSize() * 2.6f;
        var gap = 2f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var before = value;
        var step = ImGui.GetIO().KeyShift ? 10 : 1;
        var minus = ImGui.Button($"-##{id}", new Vector2(button, button));
        Tip("Fewer (hold Shift for 10)");
        if (minus)
            value -= step;
        ImGui.SameLine(0f, gap);
        ImGui.SetNextItemWidth(box);
        ImGui.DragInt($"##n{id}", ref value, 0.2f, least, 9999, value == 0 ? "\u221e" : "%d");
        Tip(least == 0 ? "How many before it stops. \u221e is no limit. Drag, or double-click to type." : "How many to get. Drag, or double-click to type.");
        ImGui.SameLine(0f, gap);
        var plus = ImGui.Button($"+##{id}", new Vector2(button, button));
        Tip("More (hold Shift for 10)");
        if (plus)
            value += step;

        value = Math.Clamp(value, least, 9999);
        return value != before;
    }

    // Farm, Gather or Fish for what's ticked, then Route and Clear.
    // Everything ticked, each with a cross to take it off; it stays open while you pick.
    private void DrawUnselectList()
    {
        if (!ImGui.BeginPopup("##unselect"))
            return;

        using var plain = Fonts.Plain();
        var size = ImGui.GetFrameHeight() * 0.85f;
        string? gone = null;
        foreach (var key in InOrder().Where(selectedGroups.Contains))
        {
            if (Theme.AccentIcon($"##untick{key}", FontAwesomeIcon.Times, Theme.Muted, Theme.AccentText, size))
                gone = key;
            ImGui.SameLine();
            // Entries ticked in another zone have no name to hand here.
            ImGui.TextUnformatted(groupedEntities.TryGetValue(key, out var group) ? group[0].Name : "Ticked in another zone");
        }

        if (gone != null)
        {
            selectedGroups.Remove(gone);
            log.Information("[Lists] Unselected one entry; {0} left.", selectedGroups.Count);
        }

        ImGui.Separator();
        if (ImGui.MenuItem("Unselect all"))
        {
            selectedGroups.Clear();
            log.Information("Selection cleared.");
        }

        if (selectedGroups.Count == 0)
            ImGui.CloseCurrentPopup();
        plain?.Dispose();
        Hint.MenuRow();
        ImGui.EndPopup();
    }

    // What can be started with what's ticked, in a card of its own.
    private void DrawPanelActions(List<List<MapEntity>> ticked)
    {
        var monsters = Ticked(EntityCategory.Monster, EntityCategory.HuntMark);
        var nodes = Ticked(EntityCategory.Mining, EntityCategory.Botany);
        var fates = Ticked(EntityCategory.Fate, EntityCategory.Fate);
        // Fishing is one spot at a time: the first in your order with fish ticked.
        var spot = InOrder().FirstOrDefault(k => groupedEntities.TryGetValue(k, out var g)
            && g[0].Category == EntityCategory.Fishing && wants.TryGetValue(k, out var w) && w.Items.Count > 0);
        // Without automation, walking to the nearest ticked gathering or fishing spot is the one job.
        var walk = !Manual ? new List<MapEntity>()
            : spot == null ? nodes : nodes.Concat(groupedEntities[spot]).ToList();
        var any = Manual ? walk.Count > 0 : monsters.Count > 0 || nodes.Count > 0 || fates.Count > 0 || spot != null;
        if (!any && selectedGroups.Count < 2)
            return;

        int Count(params EntityCategory[] kinds) => ticked.Count(g => kinds.Contains(g[0].Category));
        ImGui.Spacing();
        // Sorts the ticked entries so each is the nearest to the one before.
        if (selectedGroups.Count > 1)
        {
            if (RightLink("Shortest route##route"))
                ShortRoute();
            if (ImGui.IsItemHovered())
                Hint.Text("Order by shortest travel: nearest next");
        }

        bool Start(string label, string what)
        {
            var clicked = Theme.Button($"{label}##start", new Vector2(ImGui.GetContentRegionAvail().X, 0f), on: true);
            Tip(what);
            return clicked;
        }

        string All(string what, params EntityCategory[] kinds) => Count(kinds) > 1 ? $"{what} all {Count(kinds)}" : what;

        if (walk.Count > 0 && Start("Move to", "Walk to the nearest ticked spot."))
            MoveTo(walk);

        if (!Manual && monsters.Count > 0 && Start(All("Farm", EntityCategory.Monster, EntityCategory.HuntMark), "Kill the ticked monsters until each number is reached."))
            StartFarm(monsters);

        if (!Manual && nodes.Count > 0 && Start(All("Gather", EntityCategory.Mining, EntityCategory.Botany), "Go round the ticked nodes and gather."))
        {
            var items = InOrder().Where(k => wants.ContainsKey(k) && nodes.Any(n => n.GroupKey == k))
                .SelectMany(k => wants[k].Items).Distinct().ToList();
            if (items.Count == 0)
                StartGather(nodes);
            else
                StartGather(nodes, items, config.GatherAmount);
        }

        if (!Manual && fates.Count > 0 && Start("Do FATE", "Go to the ticked FATE and fight it."))
            StartFate(fates);

        if (!Manual && spot != null && Start("Fish", "Go to the ticked fishing spot and fish."))
        {
            var group = groupedEntities[spot];
            StartFish(group[0], ItemsAt(group).Where(wants[spot].Items.Contains).ToList(), wants[spot].Amount);
        }

        if (!Manual && fates.Count > 0)
        {
            ChainBox();
            DrawFateChoices();
        }
    }

    private void ChainBox()
    {
        var chain = config.ChainFates;
        var ticked = ImGui.Checkbox("Keep doing FATEs##chain", ref chain);
        Tip("When one FATE ends, go on to the next.");
        if (!ticked)
            return;

        config.ChainFates = chain;
        saveConfig();
        log.Information("[Fate] Going on to the next one: {0}.", chain);
    }

    // The special mark whose condition is being worked on.
    private string? markJob;

    // The condition, with when the sky or clock will allow it, and your own kills towards it.
    private string MarkLine(uint nameId, SpecialMarks.Mark mark)
    {
        var line = mark.Condition;
        var sky = Sky.Note(nameId, clientState.TerritoryType, dataManager);
        if (sky.Length > 0)
            line += $" \u00b7 {sky}";
        if (mark.Work == SpecialMarks.Work.Kill)
        {
            var mine = farm.Session.Kills.Where(k => mark.Targets.Contains(k.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            line += " \u00b7 yours: " + (mine.Count == 0 ? "0" : string.Join(", ", mine.Select(k => $"{k.Name} {k.Count} of {mark.Count}")));
        }

        return line;
    }

    // Does whatever an S rank needs, where that is something Lantern can do.
    private void DoMark(string key, List<MapEntity> group)
    {
        if (Offer(group[0].Name, () => DoMark(key, group)))
            return;

        if (Manual)
            return;

        if (MarkFates.For(group[0].DataId, dataManager) is { } plan)
        {
            StartMarkFates(plan);
            markJob = key;
            return;
        }

        if (SpecialMarks.For(group[0].DataId, dataManager) is not { Work: not SpecialMarks.Work.None } mark)
            return;

        log.Information("[Hunt] {0}: {1}.", group[0].Name, mark.Condition);
        if (mark.Work == SpecialMarks.Work.Walk)
        {
            var spots = group.Where(e => e.HasPosition).Select(e => e.World).ToList();
            if (spots.Count > 0)
            {
                stoppedHere = true;
                StopAll();
                Patrol.Start(spots, mark.Targets.Length > 0 ? mark.Targets[0] : string.Empty);
                markJob = key;
                return;
            }
        }
        if (mark.Work == SpecialMarks.Work.Kill)
        {
            var ids = SpecialMarks.Monsters(mark, dataManager);
            var monsters = entities.Where(e => e.Category == EntityCategory.Monster && ids.Contains(e.DataId) && e.HasPosition).ToList();
            if (monsters.Count > 0)
            {
                foreach (var name in monsters.Select(e => e.Name).Distinct())
                {
                    huntAmounts[name] = mark.Count;
                    huntDrops.Remove(name);
                }

                StartFarm(monsters, own: true);
                markJob = key;
                return;
            }
        }
        else
        {
            var items = SpecialMarks.Items(mark, dataManager);
            var places = entities.Where(e => e.HasPosition && (mark.Work == SpecialMarks.Work.Fish
                    ? e.Category == EntityCategory.Fishing
                    : e.Category is EntityCategory.Mining or EntityCategory.Botany))
                .GroupBy(e => e.GroupKey).Select(g => g.ToList())
                .Where(g => ItemsAt(g).Any(items.Contains)).ToList();
            if (places.Count > 0)
            {
                var wanted = ItemsAt(places[0]).Where(items.Contains).ToList();
                foreach (var item in wanted)
                    itemAmounts[item] = mark.Count;
                if (mark.Work == SpecialMarks.Work.Fish)
                    StartFish(places[0][0], wanted, mark.Count);
                else
                    StartGather(places.Where(g => ItemsAt(g).Any(wanted.Contains)).SelectMany(g => g).ToList(), wanted, mark.Count);
                markJob = key;
                return;
            }
        }

        navStatus = $"Nothing in this zone's lists for: {mark.Condition}.";
    }

    // Whether a special mark or boss FATE is up, and if not, what is published about when it comes back.
    private (string Text, bool Up)? SpecialStatus(List<MapEntity> group)
    {
        if (group[0].Category == EntityCategory.Fate && SpecialFates.Named(group[0].Name) is { } boss)
        {
            if (LiveFate(group) is { } live)
                return ($"Up now \u00b7 {Clock(TimeSpan.FromSeconds(Math.Max((int)live.TimeRemaining, 0)))} left", true);
            return ($"{boss.Respawn}. {boss.Plan.Condition}.", false);
        }

        if (group[0].Category != EntityCategory.HuntMark || group[0].Rank != "S" || SpecialMarks.For(group[0].DataId, dataManager) is not { } mark)
            return null;

        if (objectTable.Any(o => o is Dalamud.Game.ClientState.Objects.Types.IBattleNpc { IsDead: false } npc && npc.NameId == group[0].DataId))
            return ("Up now, near you", true);

        var window = mark.From == mark.To ? $"{mark.From} h" : $"{mark.From}-{mark.To} h";
        return ($"Comes back {window} after it dies.", false);
    }

    /// <summary>Warnings, history and the rest around a run.</summary>
    public Extras? Extras { get; set; }

    /// <summary>Walks a mark's spawn points.</summary>
    public Patrol Patrol { get; set; } = null!;

    /// <summary>Picks up where Pause left off, or holds everything.</summary>
    public void PauseRuns(bool pause)
    {
        ForgetHeld();
        if (pause)
        {
            farm.Pause();
            Fates.Pause();
        }
        else
        {
            farm.Resume();
            Fates.Resume();
        }
    }

    /// <summary>Goes to do the closest FATE.</summary>
    public void DoNearestFate()
    {
        // The chat command comes here too, so the switch is checked here and not only on the buttons.
        if (Manual)
        {
            navStatus = "Automation is off. Turn it on in Settings, under General.";
            switcher.Say?.Invoke(navStatus);
            return;
        }

        if (Offer("Nearest FATE", DoNearestFate))
            return;

        stoppedHere = true;
        StopAll();
        if (!Fates.StartNearest())
            navStatus = "No FATE is running that you can do.";
    }

    /// <summary>Does the FATEs; set up by the plugin.</summary>
    public FateRunner Fates { get; set; } = null!;

    private void StartMarkFates(MarkFates.Plan plan)
    {
        if (Manual)
            return;

        if (Offer(plan.Title, () => StartMarkFates(plan)))
            return;

        stoppedHere = true;
        DropShopping();
        StopAll();
        queue.Clear();
        queueRunning = false;
        navStatus = string.Empty;
        Fates.Start(plan);
    }

    private void StartFate(List<MapEntity> group)
    {
        if (Manual)
            return;

        if (SpecialFates.Named(group[0].Name) is { } boss)
        {
            StartMarkFates(boss.Plan);
            return;
        }

        if (Offer($"FATE: {group[0].Name}", () => StartFate(group)))
            return;

        travel = null;
        queue.Clear();
        queueRunning = false;
        stoppedHere = true;
        DropShopping();
        farm.Stop();
        gather.Stop();
        fish.Stop();
        attune.Stop();
        repairing.Stop();
        movingGroup = null;
        movePaused = false;
        navigation.Stop();
        navStatus = string.Empty;
        Fates.Start((ushort)group[0].DataId, group[0].Name);
    }

    // What you had when the running job began, to sum it up when it stops.
    private (DateTime At, int Kills, Dictionary<uint, int> Items)? jobStart;
    private List<string>? summary;
    private bool jobHadFates;

    private static unsafe Dictionary<uint, int> BagCounts()
    {
        var counts = new Dictionary<uint, int>();
        var inventory = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance();
        if (inventory == null)
            return counts;

        foreach (var type in new[] { FFXIVClientStructs.FFXIV.Client.Game.InventoryType.Inventory1, FFXIVClientStructs.FFXIV.Client.Game.InventoryType.Inventory2,
            FFXIVClientStructs.FFXIV.Client.Game.InventoryType.Inventory3, FFXIVClientStructs.FFXIV.Client.Game.InventoryType.Inventory4,
            FFXIVClientStructs.FFXIV.Client.Game.InventoryType.Crystals })
        {
            var container = inventory->GetInventoryContainer(type);
            if (container == null)
                continue;

            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->ItemId != 0)
                    counts[slot->ItemId] = counts.GetValueOrDefault(slot->ItemId) + (int)slot->Quantity;
            }
        }

        return counts;
    }

    // Set when the window ended a job itself (you pressed stop, or started something else), so it isn't cheered.
    private bool stoppedHere;
    private string jobKind = string.Empty;

    private void WatchJob()
    {
        var running = farm.Name != null || gather.Active || fish.Active || Fates.Active || Patrol.Active;
        jobHadFates |= Fates.Active;
        if (running)
            jobKind = fish.Active ? "Fishing" : gather.Active ? "Gathering" : jobHadFates || Fates.Active ? "FATEs" : "Hunting";
        if (running)
            Extras?.Running(Fates.Active ? Fates.Problem : farm.Name != null ? farm.Problem : gather.Active ? gather.Problem : string.Empty);
        if (running && jobStart == null)
        {
            Extras?.Started(Fates.Active);
            jobHadFates = Fates.Active;
            stoppedHere = false;
            jobStart = (DateTime.UtcNow, farm.Session.Kills.Sum(k => k.Count), BagCounts());
            summary = null;
            return;
        }

        if (running || jobStart is not { } start)
            return;

        jobStart = null;
        var took = DateTime.UtcNow - start.At;
        // Finished by itself: your pixel self is pleased about it.
        if (!stoppedHere && took.TotalSeconds >= 3)
        {
            selfTrick = selfChance.Next(3) switch { 0 => SelfTrick.Cheer, 1 => SelfTrick.Heart, _ => SelfTrick.Sparkle };
            selfTrickAt = ImGui.GetTime();
            log.Information("[Sky] Job finished: your pixel self reacts ({0}).", selfTrick);
        }

        stoppedHere = false;
        // Something stopped before it got going isn't worth summing up.
        if (took.TotalSeconds < 10)
            return;

        var kills = farm.Session.Kills.Sum(k => k.Count) - start.Kills + (jobHadFates ? Fates.Kills : 0);
        var lines = new List<string> { $"{Clock(took)} \u00b7 {kills} kills" };
        if (jobHadFates && Fates.Finished > 0)
            lines.Add($"{Fates.Finished} FATEs");
        lines.AddRange(BagCounts().Select(c => (Item: c.Key, Gained: c.Value - start.Items.GetValueOrDefault(c.Key)))
            .Where(c => c.Gained > 0).OrderByDescending(c => c.Gained).Take(8)
            .Select(c => $"+{c.Gained} {ItemTitle(c.Item)}"));
        summary = lines;
        Extras?.Ended(lines, jobKind);
        log.Information("[Summary] {0}", string.Join("; ", lines));
    }

    private void DrawSummary()
    {
        if (summary == null)
            return;

        PanelLine("Last run", PanelAccent, "session", "Session");
        foreach (var line in summary)
            PanelLine(line, PanelText, "session", "Session");
        var seenIt = Theme.SmallButton("OK##summary");
        Tip("Put this away.");
        if (seenIt)
            summary = null;
    }

    // Numbers being changed on a running job. They take effect once let go, so a drag past a low number can't end it.
    private readonly Dictionary<string, int> runEdits = new(StringComparer.OrdinalIgnoreCase);

    // A progress line with its own minus, number and plus.
    private void RunRow(string text, string id, int current, int least, string unit)
    {
        ImGui.AlignTextToFramePadding();
        PanelLine(text, PanelText, "goal", "Farm goal");
        var value = runEdits.GetValueOrDefault(id, current);
        if (Stepper($"run{id}", ref value, least, unit))
            runEdits[id] = value;
    }

    // The monster being dragged up or down the running farm.
    private string? runDrag;

    private readonly record struct Card(Vector2 Start, float StartX, float Width, float Pad, float Inside);

    // A monster's card: open it, draw its lines indented by Inside, then close it to paint the box behind.
    private Card CardOpen()
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var card = new Card(ImGui.GetCursorScreenPos(), ImGui.GetCursorPosX(), ImGui.GetContentRegionAvail().X, 7f * scale, 12f * scale);
        var draw = ImGui.GetWindowDrawList();
        // The box is drawn after its contents, once their height is known.
        draw.ChannelsSplit(2);
        draw.ChannelsSetCurrent(1);
        ImGui.BeginGroup();
        ImGui.Dummy(new Vector2(card.Width, card.Pad - ImGui.GetStyle().ItemSpacing.Y));
        return card;
    }

    // The top line: a grip when it can be moved, the name, and a count at the right. True when pressed to drag.
    private bool CardTitle(Card card, string name, Vector4 colour, string styleKey, string label, string aside, bool grip)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var draw = ImGui.GetWindowDrawList();
        ImGui.SetCursorPosX(card.StartX + card.Inside);
        var top = ImGui.GetCursorScreenPos();
        if (grip)
        {
            var line = ImGui.GetTextLineHeight();
            for (var i = -1; i <= 1; i++)
            {
                var y = top.Y + (line / 2f) + (i * 4f * scale);
                draw.AddLine(new Vector2(top.X, y), new Vector2(top.X + (10f * scale), y), ImGui.GetColorU32(PanelMuted), 1.5f * scale);
            }

            ImGui.SetCursorPosX(card.StartX + card.Inside + (17f * scale));
        }

        PanelLine(name, colour, styleKey, label);
        var right = card.StartX + card.Width - card.Pad - ImGui.CalcTextSize(aside).X;
        ImGui.SameLine();
        // Beside the name when there is room, under it when there isn't.
        if (ImGui.GetCursorPosX() > right)
            ImGui.NewLine();
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), right));
        PanelLine(aside, PanelMuted, "counts", "Counts");

        return grip && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
            && ImGui.IsMouseHoveringRect(card.Start, new Vector2(card.Start.X + card.Width, ImGui.GetItemRectMax().Y));
    }

    private void CardClose(Card card, Vector4 stripe)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.Dummy(new Vector2(card.Width, card.Pad - ImGui.GetStyle().ItemSpacing.Y));
        ImGui.EndGroup();

        var draw = ImGui.GetWindowDrawList();
        var end = new Vector2(card.Start.X + card.Width, ImGui.GetItemRectMax().Y);
        draw.ChannelsSetCurrent(0);
        var framed = config.Look("cards");
        var round = (framed.Rounding ?? 6f) * scale;
        draw.AddRectFilled(card.Start, end, ImGui.GetColorU32(Looks.Card), round);
        draw.AddRectFilled(card.Start, new Vector2(card.Start.X + (4f * scale), end.Y), ImGui.GetColorU32(stripe), round, ImDrawFlags.RoundCornersLeft);
        if (framed.Thickness is > 0f)
        {
            var thick = framed.Thickness.Value * scale;
            draw.AddRect(card.Start, end, ImGui.GetColorU32(framed.Colour ?? Theme.Pink), round, ImDrawFlags.None, thick);
            if (framed.StrokeWidth is > 0f)
            {
                var wide = framed.StrokeWidth.Value * scale;
                var out_ = new Vector2((thick + wide) / 2f);
                draw.AddRect(card.Start - out_, end + out_, ImGui.GetColorU32(framed.Stroke ?? Black), round, ImDrawFlags.None, wide);
            }
        }
        draw.ChannelsMerge();
    }

    // The card's second line: how many, then what to count. True when the number changed.
    private bool CardNumbers(Card card, string id, ref int value, string unit, List<MapEntity> theirs, string dropId, ref uint item, out bool picked)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.SetCursorPosX(card.StartX + card.Inside);
        var changed = StepperBox(id, ref value, 0);
        ImGui.SameLine(0f, 8f * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PanelMuted, unit);
        picked = false;
        // What to count is behind a small arrow: a box with words in it was cut off in the narrow window.
        if (theirs.Any(e => MonsterDrops.Of(e.DataId).Any()))
        {
            ImGui.SameLine(0f, 6f * scale);
            picked = DropArrow(dropId, theirs.Select(e => e.DataId).Distinct(), ref item);
        }

        return changed;
    }

    // One farmed monster: its name and count, then how many to do and what to count. With more than one, the top
    // line drags it up or down the order.
    private void FarmCard((string Name, int Have, int Limit, uint Item) m, int place, bool several, List<List<MapEntity>> ticked)
    {
        var theirs = ticked.SelectMany(g => g).Where(e => string.Equals(e.Name, m.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        var count = m.Limit > 0 ? $"{Math.Min(m.Have, m.Limit)} of {m.Limit}" : $"{m.Have}";
        count += m.Item == 0 ? " killed" : " got";
        // One farmed for something it drops goes by that item's name.
        var title = m.Item == 0 ? m.Name : ItemTitle(m.Item);

        var card = CardOpen();
        var over = CardTitle(card, several ? $"{place}. {title}" : title, m.Name == runDrag ? PanelAccent : PanelText, "goal", "Farm goal", count, several);
        if (several)
            dropRows.Add((m.Name, card.Start.Y));
        if (over)
        {
            if (runDrag == null)
                Hint.Text("Drag to change which is farmed first");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                runDrag = m.Name;
        }

        var id = $"kill:{m.Name}";
        var value = runEdits.GetValueOrDefault(id, m.Limit);
        var item = m.Item;
        if (CardNumbers(card, $"run{id}", ref value, m.Item == 0 ? "kills" : "items", theirs, m.Name, ref item, out var picked))
            runEdits[id] = value;
        if (picked)
        {
            huntDrops[m.Name] = item;
            farm.SetTarget(m.Name, item, m.Limit);
        }

        CardClose(card, theirs.Count > 0 ? ColorFor(theirs[0]) : PanelAccent);
    }

    // How far the running job is, with its numbers still open to change.
    private void DrawRunning(List<List<MapEntity>> ticked)
    {
        if (Fates.Active)
        {
            Bar(Fates.Progress, 100);
            var left = Fates.TimeLeft > TimeSpan.Zero ? $" \u00b7 {Clock(Fates.TimeLeft)} left" : string.Empty;
            PanelLine($"{Fates.Progress}%{left}", PanelText, "goal", "Farm goal");
            PanelLine(Fates.Status, PanelMuted, "items", "Item notes");
            PanelLine($"{Fates.Finished} done \u00b7 {Fates.Kills} kills", PanelMuted, "counts", "Counts");
            PanelLine($"{Fates.GemsHeld} gemstones (+{Fates.GemsGained})", PanelMuted, "counts", "Counts");
            if (Fates.Plan is not { } plan)
            {
                ChainBox();
                DrawFateChoices();
            }
            else if (plan.InARow > 0)
                PanelLine($"{Fates.InARow} of {plan.InARow} in a row", PanelAccent, "timers", "Respawn timers");
            else if (plan.NoneFailedFor > TimeSpan.Zero)
                PanelLine($"{Clock(Fates.Unfailed)} of {Clock(plan.NoneFailedFor)} without a failure", PanelAccent, "timers", "Respawn timers");
        }
        else if (farm.Name != null)
        {
            var each = farm.PerMonster.ToList();
            if (farm.Goal > 0)
            {
                Bar(farm.Progress, farm.Goal);
                RunRow($"{farm.Progress} of {farm.Goal} {(farm.GoalItem == 0 ? "kills" : ItemTitle(farm.GoalItem))}",
                    "goal", farm.Goal, 1, farm.GoalItem == 0 ? "kills" : "items");
            }
            else if (each.Count > 0 && each.All(m => m.Limit > 0))
            {
                Bar(each.Sum(m => Math.Min(m.Have, m.Limit)), each.Sum(m => m.Limit));
            }
            else
            {
                // Counting items, the line says how many you've got; kills beside it.
                var got = each.Where(m => m.Item != 0).Select(m => $"{m.Have} {ItemTitle(m.Item)}").ToList();
                PanelLine(got.Count > 0 ? $"{string.Join(", ", got)} \u00b7 {farm.Kills} kills" : $"{farm.Kills} kills", PanelText, "goal", "Farm goal", false, 0f);
            }

            var place = 0;
            dropRows.Clear();
            foreach (var m in each.OrderBy(m => farm.Rank(m.Name)).ToList())
                FarmCard(m, ++place, each.Count > 1, ticked);

            if (runDrag != null && DropRow(runDrag) is { } under)
            {
                string? Key(string monster) => InOrder().Find(k => groupedEntities.TryGetValue(k, out var group)
                    && group.Any(e => e.Name.Equals(monster, StringComparison.OrdinalIgnoreCase)));
                if (Key(runDrag) is { } moved && Key(under) is { } target)
                    MoveTicked(moved, target);
            }

            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
                runDrag = null;

            var waits = config.ShowRespawnRing
                ? ticked.Where(g => g[0].Category is EntityCategory.Monster or EntityCategory.HuntMark).SelectMany(seen.Waits).ToList()
                : new List<TimeSpan>();
            if (waits.Count > 0)
                PanelLine($"next back {Clock(waits.Min())}", PanelAccent, "timers", "Respawn timers", true);
        }
        else if (gather.Active && gather.Wanted != 0)
        {
            Bar(gather.Got, gather.Amount);
            RunRow("Target", $"gather:{gather.Wanted}", gather.Amount, 1, "items");

            // The backup for a hidden item can be picked or changed while it runs.
            var wanted = gather.Wanted;
            var holding = ticked.FirstOrDefault(g => g[0].Category is EntityCategory.Mining or EntityCategory.Botany
                && ItemsAt(g).Contains(wanted));
            if (holding != null)
                DrawFallback(wanted, ItemsAt(holding));
        }
        else if (fish.Active && fish.Wanted != 0)
        {
            Bar(fish.Got, fish.Amount);
            RunRow("Target", $"fish:{fish.Wanted}", fish.Amount, 1, "items");
        }

        if (runEdits.Count > 0 && !ImGui.IsAnyItemActive())
            ApplyRunEdits();
    }

    private void ApplyRunEdits()
    {
        foreach (var (id, value) in runEdits)
        {
            var name = id[(id.IndexOf(':') + 1)..];
            if (id == "goal")
            {
                farm.Goal = value;
                log.Information("[Farm] Goal is now {0}.", value);
            }
            else if (id.StartsWith("kill:", StringComparison.Ordinal))
            {
                farm.SetTarget(name, farm.PerMonster.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)).Item, value);
                // Kept for the next time it is farmed.
                huntAmounts[name] = value;
            }
            else if (uint.TryParse(name, out var item))
            {
                if (id.StartsWith("gather:", StringComparison.Ordinal))
                    gather.SetAmount(item, value);
                else
                    fish.SetAmount(item, value);
                itemAmounts[item] = value;
            }
        }

        runEdits.Clear();
    }

    private void Bar(int done, int of)
    {
        var size = new Vector2(ImGui.GetContentRegionAvail().X, 6f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        var at = ImGui.GetCursorScreenPos();
        var list = ImGui.GetWindowDrawList();
        list.AddRectFilled(at, at + size, ImGui.GetColorU32(PanelText with { W = 0.12f }), size.Y / 2f);
        var part = of <= 0 ? 0f : Math.Clamp((float)done / of, 0f, 1f);
        if (part > 0f)
            list.AddRectFilled(at, at + new Vector2(size.X * part, size.Y), ImGui.GetColorU32(PanelAccent), size.Y / 2f);
        ImGui.Dummy(size);
    }

    private FishTimes? fishTimes;

    // Hovering a fish in the list: its size by the tug, its bait, and its timer with whether it can be caught now.
    private void DrawFishTooltip(uint item)
    {
        if (!Hint.Begin("tip:fish", "Fish details"))
            return;
        ImGui.TextColored(Theme.AccentText, ItemName(item));
        if (FishTips.Of(item) is not { } tip)
        {
            ImGui.TextColored(Theme.Muted, "No info");
        }
        else
        {
            var size = tip.Tug switch { "weak" => "Small", "strong" => "Medium", "legendary" => "Large", _ => "Size ?" };
            var timed = tip.Window.Length == 2 || tip.Weather.Length > 0 || tip.WeatherBefore.Length > 0;
            if (!timed)
            {
                ImGui.TextColored(Theme.Muted, tip.Intuition > 0 ? $"{size} - needs Intuition" : size);
            }
            else
            {
                fishTimes ??= new FishTimes(dataManager);
                var state = fishTimes.Of(item, clientState.TerritoryType, tip);
                var left = state.Change is { } change
                    ? change.TotalHours >= 1 ? $"{(int)change.TotalHours}h{change.Minutes:00}m" : $"{change.Minutes}:{change.Seconds:00}"
                    : string.Empty;
                var text = state.Up
                    ? $"UP{(left.Length > 0 ? $" for {left}" : string.Empty)}"
                    : $"not up{(left.Length > 0 ? $", in {left}" : string.Empty)}";
                if (tip.Intuition > 0)
                    text += ", needs Intuition";
                ImGui.TextColored(state.Up ? new Vector4(0.45f, 0.85f, 0.45f, 1f) : new Vector4(1f, 0.55f, 0.45f, 1f), $"{size} - {text}");
            }
        }


        if (FishTips.Of(item) is { } how && (how.Mooch > 0 || how.Bait > 0))
        {
            var used = how.Mooch > 0 ? how.Mooch : how.Bait;
            var have = SessionStats.Carried(used);
            ImGui.TextColored(have > 0 ? new Vector4(0.45f, 0.85f, 0.45f, 1f) : new Vector4(1f, 0.45f, 0.45f, 1f),
                $"{(how.Mooch > 0 ? "Mooch" : "Bait")}: {ItemName(used)} ({(have > 0 ? $"you have {have}" : "none")})");
        }

        ImGui.EndTooltip();
    }

    // Under a ticked fish: how it bites, its bait and whether you have it, and when it can be caught.
    private unsafe void DrawFishTip(uint item)
    {
        if (FishTips.Of(item) is not { } tip)
        {
            PanelLine("    No bite or bait info.", PanelMuted, "fishwhen", "Fish timing");
            return;
        }

        var tug = tip.Tug switch { "weak" => "! small fish", "strong" => "!! medium fish", "legendary" => "!!! large fish", _ => "Tug unknown" };
        var hook = tip.Hookset.Length > 0 ? $", {char.ToUpperInvariant(tip.Hookset[0])}{tip.Hookset[1..]} Hookset" : string.Empty;
        PanelLine($"    {tug}{hook}", PanelAccent, "tug", "Fish tug", true);

        var inventory = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance();
        var used = tip.Mooch > 0 ? tip.Mooch : tip.Bait;
        if (used > 0 && inventory != null)
        {
            var have = inventory->GetInventoryItemCount(used) + inventory->GetInventoryItemCount(used, true);
            var what = tip.Mooch > 0 ? "Mooch" : "Bait";
            PanelLine($"    {what}: {ItemName(used)} ({(have > 0 ? $"have {have}" : "none")})",
                have > 0 ? new Vector4(0.45f, 0.85f, 0.45f, 1f) : new Vector4(1f, 0.45f, 0.45f, 1f), "bait", "Bait");
        }

        var limits = new List<string>();
        if (tip.Window.Length == 2)
            limits.Add($"{tip.Window[0]}-{tip.Window[1]} ET");
        if (tip.Weather.Length > 0)
            limits.Add(WeatherNames(tip.Weather));
        if (tip.WeatherBefore.Length > 0)
            limits.Add($"after {WeatherNames(tip.WeatherBefore)}");
        if (tip.Intuition > 0)
            limits.Add($"Intuition {tip.Intuition}s");
        if (limits.Count > 0)
            PanelLine($"    Timed: {string.Join(", ", limits)}", PanelMuted, "fishwhen", "Fish timing");
    }

    private string WeatherNames(uint[] ids) => string.Join("/", ids
        .Select(id => dataManager.GetExcelSheet<Lumina.Excel.Sheets.Weather>().GetRowOrDefault(id)?.Name.ExtractText() ?? "?")
        .Distinct());

    private string setName = string.Empty;

    // Ticked entries saved under a name, to bring back in one click.
    private void DrawSavedSets()
    {
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.62f);
        ImGui.InputTextWithHint("##setname", "Name", ref setName, 40);
        ImGui.SameLine();
        if (Theme.Button("Save") && setName.Trim().Length > 0 && selectedGroups.Count > 0)
        {
            SaveSet(setName.Trim());
            setName = string.Empty;
        }

        if (Theme.Button("Paste a set code"))
        {
            if (ShareCodes.Read<ShareCodes.SavedSet>(ImGui.GetClipboardText(), "set") is { } code)
            {
                var set = ShareCodes.Clean(code);
                var title = set.Name;
                for (var n = 2; config.SavedSets.ContainsKey(title); n++)
                    title = $"{set.Name} {n}";
                config.SavedSets[title] = set.Keys.ToList();
                saveConfig();
                navStatus = $"Added the set '{title}'.";
            }
            else
            {
                navStatus = "The clipboard doesn't hold a set code.";
            }

            log.Information("[Sets] {0}", navStatus);
        }

        if (config.SavedSets.Count == 0)
            Theme.Wrapped("Tick some entries, name them and press Save.", Theme.Muted);

        foreach (var (name, keys) in config.SavedSets.ToList())
        {
            if (Theme.Button($"{name} ({keys.Count})##set{name}"))
            {
                selectedGroups.Clear();
                selectedGroups.UnionWith(keys);
                log.Information("[Sets] Loaded '{0}' ({1} entries).", name, keys.Count);
            }

            MenuDock.Next();
            if (ImGui.BeginPopupContextItem($"##setmenu{name}"))
            {
                using var plain = Fonts.Plain();
                MenuTitle($"Saved set: {name}");
                if (MenuRow(FontAwesomeIcon.Sync, "Replace with what's ticked") && selectedGroups.Count > 0)
                    SaveSet(name);
                if (MenuRow(FontAwesomeIcon.Copy, "Copy share code"))
                    ImGui.SetClipboardText(ShareCodes.Make("set", new ShareCodes.SavedSet(name, keys.ToArray())));
                ImGui.Separator();
                if (MenuRow(FontAwesomeIcon.Trash, "Delete", danger: true))
                {
                    config.SavedSets.Remove(name);
                    saveConfig();
                    log.Information("[Sets] Deleted '{0}'.", name);
                }

                plain?.Dispose();
                Hint.MenuRow();
                ImGui.EndPopup();
            }
        }

        if (config.SavedSets.Count > 0)
            Theme.Wrapped("Click a set to tick it. Right-click to replace or delete it.", Theme.Muted);
    }

    private void SaveSet(string name)
    {
        config.SavedSets[name] = selectedGroups.ToList();
        saveConfig();
        log.Information("[Sets] Saved '{0}' ({1} entries).", name, selectedGroups.Count);
    }

    private void DrawSession()
    {
        if (!farm.Session.Any || !Chevrons.Tree("This session"))
            return;

        foreach (var (name, count) in farm.Session.Kills)
            PanelLine($"{name}: {count} killed", PanelText, "session", "Session", false, 0f);

        var items = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        foreach (var (item, count) in farm.Session.Gained)
            PanelLine($"+{count} {items.GetRowOrDefault(item)?.Name.ExtractText() ?? $"Item {item}"}", PanelText, "session", "Session", false, 0f);

        if (Theme.SmallButton("Reset##session"))
            farm.Session.Reset();
        ImGui.TreePop();
    }

    // The undocked window's size before it was minimized.
    private Vector2? restoreSize;
    private bool restoreOnce;

    // "Will-o-Lantern" in the heading font, with the pink "o".
    private void DrawName()
    {
        using var font = settings.SidebarFont.Available ? settings.SidebarFont.Push() : null;
        ImGui.TextColored(Theme.Text, "Will-");
        ImGui.SameLine(0, 0);
        Theme.DanglingText("o", Theme.BrandPink);
        ImGui.SameLine(0, 0);
        ImGui.TextColored(Theme.Text, "-Lantern");
    }

    private void DrawTitle()
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var button = 22f * scale;
        var top = ImGui.GetCursorPos();
        var right = ImGui.GetWindowContentRegionMax().X;

        DrawName();

        var after = ImGui.GetCursorPos();
        ImGui.SetCursorPos(new Vector2(right - (button * 3) - (8f * scale), top.Y));
        DrawSwapSidesButton(button);

        ImGui.SetCursorPos(new Vector2(right - (button * 2) - (4f * scale), top.Y));
        if (Theme.ThemeButton("##sidetheme", config, button))
        {
            log.Information("[Settings] Theme {0}, season {1}, seasonal {2}.", config.Theme, config.Season,
                config.SeasonDecorations || config.HolidayDecorations == true ? "on" : "off");
            saveConfig();
        }

        ImGui.SetCursorPos(new Vector2(right - button, top.Y));
        DrawMinimizeButton(button);

        ImGui.SetCursorPos(new Vector2(after.X, Math.Max(after.Y, top.Y + button)));
        if (!Minimized)
            Theme.AccentBar();
    }

    // One click puts the window on the other side of the map; an undocked one goes back beside it.
    private void DrawSwapSidesButton(float button)
    {
        var toRight = config.Dock == SidebarDock.Left;
        if (Theme.IconCircle("##swapside", FontAwesomeIcon.ExchangeAlt, Theme.Text, button))
        {
            config.Dock = toRight ? SidebarDock.Right : SidebarDock.Left;
            // Beside the map again, if it had been unlocked from it.
            config.FreeFromMap = false;
            saveConfig();
            log.Information("[Lists] Sidebar moved to the {0} of the map.", toRight ? "right" : "left");
        }

        if (ImGui.IsItemHovered())
            Hint.Text((toRight ? "Move to the right of the map" : "Move to the left of the map") + "\nRight-click for options");
        MapTieMenu();
    }

    private void MapTieMenu()
    {
        MenuDock.Next();
        if (!ImGui.BeginPopupContextItem("##maptiemenu"))
            return;

        using var plain = Fonts.Plain();
        MenuTitle("Window");
        var unlocked = config.FreeFromMap;
        if (ImGui.Checkbox("Unlock from map", ref unlocked))
        {
            config.FreeFromMap = unlocked;
            saveConfig();
        }

        var keep = config.KeepWithoutMap;
        if (ImGui.Checkbox("Keep open when map is closed", ref keep))
        {
            config.KeepWithoutMap = keep;
            saveConfig();
        }

        plain?.Dispose();
        Hint.MenuRow();
        ImGui.EndPopup();
    }

    // The same for Lantern: the matching corner across the map, its nudge mirrored.
    private void SwapLanternSide()
    {
        config.StatusCorner = config.StatusCorner switch
        {
            MapCorner.UpperLeft => MapCorner.UpperRight,
            MapCorner.UpperRight => MapCorner.UpperLeft,
            MapCorner.LowerLeft => MapCorner.LowerRight,
            _ => MapCorner.LowerLeft,
        };
        config.StatusOffsetX = -config.StatusOffsetX;
        saveConfig();
        log.Information("[Lists] Lantern moved to the {0} corner.", config.StatusCorner);
    }

    private static float MinimizedWidth => (22f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale) + (ImGui.GetStyle().WindowPadding.X * 2f);

    private void DrawMinimizeButton(float button)
    {
        var minimized = Minimized;
        if (Theme.IconCircle("##min", minimized ? FontAwesomeIcon.Plus : FontAwesomeIcon.Minus, Theme.Text, button))
        {
            // In a dungeon, trial or raid it's only for this visit; your usual choice stays as it was.
            if (InDutyToClose)
            {
                dutyOpened = minimized;
            }
            else
            {
                config.ListMinimized = !minimized;
                saveConfig();
            }

            log.Information("[Lists] Sidebar {0}.", minimized ? "expanded" : "minimized");
        }

        if (ImGui.IsItemHovered())
            Hint.Text(minimized ? "Expand" : "Minimize");
    }

    // Minimized: the button, then the name read from top to bottom.
    private void DrawUprightTitle()
    {
        DrawMinimizeButton(22f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        DrawSwapSidesButton(22f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        ImGui.Spacing();
        using var font = settings.SidebarFont.Available ? settings.SidebarFont.Push() : null;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0f, -3f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale));
        const string name = "Will-o-Lantern";
        for (var i = 0; i < name.Length; i++)
        {
            var letter = name[i] == '-' ? "\u00b7" : name[i].ToString();
            ImGui.SetCursorPosX(Math.Max(0f, (ImGui.GetWindowWidth() - ImGui.CalcTextSize(letter).X) / 2f));
            // The "o" on its own is the pink one.
            ImGui.TextColored(i == 5 ? Theme.BrandPink : Theme.Text, letter);
        }

        ImGui.PopStyleVar();
    }

    private static readonly string[] DefaultOrder = { "npc", "monster", "hunt", "fate", "quest", "players", "aether", "gathering", "sight" };

    // The saved order, with anything it doesn't mention added at the end.
    private List<string> SectionOrder() =>
        config.ListOrder.Where(DefaultOrder.Contains).Concat(DefaultOrder).Distinct().ToList();

    // True when the zone has aether currents and you have every one of them.
    private bool AllCurrentsFound()
    {
        var currents = groupedEntities.Values.Where(g => g[0].Category == EntityCategory.AetherCurrent).ToList();
        return currents.Count > 0 && currents.All(g => Attuned(g[0]));
    }

    // The list being dragged by its header button, and where each list header was drawn this frame.
    private string? draggedSection;
    private readonly Dictionary<string, (float Top, float Bottom)> headerSpans = new();

    private void DrawSections()
    {
        headerSpans.Clear();
        sectionBox = null;
        if (SectionOrder().All(config.HiddenLists.Contains))
            Theme.Wrapped("Every list is hidden. Turn them back on in Settings.", Theme.Muted);

        var order = SectionOrder().Where(s => !config.HiddenLists.Contains(s) && (config.ShowEmptyLists || HasSomething(s))).ToList();
        var heading = string.Empty;
        foreach (var section in ListGroups.SelectMany(g => order.Where(g.Sections.Contains)))
        {
            if (GroupOf(section) != heading)
                GroupHeading(heading = GroupOf(section));

            switch (section)
            {
                case "npc":
                    var npcCount = groupedEntities.Values.Count(g => g[0].Category is EntityCategory.Npc or EntityCategory.Vendor
                        or EntityCategory.Repair or EntityCategory.CardPlayer);
                    if (Header($"NPCs ({npcCount})###NpcGroup", section, EntityCategory.Npc, EntityCategory.Vendor, EntityCategory.Repair, EntityCategory.CardPlayer))
                    {
                        ImGui.Indent();
                        DrawCategory(EntityCategory.Npc);
                        DrawTravelRow();
                        DrawCategory(EntityCategory.Vendor);
                        DrawCategory(EntityCategory.Repair);
                        DrawCategory(EntityCategory.CardPlayer);
                        ImGui.Unindent();
                    }

                    break;

                case "monster":
                    DrawCategory(EntityCategory.Monster, section);
                    break;

                case "hunt":
                    DrawCategory(EntityCategory.HuntMark, section);
                    break;

                case "fate":
                    DrawCategory(EntityCategory.Fate, section);
                    break;

                case "quest":
                    DrawQuestSection();
                    break;

                case "aether":
                    if (config.HideFoundCrystals && AllCurrentsFound())
                        break;
                    DrawCategory(EntityCategory.AetherCurrent, section);
                    break;

                case "gathering":
                    var gatheringCount = groupedEntities.Values
                        .Count(g => g[0].Category is EntityCategory.Mining or EntityCategory.Botany or EntityCategory.Fishing);
                    if (Header($"Gathering ({gatheringCount})###Gathering", section, EntityCategory.Mining, EntityCategory.Botany, EntityCategory.Fishing))
                    {
                        ImGui.Indent();
                        DrawCategory(EntityCategory.Mining);
                        DrawCategory(EntityCategory.Botany);
                        DrawCategory(EntityCategory.Fishing);
                        ImGui.Unindent();
                    }

                    break;

                case "players":
                    DrawPlayersSection();
                    break;

                case "sight":
                    DrawSightSection();
                    break;
            }
        }

        CloseBox();
    }

    // The tools and tabs under the line are ordered among themselves, the lists above it among themselves.
    private List<string> OrderOf(string section) => DefaultOrder.Contains(section) ? SectionOrder() : ExtraOrder();

    // Extra items for the next header's right-click menu.
    private System.Action? headerMenu;
    private System.Action? headerDanger;

    // Every favourite: the ones in this zone can be ticked and used; the rest are listed under their zone.
    private void DrawFavourites()
    {
        var groups = groupedEntities.Values
            .Where(g => config.Favourites.Contains(g[0].GroupKey))
            .Where(g => searchText.Length == 0 || Matches(g, searchText))
            .OrderBy(g => g[0].Category)
            .ThenBy(g => g[0].Name)
            .ToList();

        if (config.Favourites.Count == 0)
        {
            Theme.Wrapped("No favourites yet. Right-click an entry and choose Favourite.", Theme.Muted);
            return;
        }

        RememberFavouriteZones();

        var kills = config.FavouriteKills;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 4f);
        if (ImGui.InputInt("kills each##favkills", ref kills, 0))
        {
            config.FavouriteKills = Math.Clamp(kills, 1, 999);
            saveConfig();
        }

        if (!Manual && Theme.Button("Farm all favourites", on: queueRunning))
            StartQueue();
        if (queueRunning)
            Theme.Wrapped($"{queue.Count} waiting after this one.", Theme.Muted);

        // A heading for each kind, closed until clicked: what's in this zone first, then the ones elsewhere.
        var away = Elsewhere();
        foreach (var category in Enum.GetValues<EntityCategory>())
        {
            var here = groups.Where(g => g[0].Category == category).ToList();
            var there = away.Where(f => f.Key.StartsWith($"{category}|", StringComparison.Ordinal)).ToList();
            if (here.Count + there.Count == 0)
                continue;

            // While searching they open by themselves, under ids of their own so your folding comes back after.
            var searching = searchText.Length > 0;
            if (searching)
                ImGui.SetNextItemOpen(true);
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.AccentText);
            var open = Chevrons.Tree($"{CategoryLabel(category)} ({here.Count + there.Count})###favcat{category}{(searching ? "search" : string.Empty)}",
                ImGuiTreeNodeFlags.NoTreePushOnOpen);
            ImGui.PopStyleColor();
            if (!open)
                continue;

            ImGui.Indent();
            foreach (var group in here)
                DrawEntry(group);
            DrawElsewhere(there);
            ImGui.Unindent();
        }
    }

    private void RememberFavouriteZones()
    {
        uint zone = clientState.TerritoryType;
        var changed = false;
        foreach (var key in config.Favourites)
        {
            if (!groupedEntities.ContainsKey(key))
                continue;

            if (!config.FavouriteZones.TryGetValue(key, out var zones))
                config.FavouriteZones[key] = zones = new HashSet<uint>();
            changed |= zones.Add(zone);
        }

        if (changed)
            saveConfig();
    }

    // Favourites that aren't in this zone.
    private List<(string Key, string Name, string Zones)> Elsewhere() =>
        config.Favourites
            .Where(key => !groupedEntities.ContainsKey(key))
            .Select(key => (Key: key, Name: key.Split('|') is { Length: > 1 } parts ? parts[1] : key,
                Zones: config.FavouriteZones.TryGetValue(key, out var zones) && zones.Count > 0
                    ? string.Join(", ", zones.Select(ZoneName))
                    : "zone not known yet"))
            .Where(f => searchText.Length == 0 || f.Name.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                || f.Zones.Contains(searchText, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Zones)
            .ThenBy(f => f.Name)
            .ToList();

    // They can't be marked from here: right-click to travel to them or remove them.
    private void DrawElsewhere(List<(string Key, string Name, string Zones)> away)
    {
        var lastZones = string.Empty;
        foreach (var favourite in away)
        {
            if (favourite.Zones != lastZones)
            {
                lastZones = favourite.Zones;
                Theme.Wrapped(lastZones, Theme.Muted);
            }

            ImGui.Selectable($"{favourite.Name}##away{favourite.Key}");
            if (ImGui.IsItemHovered())
                Hint.Text("Right-click to teleport there");
            MenuDock.Next();
            if (ImGui.BeginPopupContextItem($"##awayctx{favourite.Key}"))
            {
                using var plain = Fonts.Plain();
                MenuTitle(favourite.Name);
                if (Manual && groupedEntities.TryGetValue(favourite.Key, out var nearby) && MayWalk(nearby[0].Category)
                    && MenuRow(FontAwesomeIcon.Walking, "Move to"))
                    MoveTo(nearby);
                if (!Manual && config.FavouriteZones.TryGetValue(favourite.Key, out var known))
                {
                    var monster = favourite.Key.StartsWith($"{EntityCategory.Monster}|", StringComparison.Ordinal);
                    var node = favourite.Key.StartsWith($"{EntityCategory.Mining}|", StringComparison.Ordinal)
                        || favourite.Key.StartsWith($"{EntityCategory.Botany}|", StringComparison.Ordinal);
                    var hunt = favourite.Key.StartsWith($"{EntityCategory.HuntMark}|", StringComparison.Ordinal);
                    foreach (var zone in known.ToList())
                    {
                        if (MenuRow(FontAwesomeIcon.Walking, $"Move to ({ZoneName(zone)})"))
                            TravelTo(favourite.Key, zone, TripAction.Move);
                        if ((monster || hunt) && MenuRow(FontAwesomeIcon.Crosshairs, $"Farm ({ZoneName(zone)})"))
                            TravelTo(favourite.Key, zone, TripAction.Farm);
                        if (node && MenuRow(FontAwesomeIcon.Leaf, $"Gather ({ZoneName(zone)})"))
                            TravelTo(favourite.Key, zone, TripAction.Gather);
                    }
                }

                ImGui.Separator();
                if (MenuRow(FontAwesomeIcon.Trash, "Remove favourite", danger: true))
                {
                    config.Favourites.Remove(favourite.Key);
                    config.FavouriteZones.Remove(favourite.Key);
                    saveConfig();
                }

                plain?.Dispose();
                Hint.MenuRow();
                ImGui.EndPopup();
            }
        }
    }

    // A favourite in another zone being travelled to.
    private (string Key, uint Zone, TripAction Action)? travel;
    private enum TripAction { Move, Farm, Gather }
    private readonly Stopwatch travelTimer = new();
    private readonly Stopwatch arrived = new();

    private unsafe void TravelTo(string key, uint zone, TripAction action)
    {
        if (Manual)
            return;

        if (action != TripAction.Move && Offer($"{(action == TripAction.Farm ? "Hunt" : "Gather")} {key.Split('|').Last()}",
                () => TravelTo(key, zone, action), zone, travels: true))
            return;

        stoppedHere = true;
        StopAll();
        // The first aetheryte of the zone that the game lets you teleport to.
        var telepo = FFXIVClientStructs.FFXIV.Client.Game.UI.Telepo.Instance();
        var sent = telepo != null && dataManager.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>()
            .Where(a => a.IsAetheryte && a.Territory.RowId == zone)
            .Any(a => telepo->Teleport(a.RowId, 0));
        if (!sent)
        {
            navStatus = $"Can't teleport to {ZoneName(zone)} from here.";
            return;
        }

        travel = (key, zone, action);
        travelTimer.Restart();
        arrived.Reset();
        navStatus = $"Teleporting to {ZoneName(zone)}...";
    }

    /// <summary>Called every frame: once a teleport lands and vnavmesh is ready, heads to the favourite.</summary>
    public void Tick()
    {
        var inDuty = InDuty;
        if (inDuty && !wasInDuty)
            StopForDuty("you're in a duty");
        wasInDuty = inDuty;

        // Who's about is checked as you go by, whether or not the map or the list is open.
        if (clientState.IsLoggedIn && !inDuty && !condition[ConditionFlag.BetweenAreas])
            RefreshEntitiesIfDue();

        if (Manual && !wasManual)
        {
            stoppedHere = true;
            StopAll();
        }
        wasManual = Manual;
        gather.Node.Tick($"Lantern gathering {(gather.Active ? gather.Paused ? "paused" : "on" : "off")}, handed to '{handedPlugin}'");
        PlaceGameMenu();
        FashionTick();
        EquipTick();
        PurchaseTick();
        BillPickUpTick();
        SaveSelection();
        AlarmTick();
        TimerBellTick();
        // Waiting while you're in control: nothing that acts is ticked.
        if (!yielding)
        {
        Patrol.Tick();
        ErrandTick();
        QueueTick();
        JobListTick();
        FadeStopped();
        attune.Tick();
        var wasRepairing = repairing.Active;
        repairing.Tick();
        if (wasRepairing)
            navStatus = repairing.Status;
        Fates.Tick();
        if (Fates.TakeFinished() is { } fated)
            navStatus = fated;
        WatchJob();
        if (attune.TakeFinished() is { } attuned)
            navStatus = attuned;
        WatchHandoff();
        WatchSwitch();
        WatchHenchman();
        DeliveryTick();
        RememberHandoff();
        WatchStuck();
        WatchTrouble();
        if (fish.TakeFinished() is { } caught)
            navStatus = caught;
        if (gather.TakeFinished() is { } gathered)
        {
            navStatus = gathered;
            log.Information("[Gather] {0}", gathered);
        }
        }

        // The minimap is there whether or not the world map is open.
        if (Enabled && config.ShowOnMinimap && (selectedGroups.Count > 0 || config.AutoTickAether) && clientState.IsLoggedIn)
        {
            RefreshEntitiesIfDue();
            SyncSlots();
            var dead = DeadPoints();
            overlay.DrawMinimap(SelectedPoints().Where(p => !dead.ContainsKey(p.World)).ToList());
            if (config.ShowRespawnRing)
                overlay.DrawMinimapRings(dead);
        }

        if (travel is not { } trip)
            return;

        if (travelTimer.Elapsed > TimeSpan.FromSeconds(90))
        {
            travel = null;
            navStatus = "Didn't get there, so nothing was started.";
            return;
        }

        if (clientState.TerritoryType != trip.Zone || !navigation.Ready)
        {
            arrived.Reset();
            return;
        }

        // Give the zone a moment to finish loading.
        arrived.Start();
        if (arrived.Elapsed < TimeSpan.FromSeconds(3))
            return;

        travel = null;
        var group = MapDataSource.Load(trip.Zone, dataManager, log)
            .Where(e => e.GroupKey == trip.Key && (config.ShowAllMonsters || !e.Unusual))
            .ToList();
        if (group.Count == 0)
            navStatus = "Arrived, but that isn't listed in this zone.";
        else if (trip.Action == TripAction.Farm)
            StartFarm(group, queueRunning);
        else if (trip.Action == TripAction.Gather)
            StartGather(group);
        else
            MoveTo(group);

        // A favourite that couldn't be farmed on arrival is skipped, not the end of the queue.
        if (trip.Action == TripAction.Farm && queueRunning && farm.Name == null && travel == null)
            NextInQueue();
    }

    private string ZoneName(uint territory)
    {
        var name = dataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()
            .GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText();
        return string.IsNullOrEmpty(name) ? $"Zone {territory}" : name;
    }

    // Drops the dragged list wherever the mouse passes another list's header.
    private void DragSection()
    {
        if (draggedSection is not { } moving)
            return;

        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            draggedSection = null;
            return;
        }

        ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
        var mouse = ImGui.GetMousePos().Y;
        var direction = ImGui.GetIO().MouseDelta.Y;
        var order = OrderOf(moving);
        foreach (var (other, span) in headerSpans)
        {
            if (other == moving || !order.Contains(other) || mouse < span.Top || mouse > span.Bottom)
                continue;

            // Only move the way the mouse is going, so two headers don't swap back and forth.
            if (GroupOf(other) != GroupOf(moving))
                return;
            var peers = order.Where(s => GroupOf(s) == GroupOf(moving)).ToList();
            var by = peers.IndexOf(other) - peers.IndexOf(moving);
            if (by * direction > 0)
                MoveSection(moving, by);
            return;
        }
    }

    private void MoveSection(string section, int by)
    {
        var order = OrderOf(section);
        // Steps are counted among the rows under the same heading.
        var peers = order.Where(s => GroupOf(s) == GroupOf(section)).ToList();
        var from = peers.IndexOf(section);
        var to = Math.Clamp(from + by, 0, peers.Count - 1);
        if (to == from)
            return;

        var at = order.IndexOf(peers[to]);
        order.Remove(section);
        order.Insert(at, section);
        if (DefaultOrder.Contains(section))
            config.ListOrder = order;
        else
            config.ExtraOrder = order;
        saveConfig();
    }

    /// <summary>
    /// A colour square that opens a picker with a "Reset to default" button. Right-clicking the square resets too.
    /// Returns true while a colour is being picked.
    /// </summary>
    private static bool ColorSwatch(string id, string label, ref Vector4 color, out bool reset, System.Action? extra = null)
    {
        reset = false;
        var changed = false;
        if (ImGui.ColorButton($"##swatch{id}", color, ImGuiColorEditFlags.NoTooltip))
            ImGui.OpenPopup($"##picker{id}");
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            reset = true;

        if (label.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextUnformatted(label);
        }

        if (ImGui.BeginPopup($"##picker{id}"))
        {
            using var plain = Fonts.Plain();
            ImGui.SetNextItemWidth(260f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
            changed = ImGui.ColorPicker4($"##pick{id}", ref color, ImGuiColorEditFlags.NoOptions | ImGuiColorEditFlags.NoLabel);
            extra?.Invoke();
            if (Theme.Button("Reset to default"))
            {
                reset = true;
                changed = false;
                ImGui.CloseCurrentPopup();
            }

            plain?.Dispose();
            Hint.MenuRow();
            ImGui.EndPopup();
        }

        return changed;
    }

    // Which half of "Edit Icon" is showing: the name's settings or the icon's.
    private bool editingName;

    // The top of the "Edit Icon" window: how it will look, then one half's settings. True for the icon's half.
    private bool DrawStyle(List<string> targets)
    {
        var key = targets[0];
        var color = groupedEntities.TryGetValue(key, out var group) ? ColorFor(group[0]) : config.EntryColors.GetValueOrDefault(key, Vector4.One);
        Looks.BeginPreview();
        DrawPreview(key, color);
        Looks.EndPreview();
        if (Theme.Button("Icon", on: !editingName))
            editingName = false;
        ImGui.SameLine();
        if (Theme.Button("Name", on: editingName))
            editingName = true;
        ImGui.SameLine();
        if (Theme.Button("Reset"))
        {
            foreach (var other in targets)
            {
                config.EntryColors.Remove(other);
                config.EntrySizes.Remove(other);
                config.EntryBorders.Remove(other);
                config.EntryIcons.Remove(other);
                config.EntryNameColors.Remove(other);
                config.EntryNameBorders.Remove(other);
            }

            colorsChanged = true;
        }

        if (editingName)
        {
            ImGui.PushID("name");
            var shownName = NameStyleOf(key, color);
            Looks.Next = new() { Size = (int)(SizeOf(key).Y * 100f), Colour = shownName.Color, Stroke = shownName.Border, StrokeWidth = shownName.Width };
            Looks.Section("Name", "the words on the map", "Aa");
            var name = NameStyleOf(key, color).Color;
            if (Looks.Colour("Colour", ref name, ImGuiColorEditFlags.NoInputs))
            {
                foreach (var other in targets)
                    config.EntryNameColors[other] = name;
                colorsChanged = true;
            }

            if (Sliders.Reset("markname"))
            {
                foreach (var other in targets)
                    config.EntryNameColors.Remove(other);
                colorsChanged = true;
            }

            SizeSlider(key, targets, forName: true);
            Looks.End();
            BorderControls(key, targets, NameBorderOf, config.EntryNameBorders, "Name outline", "the edge around the name", "Aa");
            ImGui.PopID();
            return false;
        }

        ImGui.PushID("icon");
        Looks.Next = new() { Size = (int)(SizeOf(key).X * 100f), Colour = color };
        Looks.Section("Icon", "the mark on the map", "dot");
        if (Looks.Colour("Colour", ref color, ImGuiColorEditFlags.NoInputs))
        {
            foreach (var other in targets)
            {
                // A name still following the icon keeps the colour it has now.
                config.EntryNameColors.TryAdd(other, NameStyleOf(other, config.EntryColors.GetValueOrDefault(other, color)).Color);
                config.EntryColors[other] = color;
            }

            colorsChanged = true;
        }

        if (Sliders.Reset("markicon"))
        {
            foreach (var other in targets)
                config.EntryColors.Remove(other);
            colorsChanged = true;
        }

        SizeSlider(key, targets, forName: false);
        Looks.End();
        // Likewise for the outline, so changing the icon's leaves the name's alone.
        var shared = BorderOf(key);
        if (BorderControls(key, targets, BorderOf, config.EntryBorders, "Icon outline", "the edge around the mark", "dot"))
        {
            foreach (var other in targets)
                config.EntryNameBorders.TryAdd(other, shared);
        }

        ImGui.PopID();
        return true;
    }

    private MarkBorder NameBorderOf(string key)
    {
        if (config.EntryNameBorders.GetValueOrDefault(key) is { } own)
            return own;

        var all = config.Look("mapname");
        var usual = BorderOf(key);
        return all.Stroke == null && all.StrokeWidth == null ? usual
            : new MarkBorder { Color = all.Stroke ?? usual.Color, Width = all.StrokeWidth ?? usual.Width };
    }

    private MapOverlay.NameStyle NameStyleOf(string key, Vector4 iconColor)
    {
        var border = NameBorderOf(key);
        return new(config.EntryNameColors.TryGetValue(key, out var own) ? own : config.Look("mapname").Colour ?? iconColor, border.Color, border.Width);
    }

    // The mark as the map draws it.
    private void DrawPreview(string key, Vector4 color)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var area = new Vector2(Looks.PreviewRoom, 44f * scale);
        var from = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(from, from + area, ImGui.GetColorU32(Theme.Field), 4f * scale);
        ImGui.Dummy(area);

        var size = SizeOf(key);
        var border = BorderOf(key);
        var dot = 5f * scale * size.X;
        var at = from + new Vector2(area.X * 0.3f, area.Y / 2f);
        var tint = ImGui.GetColorU32(color);
        var edge = ImGui.GetColorU32(border.Color);
        drawList.PushClipRect(from, from + area, true);
        if (!Icons.Draw(drawList, at, dot * 2.2f, IconOf(key), tint, edge, border.Width))
        {
            drawList.AddCircleFilled(at, dot, tint);
            if (border.Width > 0f)
                drawList.AddCircle(at, dot, edge, 0, border.Width);
        }

        var name = NameStyleOf(key, color);
        MapOverlay.Label(drawList, at, dot, size.Y, ImGui.GetColorU32(name.Color), key.Split('|').ElementAtOrDefault(1) ?? key, ImGui.GetColorU32(name.Border), name.Width);
        drawList.PopClipRect();
    }

    // Aether currents are single small spots, so their mark starts out twice the size.
    // The icon picked for an entry, else its category's.
    private string IconOf(string key) => config.EntryIcons.TryGetValue(key, out var picked) ? picked
        : groupedEntities.TryGetValue(key, out var group)
            ? group[0].Crystal ? (group[0].Great ? Icons.Aetheryte : Icons.Shard)
            : group[0].Category == EntityCategory.Fate && SpecialFates.Named(group[0].Name) != null ? "rainbow:F" : group[0].Category == EntityCategory.HuntMark && group[0].Rank == "S" ? "rainbow:S" : config.ListIcons.GetValueOrDefault(group[0].Category) ?? Icons.Default(group[0].Category, group[0].Rank)
        : string.Empty;

    private Vector2 SizeOf(string key) => config.EntrySizes.TryGetValue(key, out var own) ? own
        : (groupedEntities.TryGetValue(key, out var group) ? ListSizeOf(group[0].Category) : Vector2.One)
            * new Vector2(config.Look("iconoutline").Size / 100f, 1f);

    private Vector2 ListSizeOf(EntityCategory category) => config.ListSizes.TryGetValue(category, out var size) ? size
        : new Vector2(UsualIconSize(category), 1f);

    // Monsters come in crowds, so their icons start small; the few aether currents start big.
    private static float UsualIconSize(EntityCategory category) => category switch
    {
        EntityCategory.Monster => 0.6f,
        EntityCategory.AetherCurrent => 2f,
        _ => 1f,
    };

    // The aether currents ticked by the setting, and the zone they belong to.
    private readonly HashSet<string> autoTicked = new();
    private uint autoTerritory;

    // Each is ticked once, so unticking one sticks; it comes off by itself once you attune to it.
    private void TickAetherCurrents()
    {
        // Names repeat between zones, so one zone's ticks don't carry to the next.
        if (autoTerritory != clientState.TerritoryType || !config.AutoTickAether)
        {
            selectedGroups.ExceptWith(autoTicked);
            autoTicked.Clear();
            autoTerritory = clientState.TerritoryType;
        }

        if (!config.AutoTickAether)
            return;

        foreach (var group in groupedEntities.Values.Where(g => g[0].Category == EntityCategory.AetherCurrent))
        {
            var key = group[0].GroupKey;
            if (Attuned(group[0]))
            {
                if (autoTicked.Remove(key))
                    selectedGroups.Remove(key);
            }
            else if (autoTicked.Add(key))
            {
                selectedGroups.Add(key);
                log.Information("[Aether] Ticked {0}: not attuned yet.", key);
            }
        }
    }

    // A bar to drag and a box to type the number into, both for the same value.
    private static bool SliderAndBox(string label, ref float value, float min, float max, float usual)
    {
        return Sliders.Float(label, ref value, min, max, "", 238f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale, out _, usual);
    }

    // How big the name or the icon is on the map. Only that one is copied to the other targets.
    private void SizeSlider(string key, List<string> targets, bool forName)
    {
        var size = SizeOf(key);
        var value = forName ? size.Y : size.X;
        var usual = forName || !groupedEntities.TryGetValue(key, out var group) ? 1f : UsualIconSize(group[0].Category);
        if (!SliderAndBox("Size", ref value, 0.5f, 3f, usual))
            return;

        foreach (var other in targets)
        {
            var old = SizeOf(other);
            config.EntrySizes[other] = forName ? new Vector2(old.X, value) : new Vector2(value, old.Y);
        }

        colorsChanged = true;
    }

    private MarkBorder BorderOf(string key)
    {
        if (config.EntryBorders.GetValueOrDefault(key) is { } own)
            return own;

        var all = config.Look("iconoutline");
        return new MarkBorder { Color = all.Colour ?? Black, Width = all.Off ? 0f : all.Thickness ?? 1f };
    }

    // The line around the name or the icon. True when it was changed.
    private bool BorderControls(string key, List<string> targets, System.Func<string, MarkBorder> current, Dictionary<string, MarkBorder> saved,
        string name, string what, string picture)
    {
        var border = current(key);
        var width = border.Width;
        var color = border.Color;
        var (recolor, thickness) = (false, false);
        Looks.Next = picture == "Aa" ? new() { Colour = Theme.Field, Stroke = color, StrokeWidth = width }
            : new() { Colour = color, Thickness = width };
        var lined = Looks.Section(name, what, picture, true, width > 0f, out var toggled);
        if (toggled)
            (width, thickness) = (lined ? new MarkBorder().Width : 0f, true);
        if (lined)
        {
            recolor = Looks.Colour("Colour##outline", ref color, ImGuiColorEditFlags.NoInputs);
            if (Sliders.Reset("outline"))
                (color, recolor) = (new MarkBorder().Color, true);
            thickness |= SliderAndBox("Thickness##outline", ref width, 0.5f, 4f, new MarkBorder().Width);
        }

        Looks.End();
        if (!thickness && !recolor)
            return false;

        foreach (var other in targets)
        {
            var old = current(other);
            saved[other] = new MarkBorder { Color = recolor ? color : old.Color, Width = thickness ? width : old.Width };
        }

        colorsChanged = true;
        return true;
    }

    /// <summary>"Farm selected" and "Gather selected" for whatever is ticked.</summary>
    private void DrawSelectedActions()
    {
        var monsters = Ticked(EntityCategory.Monster, EntityCategory.HuntMark);
        var nodes = Ticked(EntityCategory.Mining, EntityCategory.Botany);

        if (!Manual && monsters.Count > 0)
        {
            if (Theme.Button("Farm"))
                StartFarm(monsters);
            ImGui.SameLine();
        }

        // A spot with items ticked has its own Gather button above, so there is only ever the one.
        var itemsTicked = nodes.Any(n => wants.TryGetValue(n.GroupKey, out var want) && want.Items.Count > 0);
        if (!Manual && nodes.Count > 0 && !itemsTicked)
        {
            if (Theme.Button("Gather"))
                StartGather(nodes);
            ImGui.SameLine();
        }

        if (selectedGroups.Count > 1)
        {
            // Sorts the ticked entries so each is the nearest to the one before.
            if (Theme.Button("Route"))
                ShortRoute();
            if (ImGui.IsItemHovered())
                Hint.Text("Order by shortest travel: nearest next");
            ImGui.SameLine();
        }

        if (Theme.Button("Clear"))
        {
            selectedGroups.Clear();
            log.Information("Selection cleared.");
        }
    }

    private List<MapEntity> Ticked(EntityCategory first, EntityCategory second) =>
        InOrder().Where(groupedEntities.ContainsKey).SelectMany(key => groupedEntities[key])
            .Where(e => e.Category == first || e.Category == second).ToList();

    // The choices still to try for the job in hand, and the one whose start is being watched for.
    private readonly Queue<HandoffTarget> choices = new();
    private (HandoffTarget Target, Vector3 From, bool Busy, DateTime Until)? awaiting;
    private (string Command, string Placeholder, string Value, System.Action Own, List<(uint Fish, int Amount)> Fish) job;

    private const int StartSeconds = 15;

    // False when Lantern is the first choice, so the caller just carries on with its own way.
    private bool HandOver(HandoffTarget[] targets, List<string> order, string custom, string placeholder, string value, System.Action own,
        List<(uint Fish, int Amount)>? fish = null)
    {
        if (order.Count == 0 || order[0].Length == 0)
            return false;

        stoppedHere = true;
        StopAll();
        foreach (var id in order)
            choices.Enqueue(Handoff.Find(targets, id));
        job = (custom, placeholder, value, own, fish ?? new());
        TryNext();
        return true;
    }

    // A plugin being turned on for its job, and the one doing the job now.
    private (HandoffTarget Target, DateTime Until, DateTime? Ready)? loading;
    private string handedPlugin = string.Empty;
    private uint handedTerritory;
    private DateTime lastBusy;
    private Vector3 lastSpot;

    private const int LoadSeconds = 20;

    // Whether another plugin has, or is about to have, a job from here that Stop should end.
    private bool Handing => handedStop.Length > 0 || handedPlugin.Length > 0 || loading != null;

    private void TryNext()
    {
        var failed = string.Empty;
        while (choices.TryDequeue(out var target))
        {
            if (target.Id.Length == 0)
            {
                // Lantern's own way ends the list.
                choices.Clear();
                handedPlugin = string.Empty;
                switcher.ReleaseSoon();
                job.Own();
                return;
            }

            if (config.AutoTogglePlugins && target.Plugin.Length > 0 && !PluginSwitch.Loaded(target.Plugin)
                && PluginSwitch.Installed(target.Plugin))
            {
                switcher.TurnOn(target.Plugin);
                loading = (target, DateTime.UtcNow.AddSeconds(LoadSeconds), null);
                navStatus = $"Turning on {target.Label}...";
                return;
            }

            if (Attempt(target, ref failed))
                return;
        }

        handedPlugin = string.Empty;
        switcher.ReleaseSoon();
        navStatus = failed.Length > 0 ? failed : "None of your hand-off choices started.";
    }

    private bool Attempt(HandoffTarget target, ref string failed)
    {
        var busy = Working();
        var from = objectTable.LocalPlayer?.Position ?? default;
        if (config.KeepTodaysBills && target.Plugin == "Henchman" && job.Command.Length == 0 && henchmanJob == "your hunt bills" && PluginSwitch.Loaded("Henchman"))
            KeepTodaysBills();
        var message = target.Stop == Handoff.WahCatch
            ? Handoff.Catch(target, job.Fish, ItemName, log)
            // The gathering ones take your whole list where they can; otherwise their chat command.
            : (Array.IndexOf(Handoff.Gathering, target) >= 0 && Handoff.Loaded(target)
                ? GatherIpc.Start(target, job.Fish, item => SessionStats.Carried(item), ItemName, log)
                : null)
            ?? Handoff.Send(target, job.Command, job.Placeholder, job.Value, commands, log);
        navStatus = message;
        if (!message.StartsWith("Handed", StringComparison.Ordinal))
        {
            failed = message;
            log.Information("[Handoff] {0}", message);
            return false;
        }

        handedStop = target.Stop;
        handedPlugin = target.Plugin;
        handedTerritory = clientState.TerritoryType;
        (stuckReason, stirred) = (string.Empty, DateTime.UtcNow);
        if (config.AutoTogglePlugins && !config.RememberPluginState && target.Plugin.Length > 0)
            switcher.Claim(target.Plugin);
        lastBusy = DateTime.UtcNow;
        lastSpot = from;
        // A run that reports back needs no watching for movement: it may be waiting for a timed node or GP.
        if (target.Acts && !GatherIpc.Running)
            awaiting = (target, from, busy, DateTime.UtcNow.AddSeconds(StartSeconds));
        else
            choices.Clear();
        return true;
    }

    private DateTime gatherAsk;

    private void WatchGatherRun()
    {
        if (DateTime.UtcNow < gatherAsk)
            return;

        gatherAsk = DateTime.UtcNow.AddSeconds(2);
        var (ended, status) = GatherIpc.Poll(log);
        navStatus = status;
        if (!ended)
            return;

        handedStop = handedPlugin = string.Empty;
        switcher.ReleaseSoon();
        switcher.Say?.Invoke(status);
    }

    // Waits for a plugin being turned on, and notices when a job done by one turned on here has gone quiet.
    private void WatchSwitch()
    {
        switcher.Tick(loading?.Target.Plugin ?? handedPlugin);
        var now = DateTime.UtcNow;

        if (loading is { } wait)
        {
            if (PluginSwitch.Loaded(wait.Target.Plugin))
            {
                // A moment more for it to register its command.
                if (wait.Ready is not { } ready)
                {
                    loading = (wait.Target, wait.Until, now.AddSeconds(2));
                }
                else if (now >= ready)
                {
                    loading = null;
                    var failed = string.Empty;
                    if (!Attempt(wait.Target, ref failed))
                    {
                        // WahTools refuses while its fish data is still loading, so it is asked again for a while.
                        if (wait.Target.Stop == Handoff.WahCatch && now < wait.Until)
                            loading = (wait.Target, wait.Until, now.AddSeconds(2));
                        else
                            TryNext();
                    }
                }
            }
            else if (now >= wait.Until)
            {
                log.Information("[Handoff] {0} didn't load within {1}s.", wait.Target.Label, LoadSeconds);
                loading = null;
                TryNext();
            }

            return;
        }

        if (GatherIpc.Running)
        {
            WatchGatherRun();
            return;
        }

        // Only plugins that show their work can be judged finished; a window one opened stays until Stop.
        if (awaiting != null || handedPlugin.Length == 0 || !switcher.TurnedOn(handedPlugin)
            || objectTable.LocalPlayer is not { } player)
            return;

        var doer = Handoff.Gathering.Concat(Handoff.Hunting).Concat(Handoff.Fishing)
            .FirstOrDefault(t => t.Plugin == handedPlugin && t.Stop == handedStop);
        if (doer is not { Acts: true })
            return;

        if (Working() || Vector3.Distance(player.Position, lastSpot) > 1f)
        {
            lastBusy = now;
            lastSpot = player.Position;
        }
        else if (now - lastBusy > TimeSpan.FromMinutes(config.AutoToggleIdleMinutes))
        {
            log.Information("[Handoff] Nothing done for {0} minutes; taking {1} to be finished.",
                config.AutoToggleIdleMinutes, doer.Label);
            stoppedHere = true;
            StopAll();
            navStatus = $"{doer.Label} looks finished, so it was stopped.";
        }
    }

    private bool Working() =>
        condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Casting]
        || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas]
        || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounting]
        || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Gathering]
        || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Fishing]
        || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat];

    // A plugin that takes the command but never gets going is stopped, and the next choice tried.
    private void WatchHandoff()
    {
        if (awaiting is not { } watched || objectTable.LocalPlayer is not { } player)
            return;

        if ((!watched.Busy && Working()) || Vector3.Distance(player.Position, watched.From) > 3f)
        {
            log.Information("[Handoff] {0} has started.", watched.Target.Label);
            awaiting = null;
            choices.Clear();
            return;
        }

        if (DateTime.UtcNow < watched.Until)
            return;

        awaiting = null;
        log.Information("[Handoff] {0} didn't start within {1}s; {2} choices left.", watched.Target.Label, StartSeconds, choices.Count);
        // With nothing to fall back on it is left to run.
        if (choices.Count == 0)
            return;

        if (handedStop.Length > 0)
            Handoff.Stop(handedStop, commands, log);
        handedStop = string.Empty;
        handedPlugin = string.Empty;
        switcher.ReleaseSoon();
        TryNext();
    }

    // Shown under the search box when Lantern gathers or fishes itself, with no other plugin picked for it.
    private const double AdviceSeconds = 8, FadeSeconds = 2;
    private DateTime adviceUntil;
    private string adviceFor = string.Empty;

    private void SuggestHandoff(List<string> order, string task)
    {
        adviceFor = task;
        adviceUntil = order.All(id => id.Length == 0) ? DateTime.UtcNow.AddSeconds(AdviceSeconds) : default;
    }

    private void DrawAdvice()
    {
        var left = (adviceUntil - DateTime.UtcNow).TotalSeconds;
        if (left > 0)
            Theme.Wrapped($"Better to let other plugins {adviceFor}, go to Settings, Automation to pick", Theme.Pink with { W = (float)Math.Min(left / FadeSeconds, 1) });
    }

    private void StartGather(List<MapEntity> nodes, List<uint>? items = null, int count = 0, bool own = false)
    {
        if (Manual)
            return;

        var wanted = items is { Count: > 0 } ? items : nodes.Count > 0 ? ItemsAt(nodes) : new List<uint>();
        if (!own && nodes.Count > 0 && Offer(items is { Count: > 0 }
                ? $"Gather {ItemName(items[0])}{(items.Count > 1 ? $" and {items.Count - 1} more" : string.Empty)}" : $"Gather {nodes[0].Name}",
            () => StartGather(nodes, items, count)))
            return;

        var ticked = items?.Select(i => (i, itemAmounts.GetValueOrDefault(i, count))).ToList() ?? new();
        var order = config.GatherOrder;
        // With Lantern's skills off, a hidden item goes to a plugin that can reveal it.
        if (!config.GatherSkills && items?.Any(i => NodeContents.IsHidden(dataManager, i)) == true && order.FirstOrDefault() is not ("chill" or "gbr"))
        {
            var doers = Handoff.Gathering.Where(t => t.Id is "chill" or "gbr" && (Handoff.Loaded(t) || PluginSwitch.Installed(t.Plugin)))
                .OrderByDescending(t => t.Id == "chill").Select(t => t.Id).ToList();
            if (doers.Count > 0)
                order = doers.Concat(order.Where(id => !doers.Contains(id))).Append(string.Empty).ToList();
        }

        if (!own && nodes.Count > 0 && HandOver(Handoff.Gathering, order, config.GatherCommand, "{item}",
                wanted.Count > 0 ? ItemName(wanted[0]) : string.Empty, () => StartGather(nodes, items, count, true), ticked))
            return;

        if (!own)
            SuggestHandoff(config.GatherOrder, "gather");

        stoppedHere = true;
        DropShopping();
        farm.Stop();
        gather.Stop();
        fish.Stop();
        Fates.Stop();
        Patrol.Stop();
        attune.Stop();
        repairing.Stop();
        movingGroup = null;
        navStatus = string.Empty;
        navigation.Stop();
        gather.Start(nodes, items, item => itemAmounts.GetValueOrDefault(item, count));
    }

    private void StartFish(MapEntity spot, List<uint> items, int count, bool own = false)
    {
        if (Manual)
            return;

        if (!own && Offer(items.Count > 0 ? $"Fish {ItemName(items[0])}" : $"Fish at {spot.Name}", () => StartFish(spot, items, count)))
            return;

        if (!own && HandOver(Handoff.Fishing, Handoff.FishingOrder(config.FishOrder), config.FishCommand, "{item}",
                items.Count > 0 ? ItemName(items[0]) : string.Empty, () => StartFish(spot, items, count, true),
                items.Select(i => (i, itemAmounts.GetValueOrDefault(i, count))).ToList()))
            return;

        if (!own)
            SuggestHandoff(Handoff.FishingOrder(config.FishOrder), "fish");

        stoppedHere = true;
        StopAll();
        navStatus = string.Empty;
        stoppedHere = true;
        Fates.Stop();
        Patrol.Stop();
        fish.Start(spot, items, item => itemAmounts.GetValueOrDefault(item, count));
    }

    // Which gathering entries are opened out, and the items ticked and amount chosen in each.
    private readonly HashSet<string> openNodes = new();
    private readonly Dictionary<string, (HashSet<uint> Items, int Amount)> wants = new();

    // The amount typed for each item; one not typed uses the usual amount.
    private readonly Dictionary<uint, int> itemAmounts = new();

    // Spots marked by ticking an item, so only those are unmarked by unticking it.
    private readonly HashSet<string> markedByItem = new();
    private readonly Dictionary<string, List<uint>> nodeItems = new();

    private string ItemName(uint id) =>
        dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id)?.Name.ExtractText() is { Length: > 0 } name
            ? name : $"Item {id}";

    // What the game data lists for a node area or a fishing spot.
    private List<uint> ItemsAt(List<MapEntity> group)
    {
        var cacheKey = $"{group[0].Category}|{string.Join(",", group.Select(e => e.DataId).Distinct())}";
        if (nodeItems.TryGetValue(cacheKey, out var cached))
            return cached;

        var found = new List<uint>();
        foreach (var id in group.Select(e => e.DataId).Distinct())
        {
            if (group[0].Category == EntityCategory.Fishing)
            {
                if (dataManager.GetExcelSheet<Lumina.Excel.Sheets.FishingSpot>().GetRowOrDefault(id) is { } water)
                    found.AddRange(water.Item.Select(i => i.RowId));
            }
            else
            {
                var gathering = dataManager.GetExcelSheet<Lumina.Excel.Sheets.GatheringItem>();
                found.AddRange(NodeContents.Rows(dataManager, id).Select(row => gathering.GetRowOrDefault(row)?.Item.RowId ?? 0));
            }
        }

        return nodeItems[cacheKey] = found.Where(i => i > 0).Distinct().ToList();
    }

    private Dictionary<uint, string>? itemLevels;

    // "Lv 25 " before an item, with its stars; empty when the game gives it no gathering level.
    // The level, and whether you have yet to catch or gather it.
    private string LevelTag(uint item) => Extras?.IsNew(item) != true ? LevelText(item) : LevelText(item).Length > 0 ? $"{LevelText(item)} \u00b7 new" : "new";

    private string LevelText(uint item)
    {
        if (itemLevels == null)
        {
            itemLevels = new Dictionary<uint, string>();
            foreach (var row in dataManager.GetExcelSheet<Lumina.Excel.Sheets.GatheringItem>())
                Note(row.Item.RowId, row.GatheringItemLevel.ValueNullable);
            foreach (var row in dataManager.GetExcelSheet<Lumina.Excel.Sheets.FishParameter>())
                Note(row.Item.RowId, row.GatheringItemLevel.ValueNullable);
        }

        return itemLevels.GetValueOrDefault(item, string.Empty);

        void Note(uint id, Lumina.Excel.Sheets.GatheringItemLevelConvertTable? level)
        {
            if (id > 0 && level is { GatheringItemLevel: > 0 } known)
                itemLevels[id] = $"Lv {known.GatheringItemLevel}{new string('*', known.Stars)} ";
        }
    }

    // The opened-out part of a gathering entry: tick items and say how many of each.
    private void DrawNodeItems(List<MapEntity> group, string key)
    {
        var items = ItemsAt(group);
        ImGui.Indent();
        if (items.Count == 0)
        {
            Theme.Wrapped("The game lists no items here.", Theme.Muted);
            ImGui.Unindent();
            return;
        }

        // A timed item ticked before stays ticked.
        if (!wants.TryGetValue(key, out var want))
        {
            want = (config.Watched.Where(w => w.Key == key && w.Territory == clientState.TerritoryType && items.Contains(w.Item))
                .Select(w => w.Item).ToHashSet(), config.GatherAmount);
        }

        foreach (var item in items)
        {
            var ticked = want.Items.Contains(item);
            var fishing = group[0].Category == EntityCategory.Fishing;
            var changed = fishing
                ? ImGui.Checkbox($"{LevelTag(item)}{ItemName(item)}##{key}{item}", ref ticked)
                : DrawGatherRow(group, key, item, ref ticked);
            if (fishing)
            {
                if (ImGui.IsItemHovered())
                    DrawFishTooltip(item);
                DrawFishContext(group, key, item);
            }
            if (ticked && !fishing && !Manual)
                DrawFallback(item, items);
            if (!changed)
                continue;

            if (ticked)
                want.Items.Add(item);
            else
                want.Items.Remove(item);
            Watch(group, key, item, ticked);

            // Ticking something here puts its spot on the map; unticking the last takes it off again.
            if (ticked && selectedGroups.Add(key))
            {
                markedByItem.Add(key);
                log.Information("[Lists] {0} marked because {1} was ticked.", key, ItemName(item));
            }
            else if (want.Items.Count == 0 && markedByItem.Remove(key))
            {
                selectedGroups.Remove(key);
                log.Information("[Lists] {0} unmarked: nothing ticked in it.", key);
            }
        }

        wants[key] = want;

        // These live on the map's little panel; they stay here only when that is turned off.
        if (!config.ShowStatusPanel)
            DrawGoControls(group, key, items);
        ImGui.Unindent();
    }

    private void DrawAmount(uint item, int usual, float width)
    {
        var amount = itemAmounts.GetValueOrDefault(item, usual);
        ImGui.SetNextItemWidth(width);
        if (ImGui.InputInt($"##amount{item}", ref amount, 0))
            itemAmounts[item] = Math.Clamp(amount, 1, 9999);
    }

    // How many, and the button that starts fishing or gathering what's ticked at a spot.
    private void DrawGoControls(List<MapEntity> group, string key, List<uint> items)
    {
        if (!wants.TryGetValue(key, out var want) || want.Items.Count == 0)
            return;

        // The map panel has a box beside each name; in the list they're drawn here.
        if (!config.ShowStatusPanel)
        {
            foreach (var item in items.Where(want.Items.Contains))
            {
                DrawAmount(item, want.Amount, ImGui.GetFontSize() * 3.5f);
                ImGui.SameLine();
                ImGui.TextUnformatted(ItemName(item));
            }
        }

        var fishing = group[0].Category == EntityCategory.Fishing;
        if (Manual || !Theme.SmallButton($"{(fishing ? "Fish" : "Gather")}##go{key}"))
            return;

        // In the order listed, which is the order they're taken in.
        var chosen = items.Where(want.Items.Contains).ToList();
        if (fishing)
            StartFish(group[0], chosen, want.Amount);
        else
            StartGather(group.Where(e => e.HasPosition).ToList(), chosen, want.Amount);
    }

    // "Favourite" for one entry, "Favourite selected" for several; removes them when all are favourites already.
    private void DrawFavouriteItem(List<string> keys)
    {
        var all = keys.All(config.Favourites.Contains);
        var label = keys.Count > 1
            ? all ? "Remove selected favourites" : "Favourite selected"
            : all ? "Remove favourite" : "Favourite";
        if (!MenuRow(FontAwesomeIcon.Star, label))
            return;

        foreach (var key in keys)
        {
            if (all)
            {
                config.Favourites.Remove(key);
                config.FavouriteZones.Remove(key);
            }
            else
            {
                config.Favourites.Add(key);
            }
        }

        RememberFavouriteZones();
        saveConfig();
    }

    // The same two actions in an entry's right-click menu, as the buttons at the top can be scrolled out of view.
    private void DrawSelectedMenu(EntityCategory category)
    {
        if (Manual)
            return;

        if (category is EntityCategory.Monster or EntityCategory.HuntMark)
        {
            var monsters = Ticked(EntityCategory.Monster, EntityCategory.HuntMark);
            if (monsters.Count > 0 && MenuRow(FontAwesomeIcon.Crosshairs, "Farm selected"))
                StartFarm(monsters);
        }
        else if (category is EntityCategory.Mining or EntityCategory.Botany)
        {
            var nodes = Ticked(EntityCategory.Mining, EntityCategory.Botany);
            if (nodes.Count > 0 && MenuRow(FontAwesomeIcon.Leaf, "Gather selected"))
                StartGather(nodes);
        }
    }

    // People, monsters, gathering and fishing spots: walking to these stays when automation is off. Gathering and fishing don't.
    private static bool MayWalk(EntityCategory category) => category is EntityCategory.Npc or EntityCategory.Monster
        or EntityCategory.HuntMark or EntityCategory.Vendor or EntityCategory.Repair or EntityCategory.CardPlayer
        or EntityCategory.Mining or EntityCategory.Botany or EntityCategory.Fishing;

    // A walk to a spot that isn't on the list, such as a quest giver: tracked like any other, so it has Pause and Stop.
    private void WalkTo(string name, System.Numerics.Vector3 at)
    {
        navigation.MoveNear(at);
        movingGroup = navigation.Busy
            ? new List<MapEntity> { new() { Category = EntityCategory.Npc, Name = name, DataId = 0, World = at } }
            : null;
        movePaused = false;
        navStatus = movingGroup != null ? $"Moving to {name}." : "Couldn't start a route.";
    }

    private void MoveTo(List<MapEntity> group)
    {
        if (Manual && !group.All(e => MayWalk(e.Category)))
            return;

        stoppedHere = true;
        DropShopping();
        farm.Stop();
        gather.Stop();
        fish.Stop();
        Fates.Stop();
        Patrol.Stop();
        attune.Stop();
        repairing.Stop();
        navStatus = navigation.MoveTo(group);
        movingGroup = navigation.Busy ? group : null;
        movePaused = false;
    }

    // Going somewhere else gives up on buying and bill pick-up, which would otherwise walk you back.
    private void DropShopping()
    {
        purchase = null;
        boards = null;
    }

    // Favourites still to farm, one after another.
    private readonly Queue<(string Key, uint Zone)> queue = new();
    private bool queueRunning;

    private void StartQueue()
    {
        if (Manual)
            return;

        stoppedHere = true;
        StopAll();
        queue.Clear();
        var here = clientState.TerritoryType;
        var wanted = config.Favourites
            .Where(k => k.StartsWith($"{EntityCategory.Monster}|") || k.StartsWith($"{EntityCategory.HuntMark}|"))
            .Select(k => (Key: k, Zones: config.FavouriteZones.GetValueOrDefault(k)))
            .Where(f => f.Zones is { Count: > 0 })
            .Select(f => (f.Key, Zone: f.Zones!.Contains(here) ? (uint)here : f.Zones.First()))
            // This zone's first, then zone by zone so there are as few teleports as possible.
            .OrderByDescending(f => f.Zone == here)
            .ThenBy(f => f.Zone)
            .ToList();
        foreach (var item in wanted)
            queue.Enqueue(item);
        queueRunning = queue.Count > 0;
        log.Information("[Queue] Farming {0} favourites, {1} kills each.", queue.Count, config.FavouriteKills);
        NextInQueue();
    }

    private void NextInQueue()
    {
        while (queue.Count > 0)
        {
            var (key, zone) = queue.Dequeue();
            if (zone != clientState.TerritoryType)
            {
                TravelTo(key, zone, TripAction.Farm);
                if (travel != null)
                    return;
            }
            else
            {
                var known = new List<MapEntity>(MapDataSource.Load(zone, dataManager, log));
                known.AddRange(seen.Extra(zone, known));
                var group = known.Where(e => e.GroupKey == key && (config.ShowAllMonsters || !e.Unusual)).ToList();
                if (group.Count > 0)
                    StartFarm(group, true);
                if (farm.Name != null)
                    return;
            }

            log.Information("[Queue] Skipped {0}: couldn't start it.", key);
        }

        queueRunning = false;
        navStatus = "Finished the favourites.";
    }

    // Moves the queue on when a farm ends by itself, and drops it if one is ended any other way.
    private void QueueTick()
    {
        if (farm.TakeFinished() is { } done)
        {
            navStatus = done;
            // Full bags end the whole queue.
            if (queueRunning && config.StopWhenBagsFull && SessionStats.BagsFull())
            {
                queue.Clear();
                queueRunning = false;
            }
            else if (queueRunning)
            {
                NextInQueue();
            }
        }
        else if (queueRunning && farm.Name == null && travel == null)
        {
            log.Information("[Queue] Farm was stopped; dropping the {0} still waiting.", queue.Count);
            queue.Clear();
            queueRunning = false;
        }
    }

    private readonly HashSet<string> farmTicked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A monster unticked while it is being farmed leaves the farm. Only ones that were ticked and now aren't, so a
    /// farm started from a right-click is left alone.
    /// </summary>
    public void FollowTicks()
    {
        if (farm.Name == null)
        {
            farmTicked.Clear();
            return;
        }

        var now = selectedGroups.Where(k => k.StartsWith($"{EntityCategory.Monster}|", StringComparison.Ordinal)
                || k.StartsWith($"{EntityCategory.HuntMark}|", StringComparison.Ordinal))
            .Select(k => k.Split('|')[1]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in farmTicked.Where(name => !now.Contains(name)).ToList())
            farm.Drop(gone);
        farmTicked.Clear();
        farmTicked.UnionWith(now);
    }

    private void StartFarm(List<MapEntity> group, bool fromQueue = false, bool own = false)
    {
        if (Manual)
            return;

        if (!fromQueue && !own && group.Count > 0 && Offer(
                $"Hunt {(group.Select(e => e.Name).Distinct().Count() > 1 ? $"{group.Select(e => e.Name).Distinct().Count()} monsters" : group[0].Name)}",
                () => StartFarm(group)))
            return;

        // The favourites queue needs to know when each one is done, so it stays with Lantern.
        if (!fromQueue && !own && group.Count > 0 && HandOver(Handoff.Hunting, config.HuntOrder, config.HuntCommand, "{monster}",
                group[0].Name, () => StartFarm(group, false, true)))
            return;

        if (!fromQueue)
        {
            queue.Clear();
            queueRunning = false;
        }

        stoppedHere = true;
        DropShopping();
        gather.Stop();
        fish.Stop();
        Fates.Stop();
        Patrol.Stop();
        attune.Stop();
        repairing.Stop();
        movingGroup = null;
        movePaused = false;
        group = WithOtherDroppers(group);
        var message = farm.Start(group);
        if (!queueRunning && farm.Name != null)
            GoalFromShopping();
        if (queueRunning && farm.Name != null)
            farm.Goal = config.FavouriteKills;
        else if (farm.Name != null)
        {
            var wanted = group.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(n => (Name: n, Item: huntDrops.GetValueOrDefault(n), Amount: huntAmounts.GetValueOrDefault(n))).ToList();
            // A number or drop set on a monster's row takes the place of the shopping list's.
            if (wanted.Any(w => w.Amount > 0 || w.Item != 0))
            {
                farm.Goal = 0;
                farm.GoalItem = 0;
                foreach (var w in wanted)
                    farm.SetTarget(w.Name, w.Item, w.Amount);
            }
        }

        // The farm line below already says what is being farmed; only keep a failure message.
        navStatus = farm.Name == null ? message : string.Empty;
    }

    public void StopAll()
    {
        StopQuestionable();
        markJob = null;
        errand = null;
        purchase = null;
        boards = null;
        equipQueue.Clear();
        stoppedHere = true;
        Patrol.Stop();
        travel = null;
        stoppedHere = true;
        farm.Stop();
        gather.Stop();
        fish.Stop();
        Fates.Stop();
        Patrol.Stop();
        attune.Stop();
        repairing.Stop();
        movingGroup = null;
        movePaused = false;
        navStatus = navigation.Stop();
        choices.Clear();
        awaiting = null;
        loading = null;
        handedPlugin = string.Empty;
        switcher.ReleaseSoon();
        if (handedStop.Length > 0)
        {
            Handoff.Stop(handedStop, commands, log);
            handedStop = string.Empty;
        }
    }

    /// <summary>What is being moved to or farmed, with pause / resume and stop buttons.</summary>
    private void DrawMovement()
    {
        // Arrived, or the route ended some other way.
        if (movingGroup != null && !movePaused && !gather.Active && !navigation.Busy)
        {
            if (navigation.Stuck)
                navStatus = "Got stuck and gave up. Try again from somewhere else.";
            movingGroup = null;
        }

        var farming = farm.Name != null;
        var gathering = gather.Active;
        var angling = fish.Active;
        var attuning = attune.Active;
        var fating = Fates.Active;
        var paused = fating ? Fates.Paused : farming ? farm.Paused : gathering ? gather.Paused : angling ? fish.Paused
            : attuning ? attune.Paused : movePaused;
        var text = fating ? $"{(paused ? "Paused: " : string.Empty)}{Fates.Name}"
            : farming ? $"{(paused ? "Paused" : farm.Resting ? "Resting" : "Farming")} {farm.Name}"
            : gathering ? gather.Wanted == 0 ? $"{(paused ? "Paused" : "Gathering")} nodes"
                : $"{(paused ? "Paused" : "Gathering")} {ItemName(gather.Wanted)}"
            : angling ? $"{(paused ? "Paused" : "Fishing")} {ItemName(fish.Wanted)}"
            : attuning ? attune.Status
            : Patrol.Active ? $"Walking spawn points: {Patrol.Left} left"
            : navStatus;
        var problem = fating ? Fates.Problem : farming ? farm.Problem : gathering ? gather.Problem : angling ? fish.Problem
            : Handing ? stuckReason : string.Empty;

        var handed = !(fating || farming || gathering || angling || attuning || movingGroup != null) && (Handing || Patrol.Active || repairing.Active);
        var active = fating || farming || gathering || angling || attuning || movingGroup != null || handed;
        var title = !active ? "Lantern"
            : paused ? "Paused"
            : fating ? "FATE"
            : farming ? farm.Resting ? "Resting" : "Farming"
            : gathering ? "Gathering"
            : angling ? "Fishing"
            : attuning ? "Attuning"
            : repairing.Active ? "Repairing"
            : handed ? "Handed over"
            : "Moving";
        DrawPanelHeader(title, farming || farm.Session.Any);

        // Under the header, what the job is on; the header already says which job.
        var about = fating ? Fates.Name
            : farming ? farm.Name ?? string.Empty
            : gathering ? gather.Wanted == 0 ? "Nodes" : ItemName(gather.Wanted)
            : angling ? ItemName(fish.Wanted)
            : text;
        // A running job's name and warnings are drawn inside its card.
        (panelAbout, panelProblem) = (about, problem);
        if (farming || gathering || angling || fating || attuning || Patrol.Active || Handing)
            return;

        if (about.Length > 0)
            PanelLine(about, PanelText, "status", "Status line", false, 0f);
        if (problem.Length > 0)
            PanelLine(problem, PanelText, "problem", "Warnings", false, 0f);
    }

    // Along the top: what it's doing, and the cogwheel, over a pink line like the list's.
    private void DrawPanelHeader(string title, bool expandable)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        // The same buttons and heading font as the list window.
        var size = 22f * scale;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var top = ImGui.GetCursorPos();
        using (settings.SidebarFont.Available ? settings.SidebarFont.Push() : null)
            PanelLine(title, title == "Lantern" ? PanelText : PanelAccent, "status", "Status line");

        // Only the idle window offers it; a running job keeps its list.
                var buttons = (expandable ? 3 : 2) + 1;
        var after = ImGui.GetCursorPos();
        ImGui.SetCursorPos(new Vector2(ImGui.GetWindowContentRegionMax().X - (buttons * size) - ((buttons - 1) * gap), top.Y));
        if (expandable)
        {
            var expanded = config.StatusExpanded;
            if (Theme.AccentIcon("##more", expanded ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown, PanelText, PanelAccent, size))
            {
                config.StatusExpanded = !expanded;
                saveConfig();
                log.Information("[Lists] Map panel {0}.", config.StatusExpanded ? "expanded" : "folded");
            }

            if (ImGui.IsItemHovered())
                Hint.Text(expanded ? "Hide this session's totals" : "Show this session's totals");
            ImGui.SameLine();
        }

        if (Theme.AccentIcon("##panelswap", FontAwesomeIcon.ExchangeAlt, PanelText, PanelAccent, size))
            SwapLanternSide();
        if (ImGui.IsItemHovered())
            Hint.Text(config.StatusCorner is MapCorner.UpperRight or MapCorner.LowerRight
                ? "Move to the left of the map" : "Move to the right of the map");
        ImGui.SameLine();

        if (Theme.AccentIcon("##panelcog", FontAwesomeIcon.Cog, PanelText, PanelAccent, size))
            cogClicked = true;
        if (ImGui.IsItemHovered())
            Hint.Text("Settings for this window: background, size and more");

        // Last, at the far right: the small window's + is in the same place.
        ImGui.SameLine();
        if (Theme.AccentIcon("##panelsmall", FontAwesomeIcon.Minus, PanelText, PanelAccent, size))
            SetPanelSmall(true);
        if (ImGui.IsItemHovered())
            Hint.Text("Smaller window: just the job, pause and stop");

        ImGui.SetCursorPos(new Vector2(after.X, Math.Max(after.Y, top.Y + size + (6f * scale))));
        Theme.AccentBar();
    }

    // Pause and stop along the bottom while something runs.
    private void DrawPanelControls()
    {
        var handed = Handing || Patrol.Active || repairing.Active || boards != null || purchase != null;
        var job = farm.Name != null || gather.Active || fish.Active || attune.Active || Fates.Active || movingGroup != null;
        if (!job && !handed)
            return;

        ImGui.Spacing();
        var width = ImGui.GetContentRegionAvail().X;
        if (!job)
        {
            var doer = handedPlugin.Length > 0 ? handedPlugin : loading?.Target.Plugin ?? string.Empty;
            var halt = Theme.Button("Stop##panelstop", new Vector2(BesideCog(doer, ImGui.GetFrameHeight()), 0f), on: true);
            Tip("Stop, and empty the queue.");
            HandoffCog("panel", doer, ImGui.GetFrameHeight());
            if (halt)
            {
                ClearJobs();
                stoppedHere = true;
                StopAll();
            }
            return;
        }

        var paused = Fates.Active ? Fates.Paused : farm.Name != null ? farm.Paused : gather.Active ? gather.Paused
            : fish.Active ? fish.Paused : attune.Active ? attune.Paused : movePaused;
        var stop = width * 0.35f;
        var hold = Theme.Button($"{(paused ? "Resume" : "Pause")}##panelpause", new Vector2(width - stop - ImGui.GetStyle().ItemSpacing.X, 0f), on: true);
        Tip(paused ? "Carry on where it left off." : "Pause the job; resume whenever you like.");
        if (hold)
            TogglePause(paused);
        ImGui.SameLine();
        var end = Theme.Button("Stop##panelstop", new Vector2(stop, 0f));
        Tip("Stop, and empty the queue.");
        if (end)
        {
            ClearJobs();
            stoppedHere = true;
            StopAll();
        }
    }

    private void TogglePause(bool paused)
    {
        var farming = farm.Name != null;
        var gathering = gather.Active;
        if (Fates.Active)
        {
            if (paused)
                Fates.Resume();
            else
                Fates.Pause();
        }
        else if (farming)
        {
            if (paused)
                farm.Resume();
            else
                farm.Pause();
        }
        else if (gathering)
        {
            if (paused)
                gather.Resume();
            else
                gather.Pause();
        }
        else if (fish.Active)
        {
            if (paused)
                fish.Resume();
            else
                fish.Pause();
        }
        else if (attune.Active)
        {
            if (paused)
                attune.Resume();
            else
                attune.Pause();
        }
        else if (paused)
        {
            // Carrying on with a walk keeps the shopping trip it belongs to.
            var (buying, picking) = (purchase, boards);
            MoveTo(movingGroup!);
            (purchase, boards) = (buying, picking);
        }
        else
        {
            movePaused = true;
            navStatus = "Paused.";
            navigation.Stop();
        }
    }

    // The number being typed, applied only once finished, so typing "15" doesn't stop at 1.

    /// <summary>The colour of the first of these lists (any list if none given) with something ticked.</summary>
    private Vector4? TickedColor(params EntityCategory[] categories)
    {
        foreach (var key in selectedGroups)
        {
            if (groupedEntities.TryGetValue(key, out var group)
                && (categories.Length == 0 || categories.Contains(group[0].Category)))
                return ColorFor(group[0].Category);
        }

        return null;
    }

    /// <summary>A list header whose chevron takes the list's colour while something in it is ticked.</summary>
    private bool Header(string label, string? section, params EntityCategory[] categories)
    {
        if (!InsideBox(ImGui.GetCursorScreenPos().X))
            CloseBox();
        var first = ImGui.GetWindowDrawList().VtxBuffer.Size;
        // A framed header's box starts left of the cursor, but its chevron is placed from the cursor.
        var start = ImGui.GetCursorScreenPos();
        // Labels carry a count, so they need "###": the id is then only what follows, and a list
        // stays open or closed when the count changes (a new zone, a search).
        var headerFlags = ImGuiTreeNodeFlags.None;
        // While searching the lists have their own ids, so your folding comes back after. All of them start closed;
        // only what you pick, or type in full, is opened.
        if (searchText.Length > 0)
            label += "-search";
        // ImGui remembers what was open even across a reload; a new id forgets the old, open-by-default state.
        label += "-closed";
        if (Revealing && categories.Any(Outlined))
            ImGui.SetNextItemOpen(true);
        // A row with a button on it must let the button take its own clicks.
        var buttonOn = categories.Contains(EntityCategory.Repair);
        if (buttonOn)
            headerFlags |= ImGuiTreeNodeFlags.AllowItemOverlap;
        // Say how many are ticked inside, so a closed list shows it. It goes before "###", so the id stays put.
        var ticked = selectedGroups.Count(k => groupedEntities.TryGetValue(k, out var inside) && categories.Contains(inside[0].Category));
        if (ticked > 0)
            label = label.Insert(label.IndexOf("###", StringComparison.Ordinal), $" [{ticked}]");
        // A slim row: no box until the mouse is on it, unless this heading was given its own look.
        var own = categories.Length > 0 ? config.ListHeadings.GetValueOrDefault(categories[0]) : null;
        var all = config.Look("heading");
        if (own == null && !all.Off && config.ItemLooks.ContainsKey("heading"))
            own = new HeadingStyle { Text = all.Colour, Percent = all.Size, Font = all.Font };
        var boxed = config.ItemLooks.GetValueOrDefault("headbox") is { Off: false } framedHead ? framedHead : null;
        var box = own?.Box ?? (boxed == null ? null : (boxed.Colour ?? Theme.Pink) with { W = 0.35f });
        // A list showing 0 is greyed, name and icon.
        ImGui.PushStyleColor(ImGuiCol.Text, label.Contains(" (0)", StringComparison.Ordinal) ? Theme.Muted : own?.Text ?? Theme.Text);
        ImGui.PushStyleColor(ImGuiCol.Header, box ?? Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, box is { } over ? Vector4.Lerp(over, Vector4.One, 0.1f) with { W = over.W } : Theme.Text with { W = 0.08f });
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, box is { } held ? Vector4.Lerp(held, Vector4.One, 0.2f) with { W = held.W } : Theme.Text with { W = 0.14f });
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        var headRound = (boxed?.Rounding ?? 4f) * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        if (boxed != null)
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, headRound);

        bool open;
        var (title, count) = SplitCount(label);
        using (own == null ? null : Fonts.Push(own.Font != 0 ? own.Font : config.Font, own.Percent))
        {
            // Spaces in front of the name, to leave room for the icon.
            var room = (int)Math.Ceiling(Math.Max((ImGui.GetFontSize() * 1.55f) - (ImGui.GetStyle().FramePadding.X * 2f), 0f)
                / Math.Max(ImGui.CalcTextSize(" ").X, 1f));
            // Shortened before it runs under the count at the right end.
            title = FitRow(title, ImGui.GetContentRegionAvail().X - ImGui.GetFontSize() - (ImGui.GetStyle().FramePadding.X * 2f)
                - (room * ImGui.CalcTextSize(" ").X) - (count.Length == 0 ? 0f : ImGui.CalcTextSize(count).X + (24f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale)));
            // Nothing inside: no arrow and nothing to open. Its own id, so the list is as you left it when it fills.
            // Not where the inside is how you fill it, or how you undo the filter that emptied it.
            // Hunt bills and sightseeing show how many there are to do, lit while there are any; at none they still open.
            var lit = section is "bills" or "sight" or "societies" or "deliveries" or "treasure";
            var fills = lit || section is "players" or "sets" or "timers" || section?.StartsWith("tab:", StringComparison.Ordinal) == true
                || (config.ActiveFatesOnly && categories.Contains(EntityCategory.Fate));
            if (count == "0" && !fills)
            {
                Chevrons.Bare(new string(' ', room) + title + "-none", headerFlags);
                open = false;
            }
            else
            {
                open = Chevrons.Header(new string(' ', room) + title, headerFlags);
            }

            var thick = all.Off ? 0f : all.Weight ?? 0f;
            var lined = all.Off ? 0f : all.StrokeWidth ?? 0f;
            if (thick > 0f || lined > 0f)
            {
                var pad_ = ImGui.GetStyle().FramePadding;
                Looks.Words(ImGui.GetWindowDrawList(), ImGui.GetFont(), ImGui.GetFontSize(),
                    ImGui.GetItemRectMin() + new Vector2(ImGui.GetFontSize() + (pad_.X * 3f), pad_.Y),
                    ImGui.GetColorU32(own?.Text ?? Theme.Text), new string(' ', room) + title,
                    ImGui.GetColorU32(all.Stroke ?? Black), lined, thick);
            }

            if (boxed != null)
            {
                var unit = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
                var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
                var frame = ImGui.GetWindowDrawList();
                var edgeWide = (boxed.Thickness ?? 1f) * unit;
                frame.AddRect(min, max, ImGui.GetColorU32(boxed.Colour ?? Theme.Pink), headRound, ImDrawFlags.None, edgeWide);
                if (boxed.StrokeWidth is > 0f)
                {
                    var wide = boxed.StrokeWidth.Value * unit;
                    var out_ = new Vector2((edgeWide + wide) / 2f);
                    frame.AddRect(min - out_, max + out_, ImGui.GetColorU32(boxed.Stroke ?? Black), headRound, ImDrawFlags.None, wide);
                }
            }

            // Dragging a row moves it within its group.
            if (section != null && ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 6f))
                draggedSection = section;
            DressRow(RowIcon(section, categories), count, lit && count != "0", section == null ? null : config.SectionIcons.GetValueOrDefault(section));
            if (count.Length > 0 && count != "0" && draggedSection == null && ImGui.IsItemHovered())
                Hint.Text(CountWhy(section, categories, count));
        }

        ImGui.PopStyleVar(boxed != null ? 2 : 1);
        ImGui.PopStyleColor(4);
        if (ImGui.IsItemToggledOpen() && count != "0")
            log.Information("[Lists] {0} {1} in zone {2}.", label[(label.IndexOf("###", StringComparison.Ordinal) + 3)..].Replace("-closed", string.Empty), open ? "opened" : "closed", clientState.TerritoryType);
        if (buttonOn)
            ImGui.SetItemAllowOverlap();
        var headerMin = ImGui.GetItemRectMin();
        var headerMax = ImGui.GetItemRectMax();
        if (categories.Length > 0 && TickedColor(categories) is { } color)
            TintChevron(first, start, ImGui.GetItemRectSize().Y,
                Vector4.Distance(color, own?.Text ?? Theme.Text) < 0.35f ? Theme.AccentText : color);

        // Right-click: tick or untick everything in the list; top-level lists can also be moved or hidden.
        MenuDock.Next();
        if (ImGui.BeginPopupContextItem($"##menu{label[(label.IndexOf("###", StringComparison.Ordinal) + 3)..]}"))
        {
            using var plain = Fonts.Plain();
            // What the list shows: a search narrows it, so only the matches are ticked or unticked.
            var shown = groupedEntities.Values
                .Where(g => categories.Contains(g[0].Category))
                .Where(g => searchText.Length == 0 || Matches(g, searchText))
                .Where(g => filters.GetValueOrDefault(g[0].Category, string.Empty) is var own && (own.Length == 0 || Matches(g, own)))
                .Where(g => !g[0].Doubtful && !RankHidden(g) && !KindHidden(g))
                .Select(g => g[0].GroupKey)
                .ToList();
            MenuTitle(SplitCount(label[..label.IndexOf("###", StringComparison.Ordinal)]).Title);
            headerMenu?.Invoke();
            if (!Manual && categories.Length == 1 && categories[0] == EntityCategory.AetherCurrent)
            {
                MenuPart("Do");
                var missing = Attune.Available(groupedEntities.Values.SelectMany(g => g)
                    .Where(e => e.Category == EntityCategory.AetherCurrent));
                if (MenuRow(FontAwesomeIcon.Play, $"Attune to all available ({missing.Count})", missing.Count > 0))
                {
                    stoppedHere = true;
                    StopAll();
                    navStatus = string.Empty;
                    attune.Start(missing);
                }
            }

            if (categories.Length > 0)
            {
                MenuPart("Organise");
                if (MenuRow(FontAwesomeIcon.CheckSquare, "Select all"))
                {
                    selectedGroups.UnionWith(shown);
                    log.Information("[Lists] Selected {0} entries.", shown.Count);
                }

                if (MenuRow(FontAwesomeIcon.Square, "Unselect all"))
                {
                    selectedGroups.ExceptWith(shown);
                    log.Information("[Lists] Unselected {0} entries.", shown.Count);
                }
            }

            if (categories.Length > 0 || section != null)
                MenuPart("Appearance");
            if (categories.Length > 0)
            {
                DrawCategoryStyle(label, categories);
                DrawSortMenu(categories);
            }

            if (section != null)
            {
                if (MenuSub(FontAwesomeIcon.ArrowsAlt, "Move"))
                {
                    // Selectables that leave the menu open, so a category can be stepped several places.
                    void Step(string name, int by)
                    {
                        if (ImGui.Selectable(name, false, ImGuiSelectableFlags.DontClosePopups))
                            MoveSection(section, by);
                    }

                    Step("Move up", -1);
                    Step("Move down", 1);
                    Step("Move to top", -100);
                    Step("Move to bottom", 100);
                    plain?.Dispose();
                    ImGui.EndMenu();
                }

                ImGui.Separator();
                headerDanger?.Invoke();
                // Settings has the checkboxes that bring it back.
                if (MenuRow(FontAwesomeIcon.EyeSlash, "Hide this category", danger: true))
                {
                    config.HiddenLists.Add(section);
                    saveConfig();
                }
            }

            plain?.Dispose();
            Hint.MenuRow();
            ImGui.EndPopup();
        }

        if (section != null)
        {
            headerSpans[section] = (headerMin.Y, headerMax.Y);
        }

        if (config.BoxOpenLists && open && section != null && sectionBox == null)
            OpenBox(start.X, headerMin, headerMax);
        return open;
    }

    // "Edit colour / icon" for everything in a category. Entries given their own keep it.
    private void DrawCategoryStyle(string label, EntityCategory[] categories)
    {
        if (!MenuSub(FontAwesomeIcon.Palette, "Appearance"))
            return;

        var title = label.Split(" (")[0];
        // Says what's about to be changed.
        ImGui.TextColored(Theme.AccentText, $"Category: {title}");
        ImGui.Separator();

        void SetIcon(string? icon)
        {
            foreach (var category in categories)
            {
                if (icon == null)
                    config.ListIcons.Remove(category);
                else
                    config.ListIcons[category] = icon;
            }

            saveConfig();
            log.Information("[Lists] {0}: category icon {1}.", title, icon ?? "back to default");
        }

        var size = ListSizeOf(categories[0]);
        var iconSize = size.X;
        var nameSize = size.Y;
        var resized = false;
        var bar = 150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ListPreview(title, categories);
        var tab = TabRow("category", "Heading", "Entries", "Colour");
        if (tab == 0)
        {
            DrawHeadingStyle(categories[0]);
        }

        if (tab == 1)
        {
            if (ImGui.MenuItem("Choose icon..."))
                Icons.PickFor(title, SetIcon, true);
            if (ImGui.MenuItem("Dot instead of an icon"))
                SetIcon("dot");
            Looks.Next = new() { Size = (int)(iconSize / UsualIconSize(categories[0]) * 100f), Colour = ColorFor(categories[0]) };
            Looks.Section("Icons", "the marks in this list, on the map", "dot");
            resized |= SliderAndBox("Size##icons", ref iconSize, 0.5f, 3f, UsualIconSize(categories[0]));
            Looks.End();
            Looks.Next = new() { Size = (int)(nameSize * 100f), Colour = ColorFor(categories[0]), Font = config.ListFonts.GetValueOrDefault(categories[0]) };
            Looks.Section("Names", "the words beside them", "Aa");
            resized |= SliderAndBox("Size##names", ref nameSize, 0.5f, 3f, 1f);
            var face = config.ListFonts.GetValueOrDefault(categories[0]);
            ImGui.SetNextItemWidth(bar);
            if (Fonts.Combo("Font##categoryfont", ref face, "Same as Lantern"))
            {
                foreach (var category in categories)
                    config.ListFonts[category] = face;
                saveConfig();
            }

            Looks.End();
            if (ImGui.MenuItem("Back to default entries"))
            {
                foreach (var category in categories)
                {
                    config.ListColors.Remove(category);
                    config.ListSizes.Remove(category);
                    config.ListFonts.Remove(category);
                }

                SetIcon(null);
                (iconSize, nameSize, resized) = (UsualIconSize(categories[0]), 1f, false);
                colorsChanged = true;
            }
        }

        if (tab == 2)
        {
            Looks.Next = new() { Colour = ColorFor(categories[0]) };
            Looks.Section("Colour", "of this list's marks and names", "dot");
            var color = ColorFor(categories[0]);
            ImGui.SetNextItemWidth(220f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
            if (ImGui.ColorPicker4("##categorycolour", ref color, ImGuiColorEditFlags.NoOptions | ImGuiColorEditFlags.NoLabel))
            {
                foreach (var category in categories)
                    config.ListColors[category] = color;
                colorsChanged = true;
            }

            Looks.End();
            if (ImGui.MenuItem("Reset colour"))
            {
                foreach (var category in categories)
                    config.ListColors.Remove(category);
                colorsChanged = true;
            }

            }

        if (resized)
        {
            foreach (var category in categories)
                config.ListSizes[category] = new Vector2(iconSize, nameSize);
            colorsChanged = true;
        }

        if (MenuFoot("Puts this list's icon, colour, sizes and heading back as they started"))
        {
            foreach (var category in categories)
            {
                config.ListIcons.Remove(category);
                config.ListColors.Remove(category);
                config.ListSizes.Remove(category);
                config.ListHeadings.Remove(category);
                config.ListFonts.Remove(category);
            }

            colorsChanged = true;
            saveConfig();
        }

        ImGui.EndMenu();
    }

    // The title bar of one list: its words, its box, their size and font.
    private void DrawHeadingStyle(EntityCategory category)
    {
        var heading = config.ListHeadings.GetValueOrDefault(category) ?? new HeadingStyle();
        var changed = false;
        Looks.Next = new() { Size = heading.Percent, Colour = heading.Text ?? Theme.AccentText, Font = heading.Font };
        Looks.Section("Heading words", "the list's title", "Aa");
        var text = heading.Text ?? Theme.AccentText;
        if (Looks.Colour("Text colour##heading", ref text, ImGuiColorEditFlags.NoInputs))
            (heading.Text, changed) = (text, true);
        if (Sliders.Reset("headingtext"))
            (heading.Text, changed) = (null, true);

        var usual = Plugin.PluginInterface.UiBuilder.DefaultFontSpec.SizePx;
        var pixels = (int)Math.Round(usual * heading.Percent / 100f);
        ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (ImGui.InputInt("Text size (px)##heading", ref pixels, 1, 4, default, ImGuiInputTextFlags.EnterReturnsTrue))
            (heading.Percent, changed) = ((int)Math.Round(Math.Clamp(pixels, 10, 32) * 100f / usual), true);
        if (Sliders.Reset("headingsize"))
            (heading.Percent, changed) = (100, true);

        var face = heading.Font;
        ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (Fonts.Combo("Font##heading", ref face, "Same as Lantern"))
            (heading.Font, changed) = (face, true);
        Looks.End();

        Looks.Next = new() { Colour = heading.Box ?? ImGui.GetStyle().Colors[(int)ImGuiCol.Header] };
        Looks.Section("Heading box", "behind the title", "box");
        var box = heading.Box ?? ImGui.GetStyle().Colors[(int)ImGuiCol.Header];
        if (Looks.Colour("Colour##heading", ref box, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar))
            (heading.Box, changed) = (box, true);
        if (Sliders.Reset("headingbox"))
            (heading.Box, changed) = (null, true);
        Looks.End();

        if (changed)
        {
            config.ListHeadings[category] = heading;
            colorsChanged = true;
        }

        if (ImGui.MenuItem("Back to the usual heading"))
        {
            config.ListHeadings.Remove(category);
            saveConfig();
        }
    }

    private List<List<MapEntity>> Sorted(EntityCategory category, IEnumerable<List<MapEntity>> groups)
    {
        var sort = config.ListSort.GetValueOrDefault(category, string.Empty);
        // What the list did before there was a choice: running FATEs first, then by level.
        return sort switch
        {
            "name" => groups.OrderBy(g => g[0].Name).ToList(),
            "level" => groups.OrderBy(SortLevel).ThenBy(g => g[0].Name).ToList(),
            "time" => groups.OrderBy(SortTime).ThenBy(g => g[0].Name).ToList(),
            "rank" => groups.OrderBy(g => RankPlace(g[0].Rank)).ThenBy(SortLevel).ThenBy(g => g[0].Name).ToList(),
            "rankdown" => groups.OrderByDescending(g => RankPlace(g[0].Rank)).ThenBy(SortLevel).ThenBy(g => g[0].Name).ToList(),
            _ => groups.OrderByDescending(g => g[0].Active)
                .ThenBy(g => g.Where(e => e.Level > 0).Select(e => e.Level).DefaultIfEmpty(0).Min())
                .ThenBy(g => g[0].Name)
                .ToList(),
        };
    }

    private Dalamud.Game.ClientState.Fates.IFate? LiveFate(List<MapEntity> group) =>
        fateTable.FirstOrDefault(f => f.FateId == group[0].DataId);

    private static int RankPlace(string rank) => rank switch { "B" => 0, "A" => 1, "S" => 2, _ => 3 };

    // Hunt marks of a rank you've switched off aren't listed.
    private bool RankHidden(List<MapEntity> group) =>
        group[0].Category == EntityCategory.HuntMark && config.HiddenRanks.Contains(group[0].Rank);

    private void DrawRankToggles()
    {
        var ranks = new[] { "B", "A", "S" };
        var showing = string.Join(", ", ranks.Where(r => !config.HiddenRanks.Contains(r)));
        ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X, 160f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale));
        if (!Chevrons.BeginCombo("##rankshown", showing.Length > 0 ? $"Ranks: {showing}" : "No ranks shown"))
            return;

        foreach (var rank in ranks)
        {
            var shown = !config.HiddenRanks.Contains(rank);
            if (!ImGui.Checkbox($"Rank {rank}##rankshown", ref shown))
                continue;

            if (shown)
            {
                config.HiddenRanks.Remove(rank);
            }
            else
            {
                config.HiddenRanks.Add(rank);
                // Hidden ones come off the map too.
                selectedGroups.RemoveWhere(k => groupedEntities.TryGetValue(k, out var group)
                    && group[0].Category == EntityCategory.HuntMark && group[0].Rank == rank);
            }

            saveConfig();
            log.Information("[Lists] Rank {0} hunt marks {1}.", rank, shown ? "shown" : "hidden");
        }

        ImGui.EndCombo();
    }

    private int SortLevel(List<MapEntity> group)
    {
        if (group[0].Category == EntityCategory.Fate)
            return LiveFate(group)?.Level ?? int.MaxValue;

        if (group[0].Category is EntityCategory.Mining or EntityCategory.Botany or EntityCategory.Fishing)
        {
            var levels = ItemsAt(group).Select(i => int.TryParse(new string(LevelTag(i).Where(char.IsDigit).ToArray()), out var n) ? n : 0)
                .Where(n => n > 0).ToList();
            return levels.Count > 0 ? levels.Min() : int.MaxValue;
        }

        return group.Where(e => e.Level > 0).Select(e => e.Level).DefaultIfEmpty(int.MaxValue).Min();
    }

    // Least time left first; ones still waiting to be started have no clock, so they go last.
    private long SortTime(List<MapEntity> group) => LiveFate(group) is { TimeRemaining: > 0 } fate
        && fate.State == Dalamud.Game.ClientState.Fates.FateState.Running ? fate.TimeRemaining : long.MaxValue;

    private void DrawSortMenu(EntityCategory[] categories)
    {
        if (!MenuSub(FontAwesomeIcon.Sort, "Sort by"))
            return;

        var current = config.ListSort.GetValueOrDefault(categories[0], string.Empty);
        var fates = categories.Contains(EntityCategory.Fate);
        var levelled = categories.Any(c => c is EntityCategory.Monster or EntityCategory.HuntMark or EntityCategory.Fate
            or EntityCategory.Mining or EntityCategory.Botany or EntityCategory.Fishing);
        var hunts = categories.Contains(EntityCategory.HuntMark);
        foreach (var (name, value) in new[] { ("Usual order", string.Empty), ("Name", "name"), ("Level", "level"), ("Time remaining", "time"),
            ("Rank: B, A, S", "rank"), ("Rank: S, A, B", "rankdown") })
        {
            if (value.StartsWith("rank", StringComparison.Ordinal) && !hunts)
                continue;

            if ((value == "level" && !levelled) || (value == "time" && !fates) || !ImGui.MenuItem(name, string.Empty, current == value))
                continue;

            foreach (var category in categories)
            {
                if (value.Length == 0)
                    config.ListSort.Remove(category);
                else
                    config.ListSort[category] = value;
            }

            saveConfig();
            log.Information("[Lists] {0} sorted by {1}.", categories[0], name);
        }

        ImGui.EndMenu();
    }

    // What kind of FATE it is, going by its map icon, and how long it has left.
    private void DrawFateTooltip(List<MapEntity> group)
    {
        if (LiveFate(group) is not { } fate)
            return;

        var kind = fate.MapIconId switch
        {
            60501 => "Kill enemies",
            60502 => "Boss",
            60503 => "Collect and hand in",
            60504 => "Defend",
            60505 => "Escort",
            _ => "Special",
        };
        if (!Hint.Begin("tip:fate", "FATE details"))
            return;
        ImGui.TextColored(Theme.AccentText, $"{kind} FATE \u00b7 level {fate.Level}");
        if (fate.State == Dalamud.Game.ClientState.Fates.FateState.Preparing)
            ImGui.TextUnformatted("Waiting to be started: talk to its NPC");
        else
            ImGui.TextUnformatted($"{Clock(TimeSpan.FromSeconds(Math.Max(fate.TimeRemaining, 0)))} left \u00b7 {fate.Progress}% done");
        var objective = fate.Objective.TextValue;
        if (objective.Length > 0)
        {
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 22f);
            ImGui.TextColored(Theme.Muted, objective);
            ImGui.PopTextWrapPos();
        }

        ImGui.EndTooltip();
    }

    // Recolours the chevron ImGui already drew: the text-coloured vertices in the square at the left of a
    // header or title bar. The label starts to the right of that square, so it keeps its colour.
    private static void TintChevron(int firstVertex, Vector2 corner, float height, Vector4 color)
    {
        const uint Rgb = 0x00FFFFFF;
        var draw = ImGui.GetWindowDrawList();
        var from = ImGui.GetColorU32(ImGuiCol.Text) & Rgb;
        var to = ImGui.GetColorU32(color) & Rgb;
        var right = corner.X + ImGui.GetStyle().FramePadding.X + ImGui.GetFontSize() + 1f;

        for (var i = firstVertex; i < draw.VtxBuffer.Size; i++)
        {
            ref var vertex = ref draw.VtxBuffer.Ref(i);
            if ((vertex.Col & Rgb) == from
                && vertex.Pos.X >= corner.X - 1f && vertex.Pos.X <= right
                && vertex.Pos.Y >= corner.Y - 1f && vertex.Pos.Y <= corner.Y + height + 1f)
                vertex.Col = (vertex.Col & ~Rgb) | to;
        }
    }

    /// <summary>
    /// One list: a header with All / None buttons, then a checkbox per entry. A checked entry is marked on the map.
    /// </summary>
    private void DrawCategory(EntityCategory category, string? section = null)
    {
        var groups = Sorted(category, groupedEntities.Values
            .Where(g => g[0].Category == category)
            .Where(g => searchText.Length == 0 || Matches(g, searchText)));

        var row = ImGui.GetCursorScreenPos();
        var rowRight = row.X + ImGui.GetContentRegionAvail().X;
        // The Repairs row leaves out its count, to make room for its button.
        var count = category == EntityCategory.Repair ? string.Empty : $" ({groups.Count})";
        var shownOpen = Header($"{CategoryLabel(category)}{count}###{category}", section, category);
        if (category == EntityCategory.Repair && groups.Count > 0)
            DrawRepairButton(row.Y, rowRight);
        if (!shownOpen)
            return;

        // Hunt marks are few enough to do without a search of their own.
        if (category != EntityCategory.HuntMark)
            groups = FilterList(category, groups);
        groups = groups.Where(g => !RankHidden(g) && !KindHidden(g)).ToList();

        if (category == EntityCategory.Fate)
        {
            var activeOnly = config.ActiveFatesOnly;
            if (ImGui.Checkbox("Active only", ref activeOnly))
            {
                config.ActiveFatesOnly = activeOnly;
                saveConfig();
                refreshTimer.Restart();
            }
        }

        // With some aether currents already attuned, only the missing ones are worth ticking.
        var missingOnly = category == EntityCategory.AetherCurrent && groups.Any(g => Attuned(g[0]));
        // One box for ticking: it shows how many are, and offers all or none.
        var chosenCount = groups.Count(g => selectedGroups.Contains(g[0].GroupKey));
        ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X, 160f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale));
        if (Chevrons.BeginCombo($"##tick{category}", $"{chosenCount} selected"))
        {
            if (ImGui.Selectable(missingOnly ? "Select all unattuned" : "Select all"))
            {
                // Doubtful ones are only ticked one at a time.
                foreach (var group in groups.Where(g => !g[0].Doubtful && !(missingOnly && Attuned(g[0]))))
                    selectedGroups.Add(group[0].GroupKey);
                log.Information("Selected all {0} {1}.", groups.Count, CategoryLabel(category));
            }

            if (ImGui.Selectable("Select none"))
            {
                foreach (var group in groups)
                    selectedGroups.Remove(group[0].GroupKey);
                log.Information("Cleared {0}.", CategoryLabel(category));
            }

            ImGui.EndCombo();
        }

        // Colour swatch: click to pick; right-click to go back to the default.
        ImGui.SameLine();
        var color = ColorFor(category);
        if (ColorSwatch($"list{category}", string.Empty, ref color, out var resetList))
        {
            config.ListColors[category] = color;
            colorsChanged = true;
        }

        if (resetList && config.ListColors.Remove(category))
            colorsChanged = true;

        if (category == EntityCategory.HuntMark)
            DrawRankToggles();
        if (category == EntityCategory.Fate)
            DrawFateKindFilter();

        if (category == EntityCategory.Monster)
        {
            DrawMonsterTier("With level", groups.Where(g => g.Any(e => e.Level > 0)).ToList(), ImGuiTreeNodeFlags.DefaultOpen, null);
            DrawMonsterTier("No level", groups.Where(g => !g.Any(e => e.Level > 0)).ToList(), ImGuiTreeNodeFlags.None,
                "Less certain. Ones that all share a single spot are probably inside a quest or duty.");
            return;
        }

        var locked = config.GroupLocked && CanLock(category)
            ? groups.Where(g => LockNote(g).Length > 0).ToList() : new List<List<MapEntity>>();
        foreach (var group in groups.Except(locked))
            DrawEntry(group);
        DrawLockedTier(category, locked);
    }

    private void DrawMonsterTier(string name, List<List<MapEntity>> groups, ImGuiTreeNodeFlags flags, string? note)
    {
        // While searching, a separate id so it opens to show results.
        if (searchText.Length > 0)
            flags = ImGuiTreeNodeFlags.DefaultOpen;
        if (Revealing && groups.Any(g => outlined.Contains(g[0].GroupKey)))
            ImGui.SetNextItemOpen(true);
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.AccentText);
        var open = Chevrons.Tree($"{name} ({groups.Count})###tier{name}{(searchText.Length > 0 ? "-search" : string.Empty)}", flags);
        ImGui.PopStyleColor();
        if (!open)
            return;

        if (note != null && groups.Count > 0)
            Theme.Wrapped(note, Theme.Muted);
        foreach (var group in groups)
            DrawEntry(group);
        ImGui.TreePop();
    }

    private void DrawEntry(List<MapEntity> group)
    {
            var category = group[0].Category;
            var row = config.Look("rowname") is { Off: false } chosenRow ? chosenRow : new ItemLook();
            using var listFont = Fonts.Push(row.Font != 0 ? row.Font : config.ListFonts.GetValueOrDefault(category), row.Size);
            var key = group[0].GroupKey;
            var selected = selectedGroups.Contains(key);
            var gatherable = category is EntityCategory.Mining or EntityCategory.Botany or EntityCategory.Fishing;
            if (gatherable)
            {
                var opened = openNodes.Contains(key);
                if (Theme.IconCircle($"##items{key}", opened ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight,
                        Theme.Muted, ImGui.GetFrameHeight(), false) && !openNodes.Remove(key))
                    openNodes.Add(key);
                ImGui.SameLine(0, 2f);
            }

            // The entry's colour applies to its name only, not to the right-click menu below.
            bool clicked;
            var nameColor = config.EntryNameColors.TryGetValue(key, out var ownName) ? ownName : row.Colour ?? ColorFor(group[0]);
            var iconColor = ColorFor(group[0]);
            // Mostly grey while it is dead.
            var down = seen.IsDown(group);
            var countdown = down && config.ShowRespawnRing && seen.RespawnsIn(group) is var back && back > TimeSpan.Zero ? $"{back:m\\:ss}  " : string.Empty;
            if (down)
                nameColor = Vector4.Lerp(nameColor, new Vector4(0.5f, 0.5f, 0.5f, nameColor.W), 0.8f);
            // A chosen icon sits between the box and the name, with spaces in the label making room for it.
            // A list's usual icon, the same on every row, only took room from the names. Letters and ones you picked still show.
            var plainIcon = !config.RowIcons && IconOf(key) == Icons.Default(category, group[0].Rank) && !IconOf(key).StartsWith("text:", StringComparison.Ordinal);
            var icon = Icons.IsPicture(IconOf(key)) && !plainIcon ? IconOf(key) : string.Empty;
            var half = ImGui.GetFontSize() / 2f;
            var room = icon.Length == 0 ? string.Empty
                : new string(' ', (int)MathF.Ceiling(((half * 2f) + (10f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale)) / ImGui.CalcTextSize(" ").X));
            using (Dalamud.Interface.Utility.Raii.ImRaii.PushColor(ImGuiCol.Text, nameColor))
                clicked = ImGui.Checkbox($"{room}{countdown}{EntryLabel(group)}###{key}", ref selected);

            if (row.StrokeWidth is > 0f || row.Weight is > 0f)
            {
                var style = ImGui.GetStyle();
                Looks.Words(ImGui.GetWindowDrawList(), ImGui.GetFont(), ImGui.GetFontSize(),
                    ImGui.GetItemRectMin() + new Vector2(ImGui.GetFrameHeight() + style.ItemInnerSpacing.X, style.FramePadding.Y),
                    ImGui.GetColorU32(nameColor), $"{room}{countdown}{EntryLabel(group)}", ImGui.GetColorU32(row.Stroke ?? Black),
                    row.StrokeWidth ?? 0f, row.Weight ?? 0f);
            }

            if (category == EntityCategory.Fate && ImGui.IsItemHovered())
                DrawFateTooltip(group);
            // An aetheryte or shard is ringed on the map while it's pointed at.
            if (ImGui.IsItemHovered())
            {
                if (group[0].Crystal)
                    overlay.Highlight = group[0].World;
                else
                    overlay.Pointed.AddRange(group.Where(e => e.HasPosition).Select(e => e.World));
            }

            if (outlined.Contains(key))
            {
                var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
                var from = ImGui.GetItemRectMin() - new Vector2(2f * scale, 1f * scale);
                var to = new Vector2(ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X, ImGui.GetItemRectMax().Y + (1f * scale));
                ImGui.GetWindowDrawList().AddRect(from, to, ImGui.GetColorU32(Theme.BrandPink), 4f * scale, ImDrawFlags.None, 2f * scale);
                if (scrollToOutlined)
                {
                    scrollToOutlined = false;
                    ImGui.SetScrollHereY(0.3f);
                }
            }

            if (icon.Length > 0)
            {
                var min = ImGui.GetItemRectMin();
                var at = new Vector2(min.X + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + half,
                    min.Y + (ImGui.GetFrameHeight() / 2f));
                Icons.Draw(ImGui.GetWindowDrawList(), at, half, icon, ImGui.GetColorU32(down ? nameColor : iconColor),
                    ImGui.GetColorU32(BorderOf(key).Color), 0f);
            }

            if (clicked)
            {
                if (selected)
                {
                    selectedGroups.Add(key);
                    CountSearched(group);
                }
                else
                    selectedGroups.Remove(key);

                log.Information("{0} '{1}' {2}.", category, group[0].Name, selected ? "marked" : "unmarked");

                // Ticking a boss FATE goes to do it, or what leads to it; unticking calls that off.
                if (category == EntityCategory.Fate && SpecialFates.Named(group[0].Name) is { } boss)
                {
                    if (selected)
                        StartMarkFates(boss.Plan);
                    else if (Fates.Active && Fates.Plan == boss.Plan)
                    {
                        stoppedHere = true;
                        StopAll();
                    }
                }

                if (category == EntityCategory.HuntMark && group[0].Rank == "S")
                {
                    if (selected)
                        DoMark(key, group);
                    else if (markJob == key)
                    {
                        markJob = null;
                        stoppedHere = true;
                        StopAll();
                    }
                }
            }

            if (category == EntityCategory.Fate && SpecialFates.Named(group[0].Name) is { } about && ImGui.IsItemHovered() && LiveFate(group) == null)
                Hint.Text($"Boss FATE, not up. {about.Plan.Condition}.\nTick it to go.");

            // An S rank says what brings it out, whether or not it's ticked.
            if (category == EntityCategory.HuntMark && ImGui.IsItemHovered() && SpecialStatus(group) is { } rank
                && SpecialMarks.For(group[0].DataId, dataManager) is { } needs)
                Hint.Text($"{MarkLine(group[0].DataId, needs)}.\n{rank.Text}");

            MenuDock.Next();
            if (ImGui.BeginPopupContextItem($"##ctx{key}"))
            {
                using var plain = Fonts.Plain();
                if (!config.HasRightClicked)
                {
                    config.HasRightClicked = true;
                    saveConfig();
                }

                // With several ticked, and this one among them, the actions cover all of them.
                var several = selectedGroups.Contains(key) && selectedGroups.Count(groupedEntities.ContainsKey) > 1;
                var picked = several ? selectedGroups.Where(groupedEntities.ContainsKey).ToList() : new List<string> { key };

                MenuTitle($"{NameKind(category).Replace(" name", string.Empty)}: {group[0].Name}");
                if (!Manual || MayWalk(category))
                {
                    MenuPart("Do");
                    if (MenuRow(FontAwesomeIcon.Walking, "Move to"))
                        MoveTo(group);
                    if (Manual)
                    {
                        // Walking is all there is without automation.
                    }
                    else if (several)
                        DrawSelectedMenu(category);
                    else if (category == EntityCategory.Monster && MenuRow(FontAwesomeIcon.Crosshairs, "Farm"))
                    {
                        CountSearched(group);
                        StartFarm(group);
                    }
                    else if (category == EntityCategory.HuntMark && MarkFates.For(group[0].DataId, dataManager) is { } wanted && MenuRow(FontAwesomeIcon.Play, "Farm its FATEs"))
                        StartMarkFates(wanted);
                    else if (category == EntityCategory.Fate && MenuRow(FontAwesomeIcon.Play, "Do this FATE"))
                        StartFate(group);
                }

                if (category == EntityCategory.Fate && MenuRow(FontAwesomeIcon.Forward, "Skip when chaining", selected: config.SkipFateNames.Contains(group[0].Name)))
                {
                    if (!config.SkipFateNames.Remove(group[0].Name))
                        config.SkipFateNames.Add(group[0].Name);
                    saveConfig();
                }

                MenuPart("Organise");
                DrawFavouriteItem(picked);
                DrawTabMenu(picked);

                MenuPart("Appearance");
                // Only the entry that was right-clicked, whatever else is ticked.
                if (MenuSub(FontAwesomeIcon.Palette, "Appearance"))
                {
                    MenuTitle($"Entry: {group[0].Name}");
                    if (ImGui.MenuItem("Icon, colour and size..."))
                        Icons.Pick(new List<string> { key }, config.EntryIcons.GetValueOrDefault(key, string.Empty));

                    if (ImGui.MenuItem("Only show icon", string.Empty, config.IconOnly.Contains(key)))
                    {
                        if (!config.IconOnly.Remove(key))
                            config.IconOnly.Add(key);
                        saveConfig();
                        log.Information("[Lists] {0}: name on the map {1}.", key, config.IconOnly.Contains(key) ? "hidden" : "shown");
                    }

                    if (category is EntityCategory.Monster or EntityCategory.HuntMark)
                        RingLooksItem();
                    plain?.Dispose();
                    ImGui.EndMenu();
                }

                if (MenuRow(FontAwesomeIcon.InfoCircle, "More info"))
                    infoKey = key;
                ImGui.Separator();
                if (MenuRow(FontAwesomeIcon.Stop, "Stop moving", danger: true))
                {
                    ClearJobs();
                    stoppedHere = true;
                    StopAll();
                }
                plain?.Dispose();
                Hint.MenuRow();
                ImGui.EndPopup();
            }

            DrawUnsure(group);

            if (SpecialStatus(group) is { } status)
            {
                // Not up: a globe on the same line opens Faloop to check.
                if (!status.Up)
                {
                    ImGui.SameLine();
                    var side = ImGui.GetFrameHeight();
                    ImGui.SetCursorPosX(Math.Min(ImGui.GetCursorPosX(), ImGui.GetWindowContentRegionMax().X - side));
                    if (Theme.AccentIcon($"##faloop{key}", FontAwesomeIcon.Globe, Theme.Muted, Theme.AccentText, side))
                        Dalamud.Utility.Util.OpenLink("https://faloop.app/");
                    if (ImGui.IsItemHovered())
                    {
                        // Where to look once the page is open.
                        var world = objectTable.LocalPlayer?.CurrentWorld.ValueNullable?.Name.ExtractText() ?? "your world";
                        var tab = category == EntityCategory.Fate ? "FATEs" : "S-Ranks";
                        Hint.Text($"Faloop: open the {tab} tab and pick {world}.\n{status.Text}");
                    }
                }

                ImGui.Indent();
                if (status.Up)
                    Theme.Wrapped(status.Text, Theme.Pink);

                if (category == EntityCategory.HuntMark && selectedGroups.Contains(key) && SpecialMarks.For(group[0].DataId, dataManager) is { } mark)
                {
                    Theme.Wrapped($"{MarkLine(group[0].DataId, mark)}.", Theme.AccentText);
                    if (!Manual && (mark.Work != SpecialMarks.Work.None || MarkFates.For(group[0].DataId, dataManager) != null)
                        && Theme.SmallButton($"Do that##{key}"))
                        DoMark(key, group);
                }

                ImGui.Unindent();
            }

            if (gatherable && openNodes.Contains(key))
                DrawNodeItems(group, key);
    }

    /// <summary>Draws a list's filter box and returns the entries that pass it.</summary>
    private List<List<MapEntity>> FilterList(EntityCategory category, List<List<MapEntity>> groups)
    {
        var name = filters.GetValueOrDefault(category, string.Empty);

        ImGui.SetNextItemWidth(-1f);
        var hint = category switch
        {
            EntityCategory.Vendor => "Search name or item sold...",
            EntityCategory.Monster or EntityCategory.HuntMark => "Search name or drop...",
            _ => "Search...",
        };
        ImGui.InputTextWithHint($"##filter{category}", hint, ref name, 128);
        Theme.ClearBox(ref name);

        filters[category] = name;
        return groups
            .Where(g => name.Length == 0 || Matches(g, name))
            .ToList();
    }

    // By the entry's name, or by anything it leads to: a quest, an item sold, dropped, gathered or fished.
    private bool Matches(List<MapEntity> group, string text) =>
        group[0].Name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Terms(group).Any(t => t.Term.Contains(text, StringComparison.OrdinalIgnoreCase));

    // Looked up once per entry; searching runs every frame.
    private readonly Dictionary<string, List<(string Term, string Kind)>> terms = new();
    private ILookup<uint, string>? questsByGiver;

    private List<(string Term, string Kind)> Terms(List<MapEntity> group)
    {
        var category = group[0].Category;
        var ids = group.Select(e => e.DataId).Distinct().ToList();
        var cacheKey = $"{group[0].GroupKey}|{string.Join(",", ids)}";
        if (terms.TryGetValue(cacheKey, out var cached))
            return cached;

        var found = new List<(string, string)>();
        switch (category)
        {
            case EntityCategory.Npc or EntityCategory.Vendor or EntityCategory.Repair or EntityCategory.CardPlayer:
                questsByGiver ??= dataManager.GetExcelSheet<Lumina.Excel.Sheets.Quest>()
                    .Select(q => (Giver: q.IssuerStart.RowId, Name: q.Name.ExtractText()))
                    .Where(q => q.Giver != 0 && q.Name.Length > 0)
                    .ToLookup(q => q.Giver, q => q.Name);
                found.AddRange(ids.SelectMany(id => questsByGiver[id]).Select(n => (n, "quest")));
                if (category == EntityCategory.Vendor)
                    found.AddRange(ids.SelectMany(id => NpcRoles.Of(id, dataManager).Sells).Select(n => (n, "sold")));
                break;

            case EntityCategory.Monster or EntityCategory.HuntMark:
                found.AddRange(ids.SelectMany(DropNames).Select(n => (n, "drop")));
                break;

            case EntityCategory.Mining or EntityCategory.Botany:
                found.AddRange(ItemsAt(group).Select(i => (ItemName(i), "gather")));
                break;

            case EntityCategory.Fishing:
                found.AddRange(ItemsAt(group).Select(i => (ItemName(i), "fish")));
                break;
        }

        return terms[cacheKey] = found.Distinct().ToList();
    }

    private List<(string Term, string Detail)> suggestions = new();
    private string? suggestedFor;

    // Names on this map matching what's typed, those starting with it first.
    private List<(string Term, string Detail)> Suggestions()
    {
        if (suggestedFor == searchText)
            return suggestions;

        suggestedFor = searchText;
        suggestions = new();
        var text = searchText.Trim();
        if (text.Length < 2)
            return suggestions;

        suggestions = groupedEntities.Values
            .SelectMany(group =>
            {
                var name = group[0].Name;
                return Terms(group)
                    .Select(t => (t.Term, Detail: $"{t.Kind}: {name}"))
                    .Prepend((Term: name, Detail: CategoryLabel(group[0].Category)));
            })
            .Where(t => t.Term.Contains(text, StringComparison.OrdinalIgnoreCase))
            .GroupBy(t => t.Term, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Term: g.Key, Detail: g.Count() == 1 ? g.First().Detail : $"{g.First().Detail} +{g.Count() - 1}"))
            .OrderByDescending(t => t.Term.StartsWith(text, StringComparison.OrdinalIgnoreCase))
            .ThenBy(t => t.Term)
            .Take(8)
            .ToList();
        return suggestions;
    }

    // What a picked suggestion points at: its lists open once and the entries get a border until the search changes.
    private string? picked;
    private readonly HashSet<string> outlined = new();
    private int revealUntil;
    private bool scrollToOutlined;

    private bool Revealing => ImGui.GetFrameCount() <= revealUntil;

    private void Pick(string term)
    {
        searchText = picked = term;
        outlined.Clear();
        foreach (var group in groupedEntities.Values)
        {
            if (!group[0].Name.Equals(term, StringComparison.OrdinalIgnoreCase)
                && !Terms(group).Any(t => t.Term.Equals(term, StringComparison.OrdinalIgnoreCase)))
                continue;

            outlined.Add(group[0].GroupKey);
            // A spot's items are shown too, so the one searched for can be seen.
            if (group[0].Category is EntityCategory.Mining or EntityCategory.Botany or EntityCategory.Fishing)
                openNodes.Add(group[0].GroupKey);
        }

        // Picking an item sets it on whatever drops it there and then, ticked or not, so hunting one later counts the
        // item even with the box cleared.
        foreach (var key in outlined)
            if (groupedEntities.TryGetValue(key, out var found))
                CountSearched(found);

        revealUntil = ImGui.GetFrameCount() + 1;
        scrollToOutlined = true;
        log.Information("[Lists] Showing {0} entries for \"{1}\".", outlined.Count, term);
    }

    // A monster found by searching for something it drops is hunted for that item, not by kills.
    private void CountSearched(List<MapEntity> group)
    {
        var text = searchText.Trim();
        if (group[0].Category is not (EntityCategory.Monster or EntityCategory.HuntMark) || text.Length < 3
            || group[0].Name.Contains(text, StringComparison.OrdinalIgnoreCase))
            return;

        var found = group.SelectMany(e => MonsterDrops.Of(e.DataId)).Distinct()
            .Where(id => ItemName(id).Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        // The item typed in full, or the only one of its drops that fits what's typed.
        var item = found.FirstOrDefault(id => ItemName(id).Equals(text, StringComparison.OrdinalIgnoreCase));
        if (item == 0 && found.Count == 1)
            item = found[0];
        if (item == 0 || huntDrops.GetValueOrDefault(group[0].Name) == item)
            return;

        huntDrops[group[0].Name] = item;
        farm.SetTarget(group[0].Name, item, huntAmounts.GetValueOrDefault(group[0].Name));
        log.Information("[Farm] {0} counts {1}, as that was searched for.", group[0].Name, ItemName(item));
    }

    private bool Outlined(EntityCategory category) => outlined.Any(k => groupedEntities.TryGetValue(k, out var group) && group[0].Category == category);

    // Click one to fill it in.
    private void DrawSuggestions()
    {
        var shown = Suggestions();
        // They stay when the box holds one in full: that row is how you see what was found, and click it.
        if (shown.Count == 0)
            return;

        foreach (var (term, detail) in shown)
        {
            if (ImGui.Selectable($"{term}##suggest"))
                Pick(term);
            ImGui.Indent();
            Theme.Wrapped(detail, Theme.Muted);
            ImGui.Unindent();
        }

        ImGui.Separator();
    }

    // Item names are looked up once per monster.
    private readonly Dictionary<uint, List<string>> dropNames = new();

    private List<string> DropNames(uint nameId)
    {
        if (!dropNames.TryGetValue(nameId, out var names))
        {
            var items = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>();
            names = MonsterDrops.Of(nameId)
                .Select(id => items.GetRowOrDefault(id)?.Name.ExtractText() ?? string.Empty)
                .Where(n => n.Length > 0)
                .ToList();
            dropNames[nameId] = names;
        }

        return names;
    }

    // "Lv 56 - sorbet  x9"; a range when the spawns differ, and just the name when there is no level.
    private static bool Attuned(MapEntity thing) => Attune.Has(thing);

    private string EntryLabel(List<MapEntity> group)
    {
        var levels = group.Where(e => e.Level > 0).Select(e => e.Level).ToList();
        var level = levels.Count == 0 ? string.Empty
            : levels.Min() == levels.Max() ? $"Lv {levels.Min()} - "
            : $"Lv {levels.Min()}-{levels.Max()} - ";
        var suffix = group[0].Active ? " (active)" : group.Count > 1 ? $"  x{group.Count}" : string.Empty;
        if (group[0].Category == EntityCategory.AetherCurrent && Attuned(group[0]))
            suffix = " (attuned)";
        // Killed ones have no dot on the map, so say how many of the spots are up.
        if (group.Count > 1 && seen.DeadSpots(group).Count is var dead and > 0)
            suffix += $" ({group.Count - dead} up)";
        // A hunt mark's rank is the letter icon beside it, so it isn't written out too.
        return level + group[0].Name + suffix;
    }

    /// <summary>Every position of every ticked entry, with its list's colour.</summary>
    private List<(Vector3 World, Vector4 Color, string Name, float Radius, Vector2 Size, Vector4 Border, float BorderWidth, string Icon, MapOverlay.NameStyle Text)> SelectedPoints() =>
        selectedGroups
            .Where(groupedEntities.ContainsKey)
            .SelectMany(key => groupedEntities[key])
            .Where(e => e.HasPosition)
            .Select(e => (e.World, ColorFor(e),
                config.IconOnly.Contains(e.GroupKey) ? MapOverlay.NoName + e.GroupKey : MapName(e),
                e.Radius, SizeOf(e.GroupKey), BorderOf(e.GroupKey).Color, BorderOf(e.GroupKey).Width,
                IconOf(e.GroupKey), NameStyleOf(e.GroupKey, ColorFor(e))))
            .ToList();

    // What is written beside a mark. Field aether currents go unnamed.
    private static string MapName(MapEntity e) => e.Category switch
    {
        EntityCategory.Mining or EntityCategory.Botany => $"Lv {e.Level} {e.Name}",
        EntityCategory.AetherCurrent => e.Crystal ? e.Name : e.Name.StartsWith("Quest", StringComparison.Ordinal) ? "Quest aethercurrent" : string.Empty,
        _ => e.Name,
    };

    // Where the ticked entries' monsters were killed lately.
    private Dictionary<Vector3, (TimeSpan Left, TimeSpan Total)> DeadPoints() =>
        selectedGroups
            .Where(groupedEntities.ContainsKey)
            .SelectMany(key => seen.DeadSpots(groupedEntities[key]))
            .GroupBy(d => d.Key.World)
            .ToDictionary(g => g.Key, g => g.First().Value);

    /// <summary>Details for one entry, opened from its right-click menu.</summary>
    private void DrawInfoWindow()
    {
        if (infoKey is null)
            return;

        if (!groupedEntities.TryGetValue(infoKey, out var group))
        {
            infoKey = null;
            return;
        }

        var open = true;
        using var theme = Theme.Scope();
        ImGui.SetNextWindowSize(new Vector2(360f, 420f) * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver);
        if (ImGui.Begin($"{group[0].Name}##MapInfo", ref open))
        {
            ImGui.TextColored(ColorFor(group[0].Category), group[0].Category.ToString());
            ImGui.Text($"{group.Count} on this map");
            ImGui.Separator();

            // Looked up once per entry: scanning the quest list every frame would be slow.
            if (infoBuiltFor != infoKey)
            {
                infoBuiltFor = infoKey;
                infoSections = EntryInfo.For(group, dataManager);
            }

            foreach (var section in infoSections)
            {
                ImGui.TextColored(Theme.AccentText, section.Title);
                foreach (var line in section.Lines)
                    ImGui.TextWrapped(line);
                ImGui.Spacing();
            }

            ImGui.Separator();

            // Positions are folded away: some monsters have well over a hundred.
            if (Chevrons.Tree($"Positions ({group.Count})"))
            {
                foreach (var entity in group)
                    ImGui.Text($"X {entity.World.X:F1}  Y {entity.World.Y:F1}  Z {entity.World.Z:F1}");
                ImGui.TreePop();
            }
        }
        ImGui.End();

        if (!open)
        {
            infoKey = null;
            infoBuiltFor = null;
        }
    }

    private static string CategoryLabel(EntityCategory category) => category switch
    {
        EntityCategory.Npc => "All NPCs",
        EntityCategory.Vendor => "Vendors",
        EntityCategory.Repair => "Repairs",
        EntityCategory.CardPlayer => "Card players",
        EntityCategory.Monster => "Monsters",
        EntityCategory.Fate => "FATEs",
        EntityCategory.AetherCurrent => "Crystals & Currents",
        EntityCategory.Mining => "Mining",
        EntityCategory.Botany => "Botany",
        EntityCategory.Fishing => "Fishing",
        EntityCategory.HuntMark => "Hunt Marks",
        _ => category.ToString(),
    };

    // The list's colour, used for its names and its markers on the map.
    private Vector4 ColorFor(EntityCategory category) =>
        config.ListColors.TryGetValue(category, out var picked) ? picked : DefaultColor(category);

    // An entry's own colour if one was picked, otherwise its list's.
    private Vector4 ColorFor(MapEntity entity)
    {
        if (config.EntryColors.TryGetValue(entity.GroupKey, out var picked))
            return picked;

        // Crystals are told apart from the currents they're listed with.
        if (entity.Crystal)
            return CrystalColor;

        // A colour given to the whole category beats the colours by ticking order.
        if (config.ListColors.TryGetValue(entity.Category, out var listed))
            return listed;

        // Gathering and fishing keep to their own shades, unless the list was given a colour.
        if (Shades(entity.Category) is { } shades)
        {
            if (!config.ColorByOrder || !slots.TryGetValue(entity.GroupKey, out var place))
                return ColorFor(entity.Category);

            return shades[place % shades.Length];
        }

        if (config.ColorByOrder && config.OrderColors.Length > 0 && slots.TryGetValue(entity.GroupKey, out var slot))
            return config.OrderColors[slot % config.OrderColors.Length];

        return ColorFor(entity.Category);
    }

    private static readonly Vector4 CrystalColor = new(0.35f, 0.86f, 1f, 1f);

    // Told apart by shade within their own family: browns and greys, greens and aquas, blues and silvers.
    private static readonly Vector4[] MiningShades =
    {
        new(0.72f, 0.5f, 0.3f, 1f), new(0.68f, 0.68f, 0.7f, 1f), new(0.88f, 0.7f, 0.45f, 1f), new(0.48f, 0.48f, 0.52f, 1f),
    };

    private static readonly Vector4[] BotanyShades =
    {
        new(0.4f, 0.82f, 0.35f, 1f), new(0.3f, 0.85f, 0.68f, 1f), new(0.66f, 0.85f, 0.35f, 1f), new(0.2f, 0.66f, 0.5f, 1f),
    };

    private static readonly Vector4[] FishingShades =
    {
        new(0.3f, 0.62f, 1f, 1f), new(0.75f, 0.8f, 0.86f, 1f), new(0.45f, 0.82f, 1f, 1f), new(0.45f, 0.58f, 0.75f, 1f),
    };

    private static Vector4[]? Shades(EntityCategory category) => category switch
    {
        EntityCategory.Mining => MiningShades,
        EntityCategory.Botany => BotanyShades,
        EntityCategory.Fishing => FishingShades,
        _ => null,
    };

    // Mining, botany and fishing each count on their own; everything else shares one count.
    private static string CountOf(string key)
    {
        var family = key.Split('|')[0];
        return family is "Mining" or "Botany" or "Fishing" ? family : string.Empty;
    }

    // Which place each ticked entry holds. It keeps it until unticked; the next one ticked takes the lowest free.
    private readonly Dictionary<string, int> slots = new();

    private void SyncSlots()
    {
        foreach (var key in slots.Keys.Where(k => !selectedGroups.Contains(k)).ToList())
            slots.Remove(key);

        // Ticked together (Select all, a saved set): in name order.
        // Aether currents all keep their list's colour.
        foreach (var key in selectedGroups.Where(k => !slots.ContainsKey(k) && !k.StartsWith("AetherCurrent|", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).ToList())
        {
            var slot = 0;
            while (slots.Any(s => s.Value == slot && CountOf(s.Key) == CountOf(key)))
                slot++;
            slots[key] = slot;
            log.Information("[Lists] {0} takes colour {1}.", key, slot + 1);
        }
    }

    private static Vector4 DefaultColor(EntityCategory category) => category switch
    {
        EntityCategory.Npc => new Vector4(0.4f, 0.8f, 1f, 1f),
        EntityCategory.Vendor => new Vector4(0.4f, 1f, 0.85f, 1f),
        EntityCategory.Repair => new Vector4(1f, 0.78f, 0.35f, 1f),
        EntityCategory.CardPlayer => new Vector4(1f, 0.55f, 0.85f, 1f),
        EntityCategory.Monster => new Vector4(1f, 0.35f, 0.35f, 1f),
        EntityCategory.Fate => new Vector4(1f, 0.85f, 0.2f, 1f),
        EntityCategory.AetherCurrent => new Vector4(0.7f, 0.5f, 1f, 1f),
        EntityCategory.Mining => MiningShades[0],
        EntityCategory.Botany => BotanyShades[0],
        EntityCategory.Fishing => FishingShades[0],
        EntityCategory.HuntMark => new Vector4(1f, 0.6f, 0.2f, 1f),
        _ => Vector4.One,
    };
}
