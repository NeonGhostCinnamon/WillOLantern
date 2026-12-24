using Dalamud.Interface;
using System.Diagnostics;
using Dalamud.Interface.ManagedFontAtlas;
using System.Numerics;
using Dalamud.Bindings.ImGui;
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
        debugLogger = new MapDebugLogger(log);
        overlay = new MapOverlay(gameGui, objectTable, clientState, dataManager, debugLogger);
    }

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

        if (!mapOpen)
            return;

        RefreshMapData();
        RefreshEntitiesIfDue();
        CaptureDebug();

        SyncSlots();
        overlay.Draw(SelectedPoints(), DeadPoints(), config.ShowZones, config.ShowRespawnRing,
            config.ShowRoute ? navigation.Route() : System.Array.Empty<Vector3>());
        DrawSidebar(mapPos, mapSize);
        DrawStatusPanel(mapPos, mapSize);
        DrawInfoWindow();
        DrawFishWindow();
        // Save colours once the mouse is let go, not on every step of a drag.
        if (colorsChanged && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            colorsChanged = false;
            saveConfig();
        }

        if (!Icons.PickingFor && Icons.DrawPicker(config, DrawStyle))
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
            groupedEntities.Clear();
            suggestedFor = null;
            foreach (var entity in entities)
            {
                if (entity.Unusual && !config.ShowAllMonsters)
                    continue;
                if (entity.Category == EntityCategory.Fate && config.ActiveFatesOnly && !entity.Active)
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

    private void DrawSidebar(Vector2 mapPos, Vector2 mapSize)
    {
        using var theme = Theme.Scope();
        // Its own header instead of a title bar, like the other Will-o windows. Minimizing keeps the marks on the map.
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse;
        var id = "Will-o-Lantern##MapSidebar";
        if (config.Dock == SidebarDock.Undocked)
        {
            // Its own window id, so ImGui remembers where you put it and how big you made it.
            id = "Will-o-Lantern##MapSidebarFree";
            ImGui.SetNextWindowPos(new Vector2(mapPos.X - SidebarWidth - 8f, mapPos.Y), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(new Vector2(SidebarWidth, Math.Max(mapSize.Y, 200f)), ImGuiCond.FirstUseEver);
        }
        else
        {
            var x = config.Dock == SidebarDock.Left ? mapPos.X - SidebarWidth - 8f : mapPos.X + mapSize.X + 8f;
            ImGui.SetNextWindowPos(new Vector2(x, mapPos.Y), ImGuiCond.Always);
            ImGui.SetNextWindowSize(new Vector2(SidebarWidth, Math.Max(mapSize.Y, 200f)), ImGuiCond.Always);
            flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
        }

        // "Reset default position" opens a minimized list, once.
        if (config.ExpandList)
        {
            config.ExpandList = false;
            config.ListMinimized = false;
            saveConfig();
        }

        // It also puts the undocked window back beside the map, the next time that window is shown.
        if (config.ResetListPosition && config.Dock == SidebarDock.Undocked)
        {
            config.ResetListPosition = false;
            saveConfig();
            ImGui.SetNextWindowPos(new Vector2(mapPos.X - SidebarWidth - 8f, mapPos.Y), ImGuiCond.Always);
            ImGui.SetNextWindowSize(new Vector2(SidebarWidth, Math.Max(mapSize.Y, 200f)), ImGuiCond.Always);
        }

        // Minimized, the window is just as tall as its header. The undocked size comes back afterwards.
        if (config.ListMinimized)
        {
            ImGui.SetNextWindowSize(new Vector2(restoreSize?.X ?? SidebarWidth, 0f), ImGuiCond.Always);
            flags |= ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoScrollbar;
        }
        else if (restoreOnce && restoreSize is { } size && config.Dock == SidebarDock.Undocked)
        {
            ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        }

        if (!config.ListMinimized)
            restoreOnce = false;

        var open = ImGui.Begin(id, flags);
        if (!open)
        {
            ImGui.End();
            return;
        }

        Seasons.Decorate();
        DrawTitle();
        if (config.ListMinimized)
        {
            ImGui.End();
            return;
        }

        // Search and the cogwheel stay put; the lists below scroll in their own area.
        var cog = ImGui.GetFrameHeight();
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - cog - ImGui.GetStyle().ItemSpacing.X);
        ImGui.InputTextWithHint("##search", "Search...", ref searchText, 128);
        // Enter fills in the first suggestion.
        if (ImGui.IsItemDeactivated() && ImGui.IsKeyPressed(ImGuiKey.Enter) && Suggestions().Count > 0)
            searchText = Suggestions()[0].Term;
        ImGui.SameLine();
        DrawCog(cog);
        DrawAdvice();

        if (ImGui.BeginChild("##listbody"))
            DrawListBody();
        ImGui.EndChild();

        ImGui.End();
    }

    // Opens and closes the settings; pink while they're open.
    private void DrawCog(float size)
    {
        if (Theme.IconCircle("##settingscog", FontAwesomeIcon.Cog, settings.Open ? Theme.AccentText : Theme.Text, size))
            settings.Open = !settings.Open;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Settings");
    }

    private void DrawListBody()
    {
        DrawSuggestions();

        if (!config.HasRightClicked)
            Theme.Wrapped("Tip: right-click an entry for more options", Theme.Muted);

        if (!config.ShowStatusPanel)
        {
            if (selectedGroups.Count > 0)
                DrawSelectedActions();
            DrawMovement();
        }


        ImGui.Separator();

        // The three share the row's width, so they fit however narrow the list is.
        string[] views = { "All", "Favourites", "Saved sets" };
        var spare = ImGui.GetContentRegionAvail().X - views.Sum(v => ImGui.CalcTextSize(v).X) - (ImGui.GetStyle().ItemSpacing.X * 2);
        var padding = Math.Max(4f, spare / views.Length);
        Vector2 SizeOf(int view) => new(ImGui.CalcTextSize(views[view]).X + padding, 0);

        if (Theme.Button(views[0], SizeOf(0), !showFavourites && !showSets))
            showFavourites = showSets = showShopping = false;
        ImGui.SameLine();
        if (Theme.Button(views[1], SizeOf(1), showFavourites))
            (showFavourites, showSets, showShopping) = (true, false, false);
        ImGui.SameLine();
        if (Theme.Button(views[2], SizeOf(2), showSets))
            (showFavourites, showSets, showShopping) = (false, true, false);

        if (Theme.Button("Shopping list", new Vector2(-1f, 0f), showShopping))
            showShopping = !showShopping;

        if (showShopping)
            DrawShopping();
        else if (showSets)
            DrawSavedSets();
        else if (showFavourites)
            DrawFavourites();
        else
            DrawSections();
    }

    /// <summary>
    /// A small panel on the map itself: what Lantern is doing, with its controls, and for each ticked entry how many
    /// spots are on the map and when a dead one is back.
    /// </summary>
    private void DrawStatusPanel(Vector2 mapPos, Vector2 mapSize)
    {
        var ticked = InOrder().Where(groupedEntities.ContainsKey).Select(k => groupedEntities[k]).ToList();
        if (!config.ShowStatusPanel)
            return;

        if (ticked.Count == 0 && navStatus.Length == 0 && farm.Name == null && !gather.Active && !fish.Active && !attune.Active && movingGroup == null && !farm.Session.Any)
            return;

        using var theme = Theme.Scope();
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var width = config.StatusWidth * scale;
        // The top right corner of the map picture, not of the game window around it.
        var (viewMin, viewMax) = overlay.ViewRect() ?? (mapPos, mapPos + mapSize);
        var inset = 4f * scale;
        var rightSide = config.StatusCorner is MapCorner.UpperRight or MapCorner.LowerRight;
        var bottom = config.StatusCorner is MapCorner.LowerLeft or MapCorner.LowerRight;
        // The pivot holds that corner of the panel in place however tall it grows.
        ImGui.SetNextWindowPos(new Vector2(rightSide ? viewMax.X - inset : viewMin.X + inset, bottom ? viewMax.Y - inset : viewMin.Y + inset) + new Vector2(config.StatusOffsetX, config.StatusOffsetY),
            ImGuiCond.Always, new Vector2(rightSide ? 1f : 0f, bottom ? 1f : 0f));
        ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0f), new Vector2(width, Math.Max(mapSize.Y - (100f * scale), 120f)));
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing;
        // Bare: a faint see-through card with no title or border.
        ImGui.PushStyleColor(ImGuiCol.WindowBg, PanelBack);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6f * scale);
        ImGui.PushStyleColor(ImGuiCol.Border, config.PanelEdge ?? Black);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, config.PanelEdgeWidth * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8f, 6f) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(1f, 1f));
        var open = ImGui.Begin("Will-o-Lantern status##MapStatus", flags);
        ImGui.PopStyleVar(4);
        ImGui.PopStyleColor(2);

        if (open)
        {
            Seasons.Decorate();
            Theme.Backing = PanelBack with { W = 1f };
            ImGui.PushStyleColor(ImGuiCol.Text, PanelText);
            DrawMovement();
            DrawTicked(ticked);
            if (ticked.Count > 0)
                DrawSelectedActions();
            if (config.StatusExpanded)
            {
                if (farm.Name != null)
                    DrawFarmGoal();
                DrawSession();
            }

            ImGui.PopStyleColor();
            Theme.Backing = null;
            DrawStatusMenu();
        }

        ImGui.End();
    }

    private Vector4 PanelBack => config.StatusBack
        ?? (Theme.UseDalamud ? Theme.Background with { W = 0.55f } : new Vector4(0.36f, 0.36f, 0.43f, 0.68f));

    private Vector4 PanelText => config.StatusText ?? Theme.Text;

    private Vector4 PanelMuted => PanelText with { W = PanelText.W * 0.72f };

    private Vector4 PanelAccent => config.StatusAccent ?? Theme.BrandPink;

    private bool panelColorsChanged;

    private static readonly Vector4 Black = new(0f, 0f, 0f, 1f);

    // "Border" at the end of a colour's row, opening its colour and thickness.
    private static bool BorderButton(string label, ref Vector4 color, ref float width)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.SameLine(135f * scale);
        if (Theme.SmallButton($"{(width > 0f ? "Border on" : "Border")}##edge{label}"))
            ImGui.OpenPopup($"##edgemenu{label}");
        if (!ImGui.BeginPopup($"##edgemenu{label}"))
            return false;

        var changed = false;
        var on = width > 0f;
        if (ImGui.Checkbox($"On##{label}", ref on))
        {
            width = on ? 1f : 0f;
            changed = true;
        }

        // Picking a colour switches the border on, or there would be nothing to see it on.
        if (ImGui.ColorEdit4($"Colour##{label}", ref color, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar))
        {
            if (width <= 0f)
                width = 1f;
            changed = true;
        }

        if (width > 0f)
        {
            ImGui.SetNextItemWidth(120f * scale);
            changed |= ImGui.SliderFloat($"Thickness##{label}", ref width, 0.5f, 3f, "%.1f");
        }

        ImGui.EndPopup();
        return changed;
    }

    // Fonts made at the sizes asked for, so letters stay sharp instead of being stretched.
    private readonly Dictionary<int, Dalamud.Interface.ManagedFontAtlas.IFontHandle> panelFonts = new();

    private Dalamud.Interface.ManagedFontAtlas.IFontHandle? PanelFont(int percent)
    {
        if (percent == 100)
            return null;

        if (panelFonts.TryGetValue(percent, out var made))
            return made;

        // Not built for every step of a drag.
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            return null;

        var builder = Plugin.PluginInterface.UiBuilder;
        var pixels = builder.DefaultFontSpec.SizePx * percent / 100f;
        return panelFonts[percent] = builder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddDalamudDefaultFont(pixels)));
    }

    public void Dispose()
    {
        // A job asked of WahTools couldn't be shown or stopped from here after a reload, so it ends now.
        if (handedStop == Handoff.WahCatch)
            Handoff.Stop(handedStop, commands, log);
        foreach (var font in panelFonts.Values)
            font.Dispose();
        panelFonts.Clear();
    }

    // The text right-clicked this frame, and the one whose options are open.
    private (string Key, string Label, Vector4 Color)? textClicked;
    private (string Key, string Label, Vector4 Color) editing;

    // A line of the panel's text. The key says which of its own settings it follows.
    private void PanelLine(string text, Vector4 color, string key, string label, bool timer = false, float? wrapAt = null)
    {
        var style = config.PanelStyles.GetValueOrDefault(key);
        color = style?.Color ?? color;
        // Only the words take the chosen size; buttons, boxes and the menu stay as they are.
        using var sized = PanelFont(config.StatusTextSize * (style?.Size ?? 100) / 100) is { Available: true } chosen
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
        if (width <= 0f)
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
        for (var x = -1; x <= 1; x++)
        {
            for (var y = -1; y <= 1; y++)
            {
                if (x != 0 || y != 0)
                    list.AddText(font, size, at + (new Vector2(x, y) * width), outline, text, wrap);
            }
        }

        list.AddText(font, size, at, ImGui.GetColorU32(color), text, wrap);
    }

    private bool cogClicked;

    // The options for the one line of text that was right-clicked.
    private void DrawTextMenu()
    {
        if (!ImGui.BeginPopup("##textmenu"))
            return;

        if (!config.PanelStyles.TryGetValue(editing.Key, out var style))
            style = new PanelTextStyle();
        ImGui.TextColored(Theme.Pink, editing.Label);

        var changed = false;
        var color = style.Color ?? editing.Color;
        if (ImGui.ColorEdit4("Colour##line", ref color, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar))
        {
            style.Color = color;
            changed = true;
        }

        var size = style.Size;
        ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (ImGui.SliderInt("Size##line", ref size, 70, 200, "%d%%"))
        {
            style.Size = Math.Clamp(size, 70, 200);
            changed = true;
        }

        // The same size as a plain number, for typing an exact one.
        var whole = Plugin.PluginInterface.UiBuilder.DefaultFontSpec.SizePx * config.StatusTextSize / 100f;
        var points = (int)Math.Round(whole * style.Size / 100f);
        ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        // Anything out of range is a number still being typed.
        if (ImGui.InputInt("Font size##line", ref points, 1) && points >= whole * 0.7f - 0.5f && points <= whole * 2f + 0.5f)
        {
            style.Size = Math.Clamp((int)Math.Round(points * 100f / whole), 70, 200);
            changed = true;
        }

        var shared = Math.Max(config.TextEdgeWidth, config.TimerEdgeWidth);
        var on = style.EdgeOn ?? (style.EdgeWidth > 0f || shared > 0f);
        if (ImGui.Checkbox("Border##lineon", ref on))
        {
            style.EdgeOn = on;
            if (on && style.EdgeWidth <= 0f)
                style.EdgeWidth = 1f;
            changed = true;
        }

        if (on)
        {
            var edge = style.Edge ?? config.TextEdge ?? Black;
            if (ImGui.ColorEdit4("Border colour##line", ref edge, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar))
            {
                style.Edge = edge;
                style.EdgeOn = true;
                if (style.EdgeWidth <= 0f)
                    style.EdgeWidth = 1f;
                changed = true;
            }

            var width = style.EdgeWidth > 0f ? style.EdgeWidth : Math.Max(shared, 1f);
            ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
            if (ImGui.SliderFloat("Thickness##line", ref width, 0.5f, 3f, "%.1f"))
            {
                style.EdgeWidth = width;
                style.EdgeOn = true;
                changed = true;
            }
        }

        if (changed)
        {
            config.PanelStyles[editing.Key] = style;
            panelColorsChanged = true;
        }

        if (ImGui.MenuItem("Reset this text"))
        {
            config.PanelStyles.Remove(editing.Key);
            saveConfig();
        }

        ImGui.EndPopup();
    }

    // Right-click anywhere on the panel.
    private void DrawStatusMenu()
    {
        // Save once the mouse is let go, not on every step of a drag.
        if (panelColorsChanged && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            panelColorsChanged = false;
            saveConfig();
        }

        if (textClicked is { } clicked)
        {
            textClicked = null;
            editing = clicked;
            ImGui.OpenPopup("##textmenu");
        }
        else if (cogClicked || (ImGui.IsWindowHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right)))
        {
            cogClicked = false;
            ImGui.OpenPopup("##statusmenu");
        }

        DrawTextMenu();
        if (!ImGui.BeginPopup("##statusmenu"))
            return;

        ImGui.TextColored(Theme.Pink, "Position");
        // In the same order as MapCorner.
        var chosen = (int)config.StatusCorner;
        ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (ImGui.Combo("##corner", ref chosen, "Upper left\0Upper right\0Lower right\0Lower left\0"))
        {
            config.StatusCorner = (MapCorner)chosen;
            saveConfig();
            log.Information("[Lists] Map panel moved to {0}.", config.StatusCorner);
        }

        // Fine adjustment from that corner, in screen pixels. Ctrl makes the buttons step by 10.
        var across = config.StatusOffsetX;
        ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (ImGui.InputInt("Right (px)##nudge", ref across, 1, 10))
        {
            config.StatusOffsetX = Math.Clamp(across, -4000, 4000);
            panelColorsChanged = true;
        }

        var down = config.StatusOffsetY;
        ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (ImGui.InputInt("Down (px)##nudge", ref down, 1, 10))
        {
            config.StatusOffsetY = Math.Clamp(down, -4000, 4000);
            panelColorsChanged = true;
        }

        if ((config.StatusOffsetX != 0 || config.StatusOffsetY != 0) && ImGui.MenuItem("Back to the corner"))
        {
            config.StatusOffsetX = config.StatusOffsetY = 0;
            saveConfig();
        }

        ImGui.Separator();
        ImGui.TextColored(Theme.Pink, "Size");
        var wide = config.StatusWidth;
        ImGui.SetNextItemWidth(90f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (ImGui.SliderInt("Width##size", ref wide, 140, 500))
        {
            config.StatusWidth = Math.Clamp(wide, 140, 500);
            panelColorsChanged = true;
        }

        var letters = config.StatusTextSize;
        ImGui.SetNextItemWidth(90f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (ImGui.SliderInt("##alltext", ref letters, 70, 200, "%d%%"))
        {
            config.StatusTextSize = Math.Clamp(letters, 70, 200);
            panelColorsChanged = true;
        }

        // The same size in pixels, for typing an exact one.
        var normal = Plugin.PluginInterface.UiBuilder.DefaultFontSpec.SizePx;
        var pixels = (int)Math.Round(normal * config.StatusTextSize / 100f);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(95f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        // Anything out of range is a number still being typed.
        if (ImGui.InputInt("All text (px)##panelpx", ref pixels, 1) && pixels >= normal * 0.7f - 0.5f && pixels <= normal * 2f + 0.5f)
        {
            config.StatusTextSize = Math.Clamp((int)Math.Round(pixels * 100f / normal), 70, 200);
            panelColorsChanged = true;
        }

        ImGui.Separator();
        ImGui.TextColored(Theme.Pink, "Colours");
        const ImGuiColorEditFlags Flags = ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar;
        var back = PanelBack;
        if (ImGui.ColorEdit4("Background", ref back, Flags))
        {
            config.StatusBack = back;
            panelColorsChanged = true;
        }

        var backEdge = config.PanelEdge ?? Black;
        var backWidth = config.PanelEdgeWidth;
        if (BorderButton("Background", ref backEdge, ref backWidth))
        {
            config.PanelEdge = backEdge;
            config.PanelEdgeWidth = backWidth;
            panelColorsChanged = true;
        }

        var text = PanelText;
        if (ImGui.ColorEdit4("All text", ref text, Flags))
        {
            config.StatusText = text;
            panelColorsChanged = true;
        }

        var textEdge = config.TextEdge ?? Black;
        var textWidth = config.TextEdgeWidth;
        if (BorderButton("Text", ref textEdge, ref textWidth))
        {
            config.TextEdge = textEdge;
            config.TextEdgeWidth = textWidth;
            // "All text" means all of it: borders set on single texts give way.
            foreach (var style in config.PanelStyles.Values)
            {
                style.EdgeOn = null;
                style.Edge = null;
                style.EdgeWidth = 0f;
            }
            panelColorsChanged = true;
        }

        var accent = PanelAccent;
        if (ImGui.ColorEdit4("Timer", ref accent, Flags))
        {
            config.StatusAccent = accent;
            panelColorsChanged = true;
        }

        var accentEdge = config.TimerEdge ?? Black;
        var accentWidth = config.TimerEdgeWidth;
        if (BorderButton("Timer", ref accentEdge, ref accentWidth))
        {
            config.TimerEdge = accentEdge;
            config.TimerEdgeWidth = accentWidth;
            panelColorsChanged = true;
        }

        if (ImGui.MenuItem("Reset colours"))
        {
            config.StatusBack = config.StatusText = config.StatusAccent = null;
            config.PanelEdge = config.TextEdge = config.TimerEdge = null;
            config.PanelStyles.Clear();
            config.PanelEdgeWidth = config.TextEdgeWidth = config.TimerEdgeWidth = 0f;
            saveConfig();
        }

        ImGui.Separator();
        if (ImGui.MenuItem("All settings..."))
            settings.Open = true;
        ImGui.EndPopup();
    }

    private void DrawOrderArrows(string key)
    {
        var at = tickOrder.IndexOf(key);
        var size = ImGui.GetTextLineHeight();
        if (Theme.IconCircle($"##first{key}", FontAwesomeIcon.ArrowUp, at > 0 ? PanelText : PanelMuted, size, false) && at > 0)
            Swap(at, at - 1);
        ImGui.SameLine(0, 2f);
        if (Theme.IconCircle($"##later{key}", FontAwesomeIcon.ArrowDown, at < tickOrder.Count - 1 ? PanelText : PanelMuted, size, false)
            && at >= 0 && at < tickOrder.Count - 1)
            Swap(at, at + 1);
        ImGui.SameLine();

        void Swap(int from, int to)
        {
            (tickOrder[from], tickOrder[to]) = (tickOrder[to], tickOrder[from]);
            log.Information("[Lists] Order is now {0}.", string.Join(", ", tickOrder));
        }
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

    // One row per ticked entry: its name, how many are on the map, and when a dead one is back.
    private void DrawTicked(List<List<MapEntity>> ticked)
    {
        if (ticked.Count == 0)
            return;

        const int Most = 8;
        foreach (var group in ticked.Take(Most))
        {
            var key = group[0].GroupKey;
            // With several ticked, arrows set which goes first.
            if (ticked.Count > 1)
                DrawOrderArrows(key);

            PanelLine(group[0].Name, NameStyleOf(key, ColorFor(group[0])).Color, $"name|{key}", NameKind(group[0].Category));

            ImGui.SameLine();
            PanelLine($"{group.Count(e => e.HasPosition) - seen.DeadSpots(group).Count}", PanelMuted, "counts", "Counts");
            // Every dead one's wait, soonest first, under the name.
            if (config.ShowRespawnRing && seen.Waits(group) is { Count: > 0 } waits)
            {
                const int PerLine = 4;
                for (var i = 0; i < waits.Count; i += PerLine)
                {
                    PanelLine($"  {(i == 0 ? "back in " : string.Empty)}{string.Join("  ", waits.Skip(i).Take(PerLine).Select(w => $"{(int)w.TotalMinutes}:{w.Seconds:00}"))}",
                        PanelAccent, "timers", "Respawn timers", true);
                }
            }

            // The fish or items ticked at this spot.
            if (!wants.TryGetValue(key, out var want))
                continue;

            var chosen = ItemsAt(group).Where(want.Items.Contains).ToList();
            var fishing = group[0].Category == EntityCategory.Fishing;
            foreach (var item in chosen)
            {
                ImGui.AlignTextToFramePadding();
                PanelLine($"  {ItemName(item)}", PanelMuted, "items", "Item names");
                if (!fish.Active && !gather.Active)
                {
                    ImGui.SameLine();
                    var box = ImGui.GetFontSize() * 2.6f;
                    // To the right edge, or straight after a name too long for that.
                    ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), ImGui.GetWindowContentRegionMax().X - box));
                    DrawAmount(item, want.Amount, box);
                }

                if (fishing)
                    DrawFishTip(item);
            }

            if (chosen.Count > 0 && !fish.Active && !gather.Active)
                DrawGoControls(group, key, ItemsAt(group));
        }

        if (ticked.Count > Most)
            PanelLine($"+{ticked.Count - Most}", PanelMuted, "counts", "Counts");
    }

    private FishTimes? fishTimes;

    // Hovering a fish in the list: its size by the tug, its bait, and its timer with whether it can be caught now.
    private void DrawFishTooltip(uint item)
    {
        ImGui.BeginTooltip();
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

            if (ImGui.BeginPopupContextItem($"##setmenu{name}"))
            {
                if (ImGui.MenuItem("Replace with what's ticked") && selectedGroups.Count > 0)
                    SaveSet(name);
                if (ImGui.MenuItem("Copy share code"))
                    ImGui.SetClipboardText(ShareCodes.Make("set", new ShareCodes.SavedSet(name, keys.ToArray())));
                if (ImGui.MenuItem("Delete"))
                {
                    config.SavedSets.Remove(name);
                    saveConfig();
                    log.Information("[Sets] Deleted '{0}'.", name);
                }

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
        if (!farm.Session.Any || !ImGui.TreeNode("This session"))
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

    private bool showFavourites, showSets;

    // The undocked window's size before it was minimized.
    private Vector2? restoreSize;
    private bool restoreOnce;

    // "Will-o-Lantern" in the heading font, with the pink "o".
    private void DrawName()
    {
        using var font = settings.SidebarFont.Available ? settings.SidebarFont.Push() : null;
        if (settings.Icon.TryGetWrap(out var icon, out _))
        {
            ImGui.Image(icon.Handle, new Vector2(ImGui.GetTextLineHeight()));
            ImGui.SameLine(0, 4f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        }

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
        ImGui.SetCursorPos(new Vector2(right - (button * 2) - (4f * scale), top.Y));
        if (Theme.ThemeButton("##sidetheme", config, button))
        {
            log.Information("[Settings] Theme {0}, season {1}, seasonal {2}.", config.Theme, config.Season,
                config.SeasonDecorations ? "on" : "off");
            saveConfig();
        }

        ImGui.SetCursorPos(new Vector2(right - button, top.Y));
        var minimized = config.ListMinimized;
        if (Theme.IconCircle("##min", minimized ? FontAwesomeIcon.Plus : FontAwesomeIcon.Minus, Theme.Text, button))
        {
            if (!minimized)
                restoreSize = ImGui.GetWindowSize();
            else
                restoreOnce = true;
            config.ListMinimized = !minimized;
            saveConfig();
            log.Information("[Lists] Sidebar {0}.", config.ListMinimized ? "minimized" : "expanded");
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(minimized ? "Expand" : "Minimize");

        ImGui.SetCursorPos(new Vector2(after.X, Math.Max(after.Y, top.Y + button)));
        if (!config.ListMinimized)
            Theme.AccentBar();
    }

    private static readonly string[] DefaultOrder = { "npc", "monster", "hunt", "fate", "aether", "gathering" };

    // The saved order, with anything it doesn't mention added at the end.
    private List<string> SectionOrder() =>
        config.ListOrder.Where(DefaultOrder.Contains).Concat(DefaultOrder).Distinct().ToList();

    // The list being dragged by its header button, and where each list header was drawn this frame.
    private string? draggedSection;
    private readonly Dictionary<string, (float Top, float Bottom)> headerSpans = new();

    private void DrawSections()
    {
        headerSpans.Clear();
        if (SectionOrder().All(config.HiddenLists.Contains))
            Theme.Wrapped("Every list is hidden. Turn them back on in Settings.", Theme.Muted);

        foreach (var section in SectionOrder().Where(s => !config.HiddenLists.Contains(s)))
        {
            switch (section)
            {
                case "npc":
                    var npcCount = groupedEntities.Values.Count(g => g[0].Category == EntityCategory.Npc);
                    if (Header($"NPCs ({npcCount})###NpcGroup", section, EntityCategory.Npc, EntityCategory.Vendor, EntityCategory.CardPlayer))
                    {
                        ImGui.Indent();
                        DrawCategory(EntityCategory.Npc);
                        DrawCategory(EntityCategory.Vendor);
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

                case "aether":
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
            }
        }

        DragSection();
    }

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

        if (Theme.Button("Farm all favourites", on: queueRunning))
            StartQueue();
        if (queueRunning)
            Theme.Wrapped($"{queue.Count} waiting after this one.", Theme.Muted);

        if (groups.Count > 0)
            ImGui.TextColored(Theme.Pink, "In this zone");

        EntityCategory? heading = null;
        foreach (var group in groups)
        {
            if (heading != group[0].Category)
            {
                heading = group[0].Category;
                ImGui.TextColored(Theme.Muted, CategoryLabel(group[0].Category));
            }

            DrawEntry(group);
        }

        DrawElsewhere();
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

    // Favourites that aren't in this zone. They can't be marked from here, only removed.
    private void DrawElsewhere()
    {
        var away = config.Favourites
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

        if (away.Count == 0)
            return;

        ImGui.Spacing();
        ImGui.TextColored(Theme.Pink, "Other zones");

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
                ImGui.SetTooltip("Right-click to teleport there");
            if (ImGui.BeginPopupContextItem($"##awayctx{favourite.Key}"))
            {
                if (config.FavouriteZones.TryGetValue(favourite.Key, out var known))
                {
                    var monster = favourite.Key.StartsWith($"{EntityCategory.Monster}|", StringComparison.Ordinal);
                    var node = favourite.Key.StartsWith($"{EntityCategory.Mining}|", StringComparison.Ordinal)
                        || favourite.Key.StartsWith($"{EntityCategory.Botany}|", StringComparison.Ordinal);
                    var hunt = favourite.Key.StartsWith($"{EntityCategory.HuntMark}|", StringComparison.Ordinal);
                    foreach (var zone in known.ToList())
                    {
                        if (ImGui.MenuItem($"Move to ({ZoneName(zone)})"))
                            TravelTo(favourite.Key, zone, TripAction.Move);
                        if ((monster || hunt) && ImGui.MenuItem($"Farm ({ZoneName(zone)})"))
                            TravelTo(favourite.Key, zone, TripAction.Farm);
                        if (node && ImGui.MenuItem($"Gather ({ZoneName(zone)})"))
                            TravelTo(favourite.Key, zone, TripAction.Gather);
                    }
                }

                if (ImGui.MenuItem("Remove favourite"))
                {
                    config.Favourites.Remove(favourite.Key);
                    config.FavouriteZones.Remove(favourite.Key);
                    saveConfig();
                }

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
        QueueTick();
        attune.Tick();
        if (attune.TakeFinished() is { } attuned)
            navStatus = attuned;
        WatchHandoff();
        WatchSwitch();
        WatchStuck();
        if (fish.TakeFinished() is { } caught)
            navStatus = caught;
        if (gather.TakeFinished() is { } gathered)
        {
            navStatus = gathered;
            log.Information("[Gather] {0}", gathered);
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
        var order = SectionOrder();
        foreach (var (other, span) in headerSpans)
        {
            if (other == moving || mouse < span.Top || mouse > span.Bottom)
                continue;

            // Only move the way the mouse is going, so two headers don't swap back and forth.
            var by = order.IndexOf(other) - order.IndexOf(moving);
            if (by * direction > 0)
                MoveSection(moving, by);
            return;
        }
    }

    private void MoveSection(string section, int by)
    {
        var order = SectionOrder();
        var from = order.IndexOf(section);
        var to = Math.Clamp(from + by, 0, order.Count - 1);
        order.RemoveAt(from);
        order.Insert(to, section);
        config.ListOrder = order;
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
            ImGui.SetNextItemWidth(260f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
            changed = ImGui.ColorPicker4($"##pick{id}", ref color, ImGuiColorEditFlags.NoOptions | ImGuiColorEditFlags.NoLabel);
            extra?.Invoke();
            if (Theme.Button("Reset to default"))
            {
                reset = true;
                changed = false;
                ImGui.CloseCurrentPopup();
            }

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
        DrawPreview(key, color);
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
            var name = NameStyleOf(key, color).Color;
            if (ImGui.ColorEdit4("Colour", ref name, ImGuiColorEditFlags.NoInputs))
            {
                foreach (var other in targets)
                    config.EntryNameColors[other] = name;
                colorsChanged = true;
            }

            ImGui.SameLine();
            BorderControls(key, targets, NameBorderOf, config.EntryNameBorders);
            SizeSlider(key, targets, forName: true);
            ImGui.PopID();
            return false;
        }

        ImGui.PushID("icon");
        if (ImGui.ColorEdit4("Colour", ref color, ImGuiColorEditFlags.NoInputs))
        {
            foreach (var other in targets)
            {
                // A name still following the icon keeps the colour it has now.
                config.EntryNameColors.TryAdd(other, NameStyleOf(other, config.EntryColors.GetValueOrDefault(other, color)).Color);
                config.EntryColors[other] = color;
            }

            colorsChanged = true;
        }

        ImGui.SameLine();
        // Likewise for the outline, so changing the icon's leaves the name's alone.
        var shared = BorderOf(key);
        if (BorderControls(key, targets, BorderOf, config.EntryBorders))
        {
            foreach (var other in targets)
                config.EntryNameBorders.TryAdd(other, shared);
        }

        SizeSlider(key, targets, forName: false);
        ImGui.PopID();
        return true;
    }

    private MarkBorder NameBorderOf(string key) => config.EntryNameBorders.GetValueOrDefault(key) ?? BorderOf(key);

    private MapOverlay.NameStyle NameStyleOf(string key, Vector4 iconColor)
    {
        var border = NameBorderOf(key);
        return new(config.EntryNameColors.GetValueOrDefault(key, iconColor), border.Color, border.Width);
    }

    // The mark as the map draws it.
    private void DrawPreview(string key, Vector4 color)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var area = new Vector2(ImGui.GetContentRegionAvail().X, 44f * scale);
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
        : groupedEntities.TryGetValue(key, out var group) ? Icons.Default(group[0].Category, group[0].Rank)
        : string.Empty;

    private Vector2 SizeOf(string key) => config.EntrySizes.GetValueOrDefault(key,
        key.StartsWith("AetherCurrent|", StringComparison.Ordinal) ? new Vector2(2f, 1f) : Vector2.One);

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
            if (Attuned(group[0].DataId))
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
    private static bool SliderAndBox(string label, ref float value, float min, float max)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.SetNextItemWidth(150f * scale);
        var changed = ImGui.SliderFloat($"##bar{label}", ref value, min, max, "");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(52f * scale);
        changed |= ImGui.InputFloat($"{label}##box", ref value, 0f, 0f, "%.1f");
        if (changed)
            value = Math.Clamp(value, min, max);
        return changed;
    }

    // How big the name or the icon is on the map. Only that one is copied to the other targets.
    private void SizeSlider(string key, List<string> targets, bool forName)
    {
        var size = SizeOf(key);
        var value = forName ? size.Y : size.X;
        if (!SliderAndBox("Size", ref value, 0.5f, 3f))
            return;

        foreach (var other in targets)
        {
            var old = SizeOf(other);
            config.EntrySizes[other] = forName ? new Vector2(old.X, value) : new Vector2(value, old.Y);
        }

        colorsChanged = true;
    }

    private MarkBorder BorderOf(string key) => config.EntryBorders.GetValueOrDefault(key) ?? new MarkBorder();

    // The line around the name or the icon. True when it was changed.
    private bool BorderControls(string key, List<string> targets, System.Func<string, MarkBorder> current, Dictionary<string, MarkBorder> saved)
    {
        var border = current(key);
        var width = border.Width;
        var color = border.Color;
        var recolor = ImGui.ColorEdit4("Outline colour", ref color, ImGuiColorEditFlags.NoInputs);
        var thickness = SliderAndBox("Outline", ref width, 0f, 4f);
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

        if (monsters.Count > 0)
        {
            if (Theme.Button("Farm"))
                StartFarm(monsters);
            ImGui.SameLine();
        }

        // A spot with items ticked has its own Gather button above, so there is only ever the one.
        var itemsTicked = nodes.Any(n => wants.TryGetValue(n.GroupKey, out var want) && want.Items.Count > 0);
        if (nodes.Count > 0 && !itemsTicked)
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
                ImGui.SetTooltip("Order by shortest travel: nearest next");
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
        var message = target.Stop == Handoff.WahCatch
            ? Handoff.Catch(target, job.Fish, ItemName, log)
            : Handoff.Send(target, job.Command, job.Placeholder, job.Value, commands, log);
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
        if (target.Acts)
            awaiting = (target, from, busy, DateTime.UtcNow.AddSeconds(StartSeconds));
        else
            choices.Clear();
        return true;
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
            Theme.Wrapped($"Better to let other plugins {adviceFor}, go to hand-off to pick", Theme.Pink with { W = (float)Math.Min(left / FadeSeconds, 1) });
    }

    private void StartGather(List<MapEntity> nodes, List<uint>? items = null, int count = 0, bool own = false)
    {
        var wanted = items is { Count: > 0 } ? items : nodes.Count > 0 ? ItemsAt(nodes) : new List<uint>();
        if (!own && nodes.Count > 0 && HandOver(Handoff.Gathering, config.GatherOrder, config.GatherCommand, "{item}",
                wanted.Count > 0 ? ItemName(wanted[0]) : string.Empty, () => StartGather(nodes, items, count, true)))
            return;

        if (!own)
            SuggestHandoff(config.GatherOrder, "gather");

        farm.Stop();
        gather.Stop();
        fish.Stop();
        attune.Stop();
        movingGroup = null;
        navStatus = string.Empty;
        navigation.Stop();
        gather.Start(nodes, items, item => itemAmounts.GetValueOrDefault(item, count));
    }

    private void StartFish(MapEntity spot, List<uint> items, int count, bool own = false)
    {
        if (!own && HandOver(Handoff.Fishing, config.FishOrder, config.FishCommand, "{item}",
                items.Count > 0 ? ItemName(items[0]) : string.Empty, () => StartFish(spot, items, count, true),
                items.Select(i => (i, itemAmounts.GetValueOrDefault(i, count))).ToList()))
            return;

        if (!own)
            SuggestHandoff(config.FishOrder, "fish");

        StopAll();
        navStatus = string.Empty;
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
            else if (dataManager.GetExcelSheet<Lumina.Excel.Sheets.GatheringPointBase>().GetRowOrDefault(id) is { } node)
            {
                var gathering = dataManager.GetExcelSheet<Lumina.Excel.Sheets.GatheringItem>();
                found.AddRange(node.Item.Select(i => gathering.GetRowOrDefault(i.RowId)?.Item.RowId ?? 0));
            }
        }

        return nodeItems[cacheKey] = found.Where(i => i > 0).Distinct().ToList();
    }

    private Dictionary<uint, string>? itemLevels;

    // "Lv 25 " before an item, with its stars; empty when the game gives it no gathering level.
    private string LevelTag(uint item)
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
            var changed = ImGui.Checkbox($"{LevelTag(item)}{ItemName(item)}##{key}{item}", ref ticked);
            if (group[0].Category == EntityCategory.Fishing)
            {
                if (ImGui.IsItemHovered())
                    DrawFishTooltip(item);
                DrawFishContext(group, key, item);
            }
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
        if (!Theme.SmallButton($"{(fishing ? "Fish" : "Gather")}##go{key}"))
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
        if (!ImGui.MenuItem(label))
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
        if (category is EntityCategory.Monster or EntityCategory.HuntMark)
        {
            var monsters = Ticked(EntityCategory.Monster, EntityCategory.HuntMark);
            if (monsters.Count > 0 && ImGui.MenuItem("Farm selected"))
                StartFarm(monsters);
        }
        else if (category is EntityCategory.Mining or EntityCategory.Botany)
        {
            var nodes = Ticked(EntityCategory.Mining, EntityCategory.Botany);
            if (nodes.Count > 0 && ImGui.MenuItem("Gather selected"))
                StartGather(nodes);
        }
    }

    private void MoveTo(List<MapEntity> group)
    {
        farm.Stop();
        gather.Stop();
        fish.Stop();
        attune.Stop();
        navStatus = navigation.MoveTo(group);
        movingGroup = navigation.Busy ? group : null;
        movePaused = false;
    }

    // Favourites still to farm, one after another.
    private readonly Queue<(string Key, uint Zone)> queue = new();
    private bool queueRunning;

    private void StartQueue()
    {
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

    private void StartFarm(List<MapEntity> group, bool fromQueue = false, bool own = false)
    {
        // The favourites queue needs to know when each one is done, so it stays with Lantern.
        if (!fromQueue && !own && group.Count > 0 && HandOver(Handoff.Hunting, config.HuntOrder, config.HuntCommand, "{monster}",
                group[0].Name, () => StartFarm(group, false, true)))
            return;

        if (!fromQueue)
        {
            queue.Clear();
            queueRunning = false;
        }

        gather.Stop();
        fish.Stop();
        attune.Stop();
        movingGroup = null;
        movePaused = false;
        var message = farm.Start(group);
        if (!queueRunning && farm.Name != null)
            GoalFromShopping();
        if (queueRunning && farm.Name != null)
            farm.Goal = config.FavouriteKills;
        // The farm line below already says what is being farmed; only keep a failure message.
        navStatus = farm.Name == null ? message : string.Empty;
    }

    public void StopAll()
    {
        travel = null;
        farm.Stop();
        gather.Stop();
        fish.Stop();
        attune.Stop();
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
        var paused = farming ? farm.Paused : gathering ? gather.Paused : angling ? fish.Paused
            : attuning ? attune.Paused : movePaused;
        var count = farm.Goal > 0 ? $"{farm.Progress}/{farm.Goal}" : $"{farm.Progress}";
        var text = farming ? $"{(paused ? "Paused" : farm.Resting ? "Resting" : "Farming")} {farm.Name}  {count}"
            : gathering ? gather.Wanted == 0 ? $"{(paused ? "Paused" : "Gathering")} nodes"
                : $"{(paused ? "Paused" : "Gathering")} {ItemName(gather.Wanted)}  {gather.Got}/{gather.Amount}"
            : angling ? $"{(paused ? "Paused" : "Fishing")} {ItemName(fish.Wanted)}  {fish.Got}/{fish.Amount}"
            : attuning ? attune.Status
            : navStatus;
        var problem = farming ? farm.Problem : gathering ? gather.Problem : angling ? fish.Problem
            : Handing ? stuckReason : string.Empty;

        // Text on the left; the buttons that apply on the right of the same line.
        var handed = !(farming || gathering || angling || attuning || movingGroup != null) && Handing;
        var active = farming || gathering || angling || attuning || movingGroup != null || handed;
        var expandable = farming || farm.Session.Any;
        var size = ImGui.GetTextLineHeight() + (4f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        var gap = ImGui.GetStyle().ItemSpacing.X;
        // The cogwheel is always there.
        var buttons = 1 + (active ? handed ? 1 : 2 : 0) + (expandable ? 1 : 0);
        var top = ImGui.GetCursorPos();
        var buttonsAt = ImGui.GetWindowContentRegionMax().X - (buttons * size) - (Math.Max(buttons - 1, 0) * gap);
        var wrapAt = buttons > 0 ? buttonsAt - gap : 0f;
        PanelLine(text.Length > 0 ? text : "Selected", PanelText, "status", "Status line", false, wrapAt);
        if (problem.Length > 0)
            PanelLine(problem, PanelText, "problem", "Warnings", false, wrapAt);
        var after = ImGui.GetCursorPos();
        ImGui.SetCursorPos(new Vector2(buttonsAt, top.Y));
        if (Theme.IconCircle("##panelcog", FontAwesomeIcon.Cog, PanelText, size, false))
            cogClicked = true;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Background, size and more");
        if (expandable || active)
            ImGui.SameLine();

        if (expandable)
        {
            var expanded = config.StatusExpanded;
            if (Theme.IconCircle("##more", expanded ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown, PanelText, size, false))
            {
                config.StatusExpanded = !expanded;
                saveConfig();
                log.Information("[Lists] Map panel {0}.", config.StatusExpanded ? "expanded" : "folded");
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(expanded ? "Less" : "More");
            if (active)
                ImGui.SameLine();
        }

        if (active)
            {
            if (!handed)
                DrawStopPause(farming, gathering, paused, size);
            else
            {
                if (Theme.IconCircle("##stophanded", FontAwesomeIcon.Stop, PanelText, size, false))
                    StopAll();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Stop");
            }
        }

        ImGui.SetCursorPos(new Vector2(after.X, Math.Max(after.Y, top.Y + size + ImGui.GetStyle().ItemSpacing.Y)));
    }

    private void DrawStopPause(bool farming, bool gathering, bool paused, float size)
    {
        if (Theme.IconCircle("##pause", paused ? FontAwesomeIcon.Play : FontAwesomeIcon.Pause, PanelText, size, false))
        {
            if (farming)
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
                MoveTo(movingGroup!);
            }
            else
            {
                movePaused = true;
                navStatus = "Paused.";
                navigation.Stop();
            }
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(paused ? "Resume" : "Pause");

        ImGui.SameLine();
        if (Theme.IconCircle("##stop", FontAwesomeIcon.Stop, PanelText, size, false))
            StopAll();

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Stop");
    }

    // The number being typed, applied only once finished, so typing "15" doesn't stop at 1.
    private int goalTyped;

    /// <summary>What Farm counts towards, and where it stops.</summary>
    private void DrawFarmGoal()
    {
        var items = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        string ItemName(uint id) => items.GetRowOrDefault(id)?.Name.ExtractText() is { Length: > 0 } name ? name : $"Item {id}";

        ImGui.SetNextItemWidth(-1f);
        if (ImGui.BeginCombo("##goalitem", farm.GoalItem == 0 ? "Count kills" : $"Count {ItemName(farm.GoalItem)}"))
        {
            foreach (var id in farm.NameIds.SelectMany(MonsterDrops.Of).Distinct().Prepend(0u))
            {
                if (ImGui.Selectable(id == 0 ? "Count kills" : $"Count {ItemName(id)}##{id}", farm.GoalItem == id))
                {
                    // A new thing to count starts with no limit.
                    farm.GoalItem = id;
                    farm.Goal = 0;
                }
            }

            ImGui.EndCombo();
        }

        if (!ImGui.IsAnyItemActive())
            goalTyped = farm.Goal;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 6f);
        ImGui.InputInt("Stop at##goal", ref goalTyped, 0);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            farm.Goal = Math.Max(goalTyped, 0);
            log.Information("[Farm] Stop at {0} (item {1}; 0 counts kills).", farm.Goal, farm.GoalItem);
        }

        var so = farm.GoalItem == 0 ? $"Kills: {farm.Progress}" : $"In your bags: {farm.Progress}";
        PanelLine(farm.Goal > 0 ? $"{so} of {farm.Goal}" : $"{so} (no limit)", PanelMuted, "goal", "Farm goal", false, 0f);
    }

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
        var first = ImGui.GetWindowDrawList().VtxBuffer.Size;
        // A framed header's box starts left of the cursor, but its chevron is placed from the cursor.
        var start = ImGui.GetCursorScreenPos();
        // Labels carry a count, so they need "###": the id is then only what follows, and a list
        // stays open or closed when the count changes (a new zone, a search).
        // Top-level lists have a reorder button on top of the header, so the header must let it take clicks.
        var headerFlags = ImGuiTreeNodeFlags.DefaultOpen;
        // While searching the lists have their own ids, so they open to show results and your folding comes back after.
        if (searchText.Length > 0)
            label += "-search";
        if (section != null)
            headerFlags |= ImGuiTreeNodeFlags.AllowItemOverlap;
        // Say how many are ticked inside, so a closed list shows it. It goes before "###", so the id stays put.
        var ticked = selectedGroups.Count(k => groupedEntities.TryGetValue(k, out var inside) && categories.Contains(inside[0].Category));
        if (ticked > 0)
            label = label.Insert(label.IndexOf("###", StringComparison.Ordinal), $" [{ticked}]");
        // Pink titles, like the cards in the other Will-o windows.
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.AccentText);
        var open = ImGui.CollapsingHeader(label, headerFlags);
        ImGui.PopStyleColor();
        if (ImGui.IsItemToggledOpen())
            log.Information("[Lists] {0} {1} in zone {2}.", label[(label.IndexOf("###", StringComparison.Ordinal) + 3)..], open ? "opened" : "closed", clientState.TerritoryType);
        if (section != null)
            ImGui.SetItemAllowOverlap();
        var headerMin = ImGui.GetItemRectMin();
        var headerMax = ImGui.GetItemRectMax();
        if (TickedColor(categories) is { } color)
            TintChevron(first, start, ImGui.GetItemRectSize().Y, color);

        // Right-click: tick or untick everything in the list; top-level lists can also be moved or hidden.
        if (ImGui.BeginPopupContextItem($"##menu{label[(label.IndexOf("###", StringComparison.Ordinal) + 3)..]}"))
        {
            // What the list shows: a search narrows it, so only the matches are ticked or unticked.
            var shown = groupedEntities.Values
                .Where(g => categories.Contains(g[0].Category))
                .Where(g => searchText.Length == 0 || Matches(g, searchText))
                .Where(g => filters.GetValueOrDefault(g[0].Category, string.Empty) is var own && (own.Length == 0 || Matches(g, own)))
                .Where(g => !g[0].Doubtful)
                .Select(g => g[0].GroupKey)
                .ToList();
            if (ImGui.MenuItem("Select all"))
            {
                selectedGroups.UnionWith(shown);
                log.Information("[Lists] Selected {0} entries.", shown.Count);
            }

            if (ImGui.MenuItem("Unselect all"))
            {
                selectedGroups.ExceptWith(shown);
                log.Information("[Lists] Unselected {0} entries.", shown.Count);
            }

            if (categories.Length == 1 && categories[0] == EntityCategory.AetherCurrent)
            {
                var missing = Attune.Available(groupedEntities.Values.SelectMany(g => g)
                    .Where(e => e.Category == EntityCategory.AetherCurrent));
                if (ImGui.MenuItem($"Attune to all available ({missing.Count})", string.Empty, false, missing.Count > 0))
                {
                    StopAll();
                    navStatus = string.Empty;
                    attune.Start(missing);
                }
            }

            if (section != null)
            {
                ImGui.Separator();
                if (ImGui.BeginMenu("Move"))
                {
                    // Selectables that leave the menu open, so a category can be stepped several places.
                    void Step(string name, int by)
                    {
                        if (ImGui.Selectable(name, false, ImGuiSelectableFlags.DontClosePopups))
                            MoveSection(section, by);
                    }

                    Step("Move up", -1);
                    Step("Move down", 1);
                    Step("Move to top", -DefaultOrder.Length);
                    Step("Move to bottom", DefaultOrder.Length);
                    ImGui.EndMenu();
                }

                ImGui.Separator();
                // Settings has the checkboxes that bring it back.
                if (ImGui.MenuItem("Hide this category"))
                {
                    config.HiddenLists.Add(section);
                    saveConfig();
                }
            }

            ImGui.EndPopup();
        }

        if (section != null)
        {
            headerSpans[section] = (headerMin.Y, headerMax.Y);
            var after = ImGui.GetCursorScreenPos();
            var size = headerMax.Y - headerMin.Y;
            ImGui.SetCursorScreenPos(new Vector2(headerMax.X - size, headerMin.Y));
            var clicked = Theme.IconCircle($"##reorder{section}", FontAwesomeIcon.Sort, Theme.Muted, size);
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4f))
                draggedSection = section;
            // A drag that ends on the button is not a click.
            else if (clicked && draggedSection != section)
                ImGui.OpenPopup($"##order{section}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Drag to reorder, click for more");
            ImGui.SetCursorScreenPos(after);
        }

        return open;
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

        // Where the chevron really is, so the border can be centred on it.
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);

        for (var i = firstVertex; i < draw.VtxBuffer.Size; i++)
        {
            ref var vertex = ref draw.VtxBuffer.Ref(i);
            if ((vertex.Col & Rgb) == from
                && vertex.Pos.X >= corner.X - 1f && vertex.Pos.X <= right
                && vertex.Pos.Y >= corner.Y - 1f && vertex.Pos.Y <= corner.Y + height + 1f)
            {
                vertex.Col = (vertex.Col & ~Rgb) | to;
                min = Vector2.Min(min, vertex.Pos);
                max = Vector2.Max(max, vertex.Pos);
            }
        }

        if (min.X <= max.X)
            RainbowOutline(min, max);
    }

    // A triangle just outside the chevron, whose colours travel around it. min/max are the chevron's bounds.
    private static void RainbowOutline(Vector2 min, Vector2 max)
    {
        var middle = (min + max) / 2f;
        var size = max - min;
        // Pointing down (open) is wider than tall; pointing right (closed) is taller than wide.
        var (a, b, c) = size.X > size.Y
            ? (min, new Vector2(max.X, min.Y), new Vector2(middle.X, max.Y))
            : (min, new Vector2(max.X, middle.Y), new Vector2(min.X, max.Y));

        // Grow the triangle about its centre so every side sits the same small gap outside the chevron.
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var centre = (a + b + c) / 3f;
        var side = b - a;
        var toEdge = MathF.Abs(side.X * (centre.Y - a.Y) - side.Y * (centre.X - a.X)) / side.Length();
        var grow = (toEdge + 2.5f * scale) / toEdge;
        var corners = new[] { centre + (a - centre) * grow, centre + (b - centre) * grow, centre + (c - centre) * grow };

        const int Steps = 10;
        var draw = ImGui.GetWindowDrawList();
        var turn = (float)(ImGui.GetTime() * 0.5 % 1.0);
        for (var edge = 0; edge < 3; edge++)
        {
            var from = corners[edge];
            var to = corners[(edge + 1) % 3];
            for (var i = 0; i < Steps; i++)
            {
                var hue = ((edge * Steps + i) / (3f * Steps) - turn + 1f) % 1f;
                draw.AddLine(Vector2.Lerp(from, to, i / (float)Steps), Vector2.Lerp(from, to, (i + 1) / (float)Steps),
                    ImGui.GetColorU32(Theme.Hsv(hue, 0.6f, 1f)), 1.6f * scale);
            }
        }
    }

    /// <summary>
    /// One list: a header with All / None buttons, then a checkbox per entry. A checked entry is marked on the map.
    /// </summary>
    private void DrawCategory(EntityCategory category, string? section = null)
    {
        var groups = groupedEntities.Values
            .Where(g => g[0].Category == category)
            .Where(g => searchText.Length == 0 || Matches(g, searchText))
            .OrderByDescending(g => g[0].Active)
            .ThenBy(g => g.Where(e => e.Level > 0).Select(e => e.Level).DefaultIfEmpty(0).Min())
            .ThenBy(g => g[0].Name)
            .ToList();

        if (!Header($"{CategoryLabel(category)} ({groups.Count})###{category}", section, category))
            return;

        groups = FilterList(category, groups);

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
        var missingOnly = category == EntityCategory.AetherCurrent && groups.Any(g => Attuned(g[0].DataId));
        if (Theme.SmallButton($"{(missingOnly ? "Unattuned" : "All")}##{category}"))
        {
            // Doubtful ones are only ticked one at a time.
            foreach (var group in groups.Where(g => !g[0].Doubtful && !(missingOnly && Attuned(g[0].DataId))))
                selectedGroups.Add(group[0].GroupKey);
            log.Information("Selected all {0} {1}.", groups.Count, CategoryLabel(category));
        }

        ImGui.SameLine();
        if (Theme.SmallButton($"None##{category}"))
        {
            foreach (var group in groups)
                selectedGroups.Remove(group[0].GroupKey);
            log.Information("Cleared {0}.", CategoryLabel(category));
        }

        ImGui.SameLine();
        ImGui.TextDisabled($"{groups.Count(g => selectedGroups.Contains(g[0].GroupKey))} selected");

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

        if (category == EntityCategory.Monster)
        {
            DrawMonsterTier("With level", groups.Where(g => g.Any(e => e.Level > 0)).ToList(), ImGuiTreeNodeFlags.DefaultOpen, null);
            DrawMonsterTier("No level", groups.Where(g => !g.Any(e => e.Level > 0)).ToList(), ImGuiTreeNodeFlags.None,
                "Less certain. Ones that all share a single spot are probably inside a quest or duty.");
            return;
        }

        foreach (var group in groups)
            DrawEntry(group);
    }

    private void DrawMonsterTier(string name, List<List<MapEntity>> groups, ImGuiTreeNodeFlags flags, string? note)
    {
        // While searching, a separate id so it opens to show results.
        if (searchText.Length > 0)
            flags = ImGuiTreeNodeFlags.DefaultOpen;
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.AccentText);
        var open = ImGui.TreeNodeEx($"{name} ({groups.Count})###tier{name}{(searchText.Length > 0 ? "-search" : string.Empty)}", flags);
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
            var nameColor = NameStyleOf(key, ColorFor(group[0])).Color;
            var iconColor = ColorFor(group[0]);
            // Mostly grey while it is dead.
            var down = seen.IsDown(group);
            var countdown = down && config.ShowRespawnRing ? $"{seen.RespawnsIn(group):m\\:ss}  " : string.Empty;
            if (down)
                nameColor = Vector4.Lerp(nameColor, new Vector4(0.5f, 0.5f, 0.5f, nameColor.W), 0.8f);
            // A chosen icon sits between the box and the name, with spaces in the label making room for it.
            var icon = Icons.IsPicture(IconOf(key)) ? IconOf(key) : string.Empty;
            var half = ImGui.GetFontSize() / 2f;
            var room = icon.Length == 0 ? string.Empty
                : new string(' ', (int)MathF.Ceiling(((half * 2f) + (10f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale)) / ImGui.CalcTextSize(" ").X));
            using (Dalamud.Interface.Utility.Raii.ImRaii.PushColor(ImGuiCol.Text, nameColor))
                clicked = ImGui.Checkbox($"{room}{countdown}{EntryLabel(group)}###{key}", ref selected);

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
                    selectedGroups.Add(key);
                else
                    selectedGroups.Remove(key);

                log.Information("{0} '{1}' {2}.", category, group[0].Name, selected ? "marked" : "unmarked");
            }

            if (ImGui.BeginPopupContextItem($"##ctx{key}"))
            {
                if (!config.HasRightClicked)
                {
                    config.HasRightClicked = true;
                    saveConfig();
                }

                // With several ticked, and this one among them, the actions cover all of them.
                var several = selectedGroups.Contains(key) && selectedGroups.Count(groupedEntities.ContainsKey) > 1;
                DrawFavouriteItem(several ? selectedGroups.Where(groupedEntities.ContainsKey).ToList() : new List<string> { key });

                if (ImGui.MenuItem("Move to"))
                    MoveTo(group);
                if (several)
                    DrawSelectedMenu(category);
                else if (category == EntityCategory.Monster && ImGui.MenuItem("Farm"))
                    StartFarm(group);
                if (ImGui.MenuItem("Stop moving"))
                    StopAll();
                // Only the entry that was right-clicked, whatever else is ticked.
                if (ImGui.MenuItem("Edit Icon"))
                    Icons.Pick(new List<string> { key }, config.EntryIcons.GetValueOrDefault(key, string.Empty));

                // Like Edit Icon, only for the entry that was right-clicked.
                if (ImGui.MenuItem("Only show icon", string.Empty, config.IconOnly.Contains(key)))
                {
                    if (!config.IconOnly.Remove(key))
                        config.IconOnly.Add(key);
                    saveConfig();
                    log.Information("[Lists] {0}: name on the map {1}.", key, config.IconOnly.Contains(key) ? "hidden" : "shown");
                }

                if (ImGui.MenuItem("More info"))
                    infoKey = key;
                ImGui.EndPopup();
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
            case EntityCategory.Npc or EntityCategory.Vendor or EntityCategory.CardPlayer:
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

    // Click one to fill it in.
    private void DrawSuggestions()
    {
        var shown = Suggestions();
        // Nothing left to offer once the box holds one of them in full.
        if (shown.Count == 0 || shown.Any(t => t.Term.Equals(searchText, StringComparison.OrdinalIgnoreCase)))
            return;

        foreach (var (term, detail) in shown)
        {
            if (ImGui.Selectable($"{term}##suggest"))
                searchText = term;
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
    private static unsafe bool Attuned(uint current)
    {
        var player = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        return player != null && player->IsAetherCurrentUnlocked(current);
    }

    private static string EntryLabel(List<MapEntity> group)
    {
        var levels = group.Where(e => e.Level > 0).Select(e => e.Level).ToList();
        var level = levels.Count == 0 ? string.Empty
            : levels.Min() == levels.Max() ? $"Lv {levels.Min()} - "
            : $"Lv {levels.Min()}-{levels.Max()} - ";
        var suffix = group[0].Active ? " (active)" : group.Count > 1 ? $"  x{group.Count}" : string.Empty;
        if (group[0].Category == EntityCategory.AetherCurrent && Attuned(group[0].DataId))
            suffix = " (attuned)";
        var rank = group[0].Rank.Length > 0 ? $"Rank {group[0].Rank} - " : string.Empty;
        return rank + level + group[0].Name + suffix;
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
        EntityCategory.AetherCurrent => e.Name.StartsWith("Quest", StringComparison.Ordinal) ? "Quest aethercurrent" : string.Empty,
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
                ImGui.TextColored(Theme.Pink, section.Title);
                foreach (var line in section.Lines)
                    ImGui.TextWrapped(line);
                ImGui.Spacing();
            }

            ImGui.Separator();

            // Positions are folded away: some monsters have well over a hundred.
            if (ImGui.TreeNode($"Positions ({group.Count})"))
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
        EntityCategory.CardPlayer => "Card players",
        EntityCategory.Monster => "Monsters",
        EntityCategory.Fate => "FATEs",
        EntityCategory.AetherCurrent => "Aethercurrents",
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

        // Gathering and fishing keep to their own shades, unless the list was given a colour.
        if (Shades(entity.Category) is { } shades)
        {
            if (config.ListColors.ContainsKey(entity.Category) || !config.ColorByOrder || !slots.TryGetValue(entity.GroupKey, out var place))
                return ColorFor(entity.Category);

            return shades[place % shades.Length];
        }

        if (config.ColorByOrder && config.OrderColors.Length > 0 && slots.TryGetValue(entity.GroupKey, out var slot))
            return config.OrderColors[slot % config.OrderColors.Length];

        return ColorFor(entity.Category);
    }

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
