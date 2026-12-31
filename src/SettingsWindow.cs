using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace MapSidebar;

/// <summary>The settings window, its own title bar, a page list on the left, cards on the right and links below.</summary>
public sealed partial class SettingsWindow : IDisposable
{
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly IFontHandle titleFont;
    private string updateStatus = string.Empty;

    private const string GitHubUrl = UpdateChecker.Repository;
    private readonly Dalamud.Interface.Textures.ISharedImmediateTexture discordLogo;

    public bool Open { get; set; }

    /// <summary>The plugin's icon, for the window headings.</summary>
    public Dalamud.Interface.Textures.ISharedImmediateTexture Icon { get; }

    public SettingsWindow(IDalamudPluginInterface pluginInterface, Configuration config, IPluginLog log)
    {
        this.pluginInterface = pluginInterface;
        this.config = config;
        this.log = log;
        Icon = Plugin.Textures.GetFromFile(
            System.IO.Path.Combine(pluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, "images", "logo.png"));
        discordLogo = Plugin.Textures.GetFromFile(
            System.IO.Path.Combine(pluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, "images", "discord.png"));

        // Nunito Black at heading size, the Will o' Cinnamon website's font.
        var fontPath = System.IO.Path.Combine(pluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, "Nunito-Black.ttf");
        titleFont = pluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
        {
            if (System.IO.File.Exists(fontPath))
                tk.AddFontFromFile(fontPath, new SafeFontConfig { SizePx = 30 });
            else
                tk.AddDalamudDefaultFont(30);
        }));
        SidebarFont = pluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
        {
            if (System.IO.File.Exists(fontPath))
                tk.AddFontFromFile(fontPath, new SafeFontConfig { SizePx = 21 });
            else
                tk.AddDalamudDefaultFont(21);
        }));
    }

    /// <summary>The same font at the size that fits the sidebar's header.</summary>
    public IFontHandle SidebarFont { get; }

    public void Dispose()
    {
        Flush();
        titleFont.Dispose();
        SidebarFont.Dispose();
    }

    private static float S(float v) => v * ImGuiHelpers.GlobalScale;

    // The width left to the right: inside a card, that's to the card's edge rather than the window's.
    private static float Wide()
    {
        var room = ImGui.GetContentRegionAvail().X;
        var card = Theme.CardInnerRight - ImGui.GetCursorScreenPos().X;
        return card > 0f ? Math.Min(room, card) : room;
    }

    private static readonly string[] Tabs = { "General", "Lists", "Toolbox", "Map", "Appearance", "Automation", "Alerts" };
    private const int AutomationTab = 5;
    private int tab;
    private bool unsaved;

    // What's typed in the search box; static so the labels drawn by static helpers can light up too.
    private static string find = string.Empty;
    private int found;

    private static bool Found(string label)
        => find.Length > 0 && label.Split("##")[0].Contains(find, System.StringComparison.OrdinalIgnoreCase);

    private void DrawSearch()
    {
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##findsetting", "Search settings...", ref find, 60);
        Theme.ClearBox(ref find);
        ImGui.Dummy(new Vector2(0, S(2)));
    }

    // Every page's matching cards, one under another.
    private void DrawResults()
    {
        var open = tab;
        found = 0;
        for (var i = 0; i < Tabs.Length; i++)
        {
            tab = i;
            DrawPage();
        }

        tab = open;
        if (found == 0)
            Note("No settings match that.");
    }

    public void Draw()
    {
        if (!Open)
            return;

        using var theme = Theme.Scope();
        ImGui.SetNextWindowSize(new Vector2(S(640), S(500)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(S(500), S(360)), new Vector2(float.MaxValue, float.MaxValue));
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        // Back to the middle of the screen, for when it has been left somewhere out of reach.
        if (recentre)
        {
            recentre = false;
            ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Always, new Vector2(0.5f, 0.5f));
        }

        if (ImGui.Begin("Will-o-Lantern settings##MapSettingsV2", flags))
        {
            Seasons.Decorate();
            DrawHeader();
            DrawSearch();

            var footer = ImGui.GetFrameHeight() + S(4) + ImGui.GetStyle().ItemSpacing.Y;
            var height = ImGui.GetContentRegionAvail().Y - footer;
            DrawNav(height);
            ImGui.SameLine(0, S(8));
            // Only the page scrolls, so the title, pages and links stay in reach.
            if (ImGui.BeginChild(find.Length > 0 ? "##pagefound" : $"##page{tab}{Current()}", new Vector2(0, height)))
            {
                if (find.Length > 0)
                    DrawResults();
                else
                    DrawPage();
            }

            ImGui.EndChild();

            DrawFooter();
        }

        ImGui.End();

        // Choosing an icon works here with the map closed too.
        if (Icons.PickingFor && !Icons.FromList)
            Icons.DrawPicker(config, _ => true);

        // Sliders are saved when let go, not on every step of a drag.
        if (unsaved && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            Save();
    }

    // The page list on the left, as in the other Will-o windows: pink names, the open one washed and barred.
    private void DrawNav(float height)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.SidebarBg);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0, S(2)));
        if (ImGui.BeginChild("##nav", new Vector2(S(150), height)))
        {
            ImGui.Dummy(new Vector2(0, S(4)));
            // With automation off, the tabs with nothing left on them go too.
            if (config.NoAutomation && tab == AutomationTab)
                tab = 0;
            for (var i = 0; i < Tabs.Length; i++)
            {
                if (config.NoAutomation && i == AutomationTab)
                    continue;

                NavRow(i);
                // The open page's sections sit under it; only the picked one is shown.
                if (i == tab && find.Length == 0)
                {
                    var current = Current();
                    foreach (var (id, title, _) in PageCards(i))
                    {
                        if (!Hidden(id))
                            SectionRow(id, title, id == current);
                    }
                }
            }

            if (Updates?.Newer != null)
            {
                ImGui.Dummy(new Vector2(0, S(6)));
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + S(10));
                ImGui.TextColored(Theme.AccentText, "Update ready");
                if (ImGui.IsItemClicked())
                    (tab, section[0]) = (0, "updates");
            }
        }

        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    }

    // Which section of each page is picked.
    private readonly Dictionary<int, string> section = new();

    // With automation off, the settings that only steer it (and name its plugins) aren't there at all.
    private bool Hidden(string id) => config.NoAutomation && id is "history" or "combat" or "hunting" or "care" or "fates" or "gathering" or "handoff";

    // The picked section of the open page, or its first.
    private string Current()
    {
        var shown = PageCards(tab).Where(c => !Hidden(c.Id)).Select(c => c.Id).ToList();
        return section.TryGetValue(tab, out var id) && shown.Contains(id) ? id : shown.FirstOrDefault() ?? string.Empty;
    }

    // Shorter names for the side menu, where the full one wouldn't fit.
    private static string MenuName(string id, string title) => id switch
    {
        "setup" => "Ready check",
        "lanterntext" => "Lantern text",
        "maptext" => "List and map text",
        "skytext" => "Sky card text",
        "share" => "Share settings",
        "extratabs" => "Toolbox tabs",
        "instances" => "Dungeon monsters",
        "panel" => "Lantern panel",
        "ordercolours" => "Tick colours",
        "season" => "Seasons",
        "pixel" => "Pixel self",
        "handoff" => "Hand-off",
        "hunting" => "Hunting",
        "gathering" => "Gather and fish",
        "care" => "Gear and bags",
        "alerts" => "Marks and FATEs",
        "timed" => "Timed spots",
        _ => title,
    };

    private void SectionRow(string id, string title, bool picked)
    {
        var rowHeight = MathF.Round(ImGui.GetFontSize() * 1.5f);
        var width = Wide();
        var pos = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton($"##section{id}", new Vector2(width, rowHeight)))
            section[tab] = id;
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        if (picked || hovered)
            draw.AddRectFilled(pos + new Vector2(S(8), 0f), pos + new Vector2(width - S(4), rowHeight),
                ImGui.GetColorU32(picked ? Theme.Pink : Theme.GlassHover), Theme.R(2));
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        draw.AddText(new Vector2(pos.X + S(18), pos.Y + ((rowHeight - ImGui.GetTextLineHeight()) / 2f)),
            ImGui.GetColorU32(picked ? Theme.OnPink : Theme.Muted), MenuName(id, title));
    }

    private void NavRow(int index)
    {
        var rowHeight = MathF.Round(ImGui.GetFontSize() * 1.8f);
        var width = Wide();
        var pos = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton($"##nav{index}", new Vector2(width, rowHeight)))
            (tab, find) = (index, string.Empty);
        var hovered = ImGui.IsItemHovered();

        var draw = ImGui.GetWindowDrawList();
        if (tab == index)
        {
            draw.AddRectFilled(pos, pos + new Vector2(width, rowHeight), ImGui.GetColorU32(Theme.Pink with { W = 0.12f }), Theme.R(2));
            draw.AddRectFilled(pos, pos + new Vector2(S(2), rowHeight), ImGui.GetColorU32(Theme.Pink), Theme.R(1));
        }
        else if (hovered)
        {
            draw.AddRectFilled(pos, pos + new Vector2(width, rowHeight), ImGui.GetColorU32(Theme.GlassHover), Theme.R(2));
        }

        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var after = ImGui.GetCursorScreenPos();
        using (SidebarFont.Available ? SidebarFont.Push() : null)
        {
            ImGui.SetWindowFontScale(0.85f);
            ImGui.SetCursorScreenPos(new Vector2(pos.X + S(10), pos.Y + ((rowHeight - ImGui.GetTextLineHeight()) / 2f)));
            ImGui.TextColored(Theme.AccentText, TabName(index));
            ImGui.SetWindowFontScale(1f);
        }

        ImGui.SetCursorScreenPos(after);
    }

    private void DrawFooter()
    {
        var width = (Wide() - ImGui.GetStyle().ItemSpacing.X) / 2f;
        if (Theme.LinkButton("##github", FontAwesomeIcon.CodeBranch, $"GitHub v{UpdateChecker.Shown}", width: width))
            Dalamud.Utility.Util.OpenLink(GitHubUrl);
        if (ImGui.IsItemHovered())
            Hint.Text(GitHubUrl);
        ImGui.SameLine();
        if (Theme.DiscordButton("##discord", discordLogo, width))
            Dalamud.Utility.Util.OpenLink(Theme.DiscordUrl);
        if (ImGui.IsItemHovered())
            Hint.Text("Join the Will-o Discord");
    }

    private static string TabName(int index) => Tabs[index];

    // A section under its pink title. While searching, every match is shown with the page it's on.
    private void Card(string id, string title, Action body)
    {
        if (Hidden(id))
            return;

        var searching = find.Length > 0;
        if (searching)
        {
            if (!SettingsSearch.Matches(id, title, find))
                return;

            found++;
        }

        Theme.Card(id, () =>
        {
            using (SidebarFont.Available ? SidebarFont.Push() : null)
            {
                ImGui.SetWindowFontScale(0.85f);
                ImGui.TextColored(Theme.AccentText, searching ? $"{TabName(tab)}: {title}" : title);
                titleAt = ImGui.GetItemRectMin();
                ImGui.SetWindowFontScale(1f);
            }

            body();
        });
    }

    private (string Id, string Title, Action Body)[] PageCards(int page) => page switch
    {
        0 => new (string, string, Action)[]
        {
            ("setup", "Is everything ready?", DrawSetup), ("automation", "Automation", DrawAutomation),
            ("updates", "Updates", DrawUpdates), ("share", "Share your settings", DrawShare),
        },
        1 => new (string, string, Action)[]
        {
            ("lists", "Lists to show", DrawLists), ("extratabs", "Your tabs in the Toolbox", DrawExtraTabs),
            ("buttons", "Quickbar icons", DrawQuickButtons), ("players", "Players", DrawPlayerSettings),
            ("tips", "Muted tooltips", DrawHiddenTips),
        },
        2 => new (string, string, Action)[]
        {
            ("toolbox", "Toolbox rows", DrawToolboxRows), ("fashion", "Fashion report", DrawFashionSettings),
            ("treasure", "Treasure maps", DrawTreasureSettings), ("deliveries", "Custom deliveries", DrawDeliverySettings),
            ("instances", "Monsters in dungeons and instances", DrawInstanceSharing),
        },
        3 => new (string, string, Action)[]
        {
            ("mapmarks", "On the map", DrawMap), ("respawn", "Respawn timers", DrawRespawn), ("panel", "Lantern on the map", DrawPanel),
            ("ordercolours", "Colours for ticked entries", DrawOrderColours), ("appearance", "List position", DrawPosition),
            ("travel", "Travel", DrawTravel),
        },
        4 => new (string, string, Action)[]
        {
            ("theme", "Theme", DrawThemes), ("font", "Font", DrawFont), ("lanterntext", "Lantern window text", DrawLanternText),
            ("maptext", "List and map text", DrawMapText), ("skytext", "Sky card text", DrawSkyText), ("borders", "Borders", DrawBorders), ("season", "Seasons and holidays", DrawSeasons),
            ("skycard", "Sky card", DrawSkyCardSettings), ("pixel", "Pixel self animations", DrawPixelScenes),
        },
        AutomationTab => new (string, string, Action)[]
        {
            ("handoff", "Hand-off & Plugins", DrawHandoff), ("combat", "Combat", DrawCombat), ("hunting", "Hunting behaviour", DrawHunting),
            ("fates", "FATEs", DrawFates), ("gathering", "Gathering and fishing", DrawGathering), ("care", "Gear, food and bags", DrawCare),
            ("history", "Past runs", DrawHistory),
        },
        _ => new (string, string, Action)[]
        {
            ("alerts", "Hunt marks and FATEs", DrawAlerts), ("timed", "Timed fish and nodes", DrawTimed),
            ("runs", config.NoAutomation ? "Tells" : "Runs and tells", DrawRunAlerts), ("alarms", "Alarms", () => Alarms?.Invoke()),
            ("timerwarnings", "Timer warnings", DrawTimerWarningSettings),
            ("flashing", "Flashing", DrawFlashing),
        },
    };

    private void DrawPage()
    {
        var current = find.Length > 0 ? null : Current();
        foreach (var (id, title, body) in PageCards(tab))
        {
            if (current == null || current == id)
                Card(id, title, body);
        }
    }

    private void DrawToolboxRows()
    {
        Check("Hide finished Toolbox rows until they're available again", config.HideFinishedTools, v => config.HideFinishedTools = v);
        Note("Hunt bills, allied society quests, Fashion report, treasure maps and custom deliveries.");
        Note("Which rows show is picked under Lists, Lists to show.");
    }

    private static readonly HashSet<string> ToolboxRows = new()
        { "favourites", "sets", "shopping", "bills", "societies", "relic", "log", "timers", "fashion", "treasure", "deliveries", "zones" };

    private void DrawTreasureSettings()
    {
        Check("Flash when a map can be gathered", config.FlashTreasure, v => config.FlashTreasure = v);
        if (!config.NoAutomation)
        {
            Check("Work a node's shards when it has no map", config.MapShards, v => config.MapShards = v);
            Note("New nodes only come up once others are used up.");
        }
    }

    private void DrawDeliverySettings()
    {
        Check("Flash while there are deliveries left", config.FlashDeliveries, v => config.FlashDeliveries = v);
        Check("Weekly reset under Timers", config.ListTimers.Contains("deliveries"), v =>
        {
            if (!v)
                config.ListTimers.Remove("deliveries");
            else if (!config.ListTimers.Contains("deliveries"))
                config.ListTimers.Add("deliveries");
        });
        if (config.NoAutomation)
            return;

        // Which client and which job is picked in the Toolbox; how they're done is vsatisfy's own.
        var satisfy = Plugin.PluginInterface.InstalledPlugins.Where(p => p.InternalName == "vsatisfy")
            .OrderByDescending(p => p.IsLoaded).FirstOrDefault();
        if (satisfy == null)
        {
            Note("Install vsatisfy to have deliveries crafted, gathered or fished for you.");
            RepoLines("vsatisfy");
            return;
        }

        var usable = satisfy.IsLoaded && (satisfy.HasConfigUi || satisfy.HasMainUi);
        ImGui.BeginDisabled(!usable);
        if (Theme.SmallButton("Open vsatisfy's settings##deliveries") && usable)
        {
            if (satisfy.HasConfigUi)
                satisfy.OpenConfigUi();
            else
                satisfy.OpenMainUi();
        }

        ImGui.EndDisabled();
        if (!satisfy.IsLoaded)
            Note("vsatisfy is off. Turn it on to open its settings.");
    }

    private void DrawTimerWarningSettings()
    {
        Check("Flash timers that are nearly due", config.FlashTimers, v => config.FlashTimers = v);
        Note("Also in each timer's right-click menu, under Timers in the Toolbox.");
        if (config.FlashTimers)
            TimerWarnings?.Invoke();
    }

    private void DrawSkyCardSettings()
    {
        Check("Show the sky card at the top of the list##skysection", config.SkyCard, v => config.SkyCard = v);
        Check("Click a timer under the card to go to what it's for", config.StripClickGoes, v => config.StripClickGoes = v);
        if (config.SkyCard)
            SkyCardOptions?.Invoke();
    }

    private void DrawPixelScenes()
    {
        // These are all things your pixel self does.
        if (!config.CardMe)
        {
            Check("Show your pixel self##scenes", config.CardMe, v => config.CardMe = v);
            return;
        }

        Check("Fighting", config.PixelFights, v => config.PixelFights = v);
        Check("War banner in FATEs", config.PixelFate, v => config.PixelFate = v);
        Check("Cards during Triple Triad", config.PixelCards, v => config.PixelCards = v);
        Check("Mining, botany and fishing", config.PixelGathering, v => config.PixelGathering = v);
        Check("Crafting", config.PixelCrafting, v => config.PixelCrafting = v);
        Check("Level ups", config.PixelLevelUp, v => config.PixelLevelUp = v);
        Check("Full bags", config.PixelBags, v => config.PixelBags = v);
        if (!config.NoAutomation)
            Check("Glass box while another plugin has a job", config.PixelParcel, v => config.PixelParcel = v);
    }

    private void DrawHeader()
    {
        var button = S(30);
        var top = ImGui.GetCursorPos();
        var width = Wide();

        Theme.Heading(titleFont, (button * 2) + S(14), ("Will-", false), ("o", true), ("-Lantern", false));
        var after = ImGui.GetCursorPos();

        ImGui.SetCursorPos(new Vector2(top.X + width - button, top.Y));
        if (Theme.IconCircle("##close", FontAwesomeIcon.Times, Theme.Text, button))
            Open = false;

        ImGui.SetCursorPos(new Vector2(top.X + width - (button * 2) - S(6), top.Y));
        if (Theme.ThemeButton("##theme", config, button))
        {
            log.Information("[Settings] Theme {0}, season {1}, seasonal {2}.", config.Theme, config.Season,
                config.SeasonDecorations || config.HolidayDecorations == true ? "on" : "off");
            Save();
        }

        ImGui.SetCursorPos(new Vector2(after.X, Math.Max(after.Y, top.Y + button)));
        Theme.AccentBar();
        ImGui.Dummy(new Vector2(0, S(4)));
    }

    private void DrawSeasons()
    {
        Check("Season decorations", config.SeasonDecorations, v => config.SeasonDecorations = Seasons.SeasonsOn = v);
        Check("Holiday decorations", config.HolidayDecorations ?? config.SeasonDecorations, v => config.HolidayDecorations = Seasons.HolidaysOn = v);
        if (Seasons.Decorated)
        {
            Check("Rotate the items", config.SeasonRotate, v => config.SeasonRotate = Seasons.Rotate = v);
            Number("Fewest items at a time", config.SeasonMinAmount, 0, 60, "%d", new Configuration().SeasonMinAmount, v =>
            {
                config.SeasonMinAmount = Seasons.MinAmount = v;
                config.SeasonMaxAmount = Seasons.MaxAmount = Math.Max(config.SeasonMaxAmount, v);
            });
            Number("Most items at a time", config.SeasonMaxAmount, 1, 60, "%d", new Configuration().SeasonMaxAmount, v =>
            {
                config.SeasonMaxAmount = Seasons.MaxAmount = v;
                config.SeasonMinAmount = Seasons.MinAmount = Math.Min(config.SeasonMinAmount, v);
            });
            Number("Item opacity", config.SeasonOpacity, 5, 100, "%d%%", new Configuration().SeasonOpacity, v => config.SeasonOpacity = Seasons.Opacity = v);
            Number("Item speed", config.SeasonSpeed, 10, 400, "%d%%", new Configuration().SeasonSpeed, v => config.SeasonSpeed = Seasons.Speed = v);
            // Moving one size past the other takes the other with it.
            Number("Smallest item", config.SeasonMinSize, 6, 48, "%d", new Configuration().SeasonMinSize, v =>
            {
                config.SeasonMinSize = Seasons.MinSize = v;
                config.SeasonMaxSize = Seasons.MaxSize = Math.Max(config.SeasonMaxSize, v);
            });
            Number("Largest item", config.SeasonMaxSize, 6, 48, "%d", new Configuration().SeasonMaxSize, v =>
            {
                config.SeasonMaxSize = Seasons.MaxSize = v;
                config.SeasonMinSize = Seasons.MinSize = Math.Min(config.SeasonMinSize, v);
            });
        }

        var choices = System.Enum.GetValues<SeasonChoice>().Where(x => !config.SeasonsOff.Contains(x)).ToArray();
        var kept = config.Holidays.FindIndex(h => h.Id == config.KeptHoliday);
        var chosen = kept >= 0 ? choices.Length + kept : System.Math.Max(System.Array.IndexOf(choices, config.Season), 0);
        var names = string.Concat(choices.Select(c => c == SeasonChoice.Automatic
            ? $"Follow the date (now {(Seasons.On(System.DateTime.Today) is var now && now == SeasonChoice.Automatic ? "nothing" : Seasons.Name(now))})\0"
            : $"Always {Seasons.Name(c)}\0"))
            + string.Concat(config.Holidays.Select(h => $"Always {h.Name}\0"));
        if (Choice("Season", ref chosen, names))
        {
            config.KeptHoliday = Seasons.Kept = chosen >= choices.Length ? config.Holidays[chosen - choices.Length].Id : string.Empty;
            config.Season = chosen >= choices.Length ? SeasonChoice.Automatic : choices[chosen];
            Seasons.Choice = config.Season;
            log.Information("[Settings] Season set to {0}.", config.Season);
            Save();
        }

        Note("Seasons are the northern hemisphere's.");
        DrawOwnHolidays();

        if (Chevrons.Tree("Which to show"))
        {
            foreach (var season in System.Enum.GetValues<SeasonChoice>().Where(x => x != SeasonChoice.Automatic))
            {
                Check(Seasons.Name(season), !config.SeasonsOff.Contains(season), v =>
                {
                    if (v)
                        config.SeasonsOff.Remove(season);
                    else
                        config.SeasonsOff.Add(season);
                    // One that was kept all year goes back to following the date.
                    if (!v && config.Season == season)
                        config.Season = Seasons.Choice = SeasonChoice.Automatic;
                });
            }

            ImGui.TreePop();
        }
    }

    private void DrawOwnHolidays()
    {
        ImGui.TextColored(Theme.AccentText, "Your own holidays");
        if (Theme.Button("New holiday"))
        {
            var today = System.DateTime.Today;
            var made = new CustomHoliday
            {
                Name = $"My holiday {config.Holidays.Count + 1}", StartMonth = today.Month, StartDay = today.Day,
                EndMonth = today.Month, EndDay = today.Day,
                Colours = new() { Theme.BrandPink, new Vector4(1f, 0.84f, 0.4f, 1f) },
                Icons = new() { $"fa:{(int)FontAwesomeIcon.Star}" },
            };
            config.Holidays.Add(made);
            log.Information("[Settings] Made holiday '{0}'.", made.Name);
            Save();
        }

        ImGui.SameLine();
        if (Theme.Button("Paste code##holiday") && Paste<CustomHoliday>("holiday") is { } shared)
        {
            config.Holidays.Add(ShareCodes.Clean(shared));
            Save();
        }

        foreach (var holiday in config.Holidays.ToList())
        {
            // The cross sits beside each one, so deleting doesn't need it opened.
            if (Theme.IconCircle($"##delete{holiday.Id}", FontAwesomeIcon.Times, Theme.Text, ImGui.GetFrameHeight()))
            {
                config.Holidays.Remove(holiday);
                if (config.KeptHoliday == holiday.Id)
                    config.KeptHoliday = Seasons.Kept = string.Empty;
                log.Information("[Settings] Deleted holiday '{0}'.", holiday.Name);
                Save();
                continue;
            }

            if (ImGui.IsItemHovered())
                Hint.Text("Delete this holiday");
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            if (!Chevrons.Tree($"{holiday.Name}###holiday{holiday.Id}"))
                continue;

            var name = holiday.Name;
            ImGui.SetNextItemWidth(-1f);
            if (ImGui.InputText($"##name{holiday.Id}", ref name, 40) && name.Trim().Length > 0)
            {
                holiday.Name = name;
                unsaved = true;
            }

            Check($"On##{holiday.Id}", holiday.Enabled, v => holiday.Enabled = v);
            if (!holiday.Enabled)
            {
                ImGui.TreePop();
                continue;
            }

            When($"Starts##{holiday.Id}", holiday.StartMonth, holiday.StartDay, holiday.StartHour, holiday.StartMinute,
                (m, d, h, n) => (holiday.StartMonth, holiday.StartDay, holiday.StartHour, holiday.StartMinute) = (m, d, h, n));
            When($"Ends##{holiday.Id}", holiday.EndMonth, holiday.EndDay, holiday.EndHour, holiday.EndMinute,
                (m, d, h, n) => (holiday.EndMonth, holiday.EndDay, holiday.EndHour, holiday.EndMinute) = (m, d, h, n));

            ImGui.TextColored(Theme.Muted, "Colours");
            for (var i = 0; i < holiday.Colours.Count; i++)
            {
                var colour = holiday.Colours[i];
                if (ImGui.ColorEdit4($"##colour{holiday.Id}{i}", ref colour, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha))
                {
                    holiday.Colours[i] = colour with { W = 1f };
                    unsaved = true;
                }

                ImGui.SameLine();
            }

            if (holiday.Colours.Count < 6 && Theme.SmallButton($"Add##colour{holiday.Id}"))
            {
                holiday.Colours.Add(Theme.BrandPink);
                Save();
            }

            if (holiday.Colours.Count > 1)
            {
                ImGui.SameLine();
                if (Theme.SmallButton($"Remove##colour{holiday.Id}"))
                {
                    holiday.Colours.RemoveAt(holiday.Colours.Count - 1);
                    Save();
                }
            }

            ImGui.TextColored(Theme.Muted, "Icons (click one to remove it)");
            var side = ImGui.GetFrameHeight();
            for (var i = 0; i < holiday.Icons.Count; i++)
            {
                var remove = ImGui.Button($"##icon{holiday.Id}{i}", new Vector2(side, side));
                Icons.Draw(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin() + new Vector2(side / 2f), side * 0.35f,
                    holiday.Icons[i], ImGui.GetColorU32(Vector4.One), 0, 0f);
                if (remove)
                {
                    holiday.Icons.RemoveAt(i);
                    Save();
                    break;
                }

                ImGui.SameLine();
            }

            if (Theme.SmallButton($"Add icon##{holiday.Id}"))
            {
                var into = holiday;
                Icons.PickFor(holiday.Name, icon =>
                {
                    into.Icons.Add(icon);
                    Save();
                });
            }

            Check($"Items fall (off: they rise)##{holiday.Id}", holiday.Falls, v => holiday.Falls = v);
            Check($"Garland along the top##{holiday.Id}", holiday.Garland, v => holiday.Garland = v);
            if (Theme.Button($"Copy share code##{holiday.Id}"))
                Copy("holiday", holiday);
            ImGui.TreePop();
        }
    }

    // Month and day, then hour and minute, as four small boxes.
    private void When(string label, int month, int day, int hour, int minute, System.Action<int, int, int, int> set)
    {
        var parts = label.Split("##");
        ImGui.TextColored(Theme.Muted, $"{parts[0]}: month / day, hour : minute");
        var changed = false;
        var width = S(36);
        void Box(string id, ref int value, int min, int max)
        {
            ImGui.SetNextItemWidth(width);
            if (ImGui.InputInt($"##{id}{label}", ref value, 0))
            {
                value = System.Math.Clamp(value, min, max);
                changed = true;
            }
        }

        Box("month", ref month, 1, 12);
        ImGui.SameLine(0, S(3));
        Box("day", ref day, 1, 31);
        ImGui.SameLine(0, S(12));
        Box("hour", ref hour, 0, 23);
        ImGui.SameLine(0, S(3));
        Box("minute", ref minute, 0, 59);
        if (!changed)
            return;

        set(month, day, hour, minute);
        unsaved = true;
    }

    private void DrawThemes()
    {
        Looks.Next = new() { Colour = Theme.BrandPink };
        Looks.Section("Theme", "the colours of every Lantern window", "box");
        ImGui.SetNextItemWidth(S(280));
        if (Theme.ThemeCombo("##themepick", config))
        {
            log.Information("[Settings] Theme {0} {1}.", config.Theme, Theme.Custom?.Name ?? string.Empty);
            Save();
        }

        var heading = Theme.AccentText;
        if (Looks.Colour("Pink text colour##headingtext", ref heading, ImGuiColorEditFlags.NoInputs))
        {
            config.HeadingText = Theme.PinkText = heading;
            Save();
        }

        if (config.HeadingText != null)
        {
            ImGui.SameLine();
            if (Theme.SmallButton("Reset##headingtext"))
            {
                config.HeadingText = Theme.PinkText = null;
                Save();
            }
        }

        if (Theme.Button("New theme"))
        {
            var number = 1;
            while (config.CustomThemes.Any(t => t.Name == $"My theme {number}"))
                number++;

            // Starts as a copy of what's on screen, so there is something to change from.
            var made = new CustomTheme
            {
                Name = $"My theme {number}", Background = Theme.Background with { W = 1f }, Sidebar = Theme.TitleBg with { W = 1f },
                Text = Theme.Text with { W = 1f }, Accent = Theme.BrandPink,
            };
            config.CustomThemes.Add(made);
            config.Theme = ThemeMode.Custom;
            config.CustomThemeName = made.Name;
            Theme.Apply(config);
            log.Information("[Settings] Made theme '{0}'.", made.Name);
            Save();
        }

        ImGui.SameLine();
        if (Theme.Button("Paste code##theme") && Paste<CustomTheme>("theme") is { } shared)
        {
            var theme = ShareCodes.Clean(shared);
            var title = theme.Name;
            for (var n = 2; config.CustomThemes.Any(t => t.Name == theme.Name); n++)
                theme.Name = $"{title} {n}";
            config.CustomThemes.Add(theme);
            config.Theme = ThemeMode.Custom;
            config.CustomThemeName = theme.Name;
            Theme.Apply(config);
            Save();
        }

        if (shareStatus.Length > 0)
            Note(shareStatus);
        Looks.End();

        if (Theme.Custom is not { } own)
        {
            Note("Press New theme to make your own from the colours you see now.");
            return;
        }

        Looks.Section("Your theme", "its name and colours", "box");
        var name = own.Name;
        ImGui.TextColored(Theme.Muted, "Name");
        ImGui.SetNextItemWidth(S(280));
        // Two themes can't share a name, as it's how the chosen one is remembered.
        if (ImGui.InputText("##themename", ref name, 40) && name.Trim().Length > 0
            && !config.CustomThemes.Any(t => t != own && t.Name == name))
        {
            own.Name = config.CustomThemeName = name;
            unsaved = true;
        }

        Swatch("Background", own.Background, new Vector4(0.169f, 0.169f, 0.204f, 1f), v => own.Background = v);
        Swatch("Side bar", own.Sidebar, new Vector4(0.133f, 0.133f, 0.165f, 1f), v => own.Sidebar = v);
        Swatch("Text", own.Text, new Vector4(0.93f, 0.93f, 0.95f, 1f), v => own.Text = v);
        Swatch("Accent", own.Accent, Theme.BrandPink, v => own.Accent = v);
        if (Theme.Button("Copy share code##theme"))
            Copy("theme", own);
        ImGui.SameLine();
        if (Theme.Button("Delete this theme"))
        {
            config.CustomThemes.Remove(own);
            config.Theme = ThemeMode.Dark;
            Theme.Apply(config);
            log.Information("[Settings] Deleted theme '{0}'.", own.Name);
            Save();
        }

        Looks.End();
    }

    private void Swatch(string label, Vector4 value, Vector4 usual, System.Action<Vector4> set)
    {
        var changed = Looks.Colour($"{label}##theme", ref value, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha);
        if (Sliders.Reset($"theme{label}"))
            (value, changed) = (usual, true);
        if (!changed)
            return;

        set(value with { W = 1f });
        unsaved = true;
    }

    private void DrawFont()
    {
        var face = config.Font;
        Looks.Next = new() { Font = config.Font };
        Looks.Section("Font", "the writing in every Lantern window", "Aa");
        var over = ImGui.IsItemHovered();
        var picked = Fonts.Combo("##lanternfont", ref face);
        SettingsTips.Show("Font", over || ImGui.IsItemHovered());
        if (picked)
        {
            config.Font = face;
            Save();
        }

        Looks.End();
    }

    private void DrawPosition()
    {
        var dock = (int)config.Dock;
        if (Choice("List position", ref dock, "Left of the map\0Right of the map\0Undocked (move and resize it)\0"))
        {
            config.Dock = (SidebarDock)dock;
            Save();
        }

        if (Theme.Button("Reset list position"))
        {
            config.Dock = SidebarDock.Left;
            config.ResetListPosition = true;
            config.ExpandList = true;
            Save();
        }

        Check("Unlock from map (move both windows anywhere)", config.FreeFromMap, v => config.FreeFromMap = v);
        Check("Keep open when map is closed", config.KeepWithoutMap, v => config.KeepWithoutMap = v);
        ImGui.Dummy(new Vector2(0, S(4)));
        Check("Show the sky card at the top of the list", config.SkyCard, v => config.SkyCard = v);
        Check("Auto close Will-o-Lantern in dungeons, trials and raids", config.MinimizeInDuties, v => config.MinimizeInDuties = v);
        Theme.Wrapped("It shrinks to its narrow bar. Press + to open it any time.", Theme.Muted);
    }

    internal static readonly (string Id, string Name)[] SidebarLists =
    {
        ("npc", "NPCs"), ("players", "Players"), ("monster", "Monsters"), ("hunt", "Hunt Marks"),
        ("fate", "FATEs"), ("quest", "Quests"), ("aether", "Crystals & Currents"), ("gathering", "Gathering"),
        ("sight", "Sightseeing"), ("favourites", "Favourites"), ("sets", "Saved sets"), ("shopping", "Shopping list"), ("bills", "Hunt bills"), ("societies", "Allied society quests"), ("log", "Hunting log"), ("fashion", "Fashion report"), ("treasure", "Treasure maps"), ("deliveries", "Custom deliveries"), ("relic", "Relic"), ("zones", "Other zones"), ("timers", "Timers"),
    };

    private void DrawAutomation()
    {
        Theme.Wrapped(Configuration.AutomationWarning, Theme.AccentText);
        Check("Turn on automation", config.AutomationOn, v => config.AutomationOn = v);
        Theme.Wrapped("Adds Farm, Gather, Fish, FATEs, repairs and hand-off. Walking to an NPC, monster, gathering or fishing spot works either way. Turning it off stops anything running. "
            + "Lists, map markers and timers work either way.", Theme.Muted);
    }

    public System.Action? CheckFashion { get; set; }

    private void DrawFashionSettings()
    {
        Check("Check for new Fashion Reports", config.FashionCheck, v => config.FashionCheck = v);
        Theme.Wrapped("Asks fashionreportxiv.com every 30 minutes.", Theme.Muted);
        if (config.FashionCheck && Theme.Button("Check now##fashionsettings"))
            CheckFashion?.Invoke();
        Check("Remind me in chat until it's done", config.FashionRemind, v => config.FashionRemind = v);
        if (config.FashionRemind)
            Number("Remind every", config.FashionRemindMinutes, 1, 240, "%d min", 30, v => config.FashionRemindMinutes = v);
        Theme.Wrapped("Or paste a report yourself, one \"Item name - 100\" per line. Clear it to use the site again.", Theme.Muted);
        var text = config.FashionText;
        if (ImGui.InputTextMultiline("##fashiontext", ref text, 20000, new Vector2(-1f, ImGui.GetFrameHeight() * 4f)))
        {
            config.FashionText = text;
            unsaved = true;
        }
    }

    public SeenMonsters? Seen { get; set; }
    private string instanceSaved = string.Empty;
    private (int Spots, int Zones) instanceCount;
    private long instanceCountAt;

    private void DrawInstanceSharing()
    {
        if (Seen == null)
            return;

        if (System.Environment.TickCount64 >= instanceCountAt)
        {
            instanceCount = Seen.InstanceCount();
            instanceCountAt = System.Environment.TickCount64 + 2000;
        }

        Theme.Wrapped("Lantern has no spawn list for instances, so it learns as you explore them. Send in what you've seen and the next version can show it to everyone.", Theme.Muted);
        Theme.Wrapped($"You have {instanceCount.Spots} spots from {instanceCount.Zones} instances.", Theme.Text);
        Theme.Wrapped("The file holds zones, monsters, positions and levels. Nothing about you, and nothing is sent for you.", Theme.Muted);
        ImGui.BeginDisabled(instanceCount.Spots == 0);
        if (Theme.Button("Save to a file##instances"))
        {
            var folder = System.Environment.GetFolderPath(System.Environment.SpecialFolder.DesktopDirectory);
            var file = System.IO.Path.Combine(folder, "lantern-instance-monsters.json");
            try
            {
                Seen.Export(file);
                instanceSaved = "Saved to your desktop as lantern-instance-monsters.json. Attach it in Discord.";
            }
            catch (System.Exception ex) when (ex is System.IO.IOException or System.UnauthorizedAccessException)
            {
                instanceSaved = $"Couldn't save it: {ex.Message}";
            }
        }

        ImGui.EndDisabled();
        ImGui.SameLine();
        if (Theme.Button("Open Discord##instances"))
            Dalamud.Utility.Util.OpenLink(Theme.DiscordUrl);
        if (instanceSaved.Length > 0)
            Theme.Wrapped(instanceSaved, Theme.AccentText);
    }

    private void DrawQuickButtons()
    {
        Theme.Wrapped("Switch one off to hide it. The settings button always stays.", Theme.Muted);
        void Shows(string label, string key) => Check(label, !config.HiddenQuick.Contains(key), v =>
        {
            if (v)
                config.HiddenQuick.Remove(key);
            else
                config.HiddenQuick.Add(key);
        });

        Shows("Teleport", "jump");
        Shows("Timers", "timers");
        Shows("Pixel self", "self");
        Shows("Tips and updates (?)", "tips");
        foreach (var button in config.QuickButtons)
            Shows($"{(button.Name.Length > 0 ? button.Name : button.Command)}##own{button.Id}", button.Id);
        Check("Add your own button (+)", config.QuickAdd, v => config.QuickAdd = v);
    }

    private void DrawFlashing()
    {
        Check("Flash the Toolbox bar for a new Fashion Report", config.FlashToolbox, v => config.FlashToolbox = v);
        Check("Flash the Fashion report count", config.FlashFashion, v => config.FlashFashion = v);
        Check("Flash when a treasure map can be gathered", config.FlashTreasure, v => config.FlashTreasure = v);
        Check("Flash while custom deliveries are left", config.FlashDeliveries, v => config.FlashDeliveries = v);
        Check("Flash timers that are nearly due", config.FlashTimers, v => config.FlashTimers = v);
        Check("Flash the ? button when there's an update", config.FlashUpdate, v => config.FlashUpdate = v);
    }

    private void DrawPlayerSettings()
    {
        var radius = config.PlayerRadius;
        if (Sliders.Int("Show within (yalms)##playerradius", ref radius, 0, 100, "%d", ImGui.GetFontSize() * 14f, out var set, 0))
            config.PlayerRadius = radius;
        if (set)
            Save();
        Theme.Wrapped("0 lists everyone the game has around you. A distance lists only those that close.", Theme.Muted);
        Check("Hide blacklisted players", config.HideBlacklisted, v => config.HideBlacklisted = v);
    }

    // Tooltips turned off by right-clicking them, each with a button to turn it back on.
    private void DrawHiddenTips()
    {
        Note("Right-click anything with a tooltip and choose Hide tooltip, or Show tooltip to bring it back. Where there is no menu, the choice shows in the sidebar.");
        if (config.HiddenTips.Count == 0)
        {
            Note("None are turned off.");
            return;
        }

        ImGui.Spacing();
        if (Theme.SmallButton("Turn them all back on"))
        {
            config.HiddenTips.Clear();
            Save();
            return;
        }

        foreach (var (key, words) in config.HiddenTips.ToList())
        {
            ImGui.PushID(key);
            if (Theme.SmallButton("Turn on"))
            {
                config.HiddenTips.Remove(key);
                Save();
            }

            ImGui.SameLine();
            var first = words.Split('\n')[0];
            Theme.Wrapped(first.Length > 90 ? $"{first[..90]}..." : first, Theme.Muted);
            ImGui.PopID();
        }
    }

    private void DrawLists()
    {
        Check("Also list the ones with nothing in them", config.ShowEmptyLists, v => config.ShowEmptyLists = v);
        Check("Show NPCs who aren't there", config.ShowFinishedNpcs, v => config.ShowFinishedNpcs = v);
        Check("Also list NPCs found only in map files", config.ListUnlistedNpcs, v => config.ListUnlistedNpcs = v);
        Check("Group what you haven't unlocked", config.GroupLocked, v => config.GroupLocked = v);
        Check("Group NPCs who take you places", config.GroupTravel, v => config.GroupTravel = v);
        Check("Box in an open list", config.BoxOpenLists, v => config.BoxOpenLists = v);
        Check("Show each list's usual icon on its rows", config.RowIcons, v => config.RowIcons = v);
        ImGui.Spacing();
        Note("Click to show or hide. Right-click to change the icon.");
        ListTiles("Main", SidebarLists.Where(l => !ToolboxRows.Contains(l.Id)));
        ListTiles("Toolbox", SidebarLists.Where(l => ToolboxRows.Contains(l.Id)));

        ImGui.Spacing();
        Check("Hide Crystals & Currents once all are found", config.HideFoundCrystals, v => config.HideFoundCrystals = v);
        Check("Sightseeing: only ones you can do now", config.SightsNowOnly, v => config.SightsNowOnly = v);
    }

    // The lists as tiles, lit while shown.
    private void ListTiles(string heading, IEnumerable<(string Id, string Name)> lists)
    {
        ImGui.Spacing();
        ImGui.TextColored(Theme.AccentText, heading);
        var gap = S(6);
        var room = Wide();
        var across = Math.Max(2, (int)((room + gap) / (S(96) + gap)));
        var wide = (room - (gap * (across - 1))) / across;
        var line = ImGui.GetTextLineHeight();
        var high = (line * 3f) + S(18);
        var index = 0;
        foreach (var (id, name) in lists)
        {
            if (index++ % across != 0)
                ImGui.SameLine(0f, gap);

            var shown = !config.HiddenLists.Contains(id);
            var from = ImGui.GetCursorScreenPos();
            var to = from + new Vector2(wide, high);
            if (ImGui.InvisibleButton($"##list{id}", new Vector2(wide, high)))
            {
                if (!config.HiddenLists.Remove(id))
                    config.HiddenLists.Add(id);
                log.Information("[Settings] The {0} list is now {1}.", name, shown ? "hidden" : "shown");
                Save();
            }

            var hovered = ImGui.IsItemHovered();
            if (hovered)
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (ImGui.BeginPopupContextItem($"##listmenu{id}"))
            {
                ImGui.TextColored(Theme.AccentText, name);
                ImGui.Separator();
                if (ImGui.MenuItem("Choose icon..."))
                {
                    var key = id;
                    Icons.PickFor(name, icon =>
                    {
                        config.SectionIcons[key] = icon;
                        log.Information("[Settings] The {0} list's icon is now {1}.", key, icon);
                        Save();
                    });
                }

                if (ImGui.MenuItem("Usual icon") && config.SectionIcons.Remove(id))
                    Save();
                Hint.MenuRow();
                ImGui.EndPopup();
            }

            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(from, to, ImGui.GetColorU32(shown ? Theme.Pink with { W = hovered ? 0.26f : 0.16f } : hovered ? Theme.GlassHover : Theme.Glass), S(8));
            draw.AddRect(from, to, ImGui.GetColorU32(Found(name) ? Theme.Pink : shown ? Theme.Pink with { W = 0.8f } : Theme.Border), S(8),
                ImDrawFlags.None, Found(name) ? S(2) : 1f);
            var ink = ImGui.GetColorU32(shown ? Theme.AccentText : Theme.Muted);
            Icons.SectionIcon(draw, new Vector2(from.X + (wide / 2f), from.Y + S(8) + (line / 2f)), line * 1.15f,
                config.SectionIcons.GetValueOrDefault(id), MapSidebarWindow.RowIcon(id, System.Array.Empty<EntityCategory>()), ink);

            // The name under it, on as many as two lines, each centred.
            var rows = new List<string> { string.Empty };
            foreach (var word in name.Split(' '))
            {
                var joined = rows[^1].Length == 0 ? word : $"{rows[^1]} {word}";
                if (rows[^1].Length > 0 && rows.Count < 2 && ImGui.CalcTextSize(joined).X > wide - S(8))
                    rows.Add(word);
                else
                    rows[^1] = joined;
            }

            draw.PushClipRect(from, to, true);
            for (var i = 0; i < rows.Count; i++)
            {
                var at = new Vector2(from.X + Math.Max(S(3), (wide - ImGui.CalcTextSize(rows[i]).X) / 2f), from.Y + (line * (i + 1)) + S(13));
                draw.AddText(at, ImGui.GetColorU32(shown ? ImGui.GetColorU32(ImGuiCol.Text) : ImGui.GetColorU32(Theme.Muted)), rows[i]);
            }

            draw.PopClipRect();
            if (hovered && ImGui.CalcTextSize(name).X > (wide - S(8)) * 2f)
                Hint.Text(name);
        }
    }

    private void DrawExtraTabs()
    {
        if (config.ExtraTabs.Count == 0)
            Note("No tabs yet.");

        ExtraTab? gone = null;
        foreach (var tab in config.ExtraTabs)
        {
            var name = tab.Name;
            ImGui.SetNextItemWidth(S(160));
            if (ImGui.InputText($"##tab{tab.Id}", ref name, 40) && name.Trim().Length > 0)
            {
                tab.Name = name;
                unsaved = true;
            }

            ImGui.SameLine();
            if (Theme.SmallButton($"Delete##tab{tab.Id}"))
                gone = tab;
        }

        if (gone != null)
        {
            config.ExtraTabs.Remove(gone);
            unsaved = true;
        }

        ImGui.BeginDisabled();
        if (Theme.SmallButton("Add tab##settingstab"))
        {
            config.ExtraTabs.Add(new ExtraTab { Id = System.Guid.NewGuid().ToString("N")[..8], Name = $"Tab {config.ExtraTabs.Count + 1}" });
            unsaved = true;
        }
        ImGui.EndDisabled();
    }

    private void DrawMap()
    {
        Check("Shade spawn areas", config.ShowZones, v => config.ShowZones = v);
        Check("Show ticked entries on the minimap", config.ShowOnMinimap, v => config.ShowOnMinimap = v);
        Check("Draw the route you're travelling", config.ShowRoute, v => config.ShowRoute = v);
        Check("Mark crystals and currents you haven't got yet", config.AutoTickAether, v => config.AutoTickAether = v);
        Check("Show FATE monsters", config.ShowAllMonsters, v => config.ShowAllMonsters = v);
    }

    private static readonly Vector4 Black = new(0f, 0f, 0f, 1f);
    private static readonly Vector4 Green = new(0.44f, 0.82f, 0.55f, 1f);
    private static readonly Vector4 Gold = new(0.95f, 0.76f, 0.31f, 1f);
    private static readonly Vector4 Plum = new(0.23f, 0.17f, 0.39f, 1f);

    private Vector2 titleAt;

    // One drawn as the map will, then a box for each part of it with a small picture of which part that is.
    private void DrawRespawn()
    {
        var usual = new Configuration();

        // The on/off switch sits at the far end of the title.
        var below = ImGui.GetCursorScreenPos();
        var width = S(36);
        ImGui.SetCursorScreenPos(new Vector2(below.X + Wide() - width, titleAt.Y));
        Switch("Respawn timers (map, list and panel)", config.ShowRespawnRing, v => config.ShowRespawnRing = v);
        ImGui.SetCursorScreenPos(below);

        if (config.ShowRespawnRing)
        {
            var tall = (S(10) * config.RingSize / 100f) + (config.RingCountdown ? ImGui.GetFontSize() * 0.9f * config.RingText / 100f : 0f);
            RingPreview(new Vector2(Wide(), Math.Max(S(64), tall + S(20))));
        }
        else
        {
            Note("Turn this on to show when killed monsters come back.");
        }

        // Its usual card is about hunting, which isn't there with automation off.
        if (config.NoAutomation)
            Number("Untimed monster dot returns after", config.RespawnSeconds, 15, 600, "%d s", usual.RespawnSeconds, v => config.RespawnSeconds = v);
        if (!config.ShowRespawnRing)
            return;

        RingParts();
    }

    /// <summary>The ring's settings again, for the right-click menus.</summary>
    public void RingMenu()
    {
        // A menu sizes itself to what's in it, so it needs telling how wide to be.
        ImGui.Dummy(new Vector2(S(340), 0f));
        Check("Respawn timers (map, list and panel)", config.ShowRespawnRing, v => config.ShowRespawnRing = v);
        if (config.ShowRespawnRing)
        {
            var tall = (S(10) * config.RingSize / 100f) + (config.RingCountdown ? ImGui.GetFontSize() * 0.9f * config.RingText / 100f : 0f);
            Looks.BeginPreview();
            RingPreview(new Vector2(Looks.PreviewRoom, Math.Max(S(64), tall + S(20))));
            Looks.EndPreview();
            RingParts();
        }

        ImGui.Separator();
        if (Theme.Button("Reset to default##ringfoot"))
        {
            var fresh = new Configuration();
            foreach (var setting in typeof(Configuration).GetProperties())
            {
                if (setting.CanWrite && setting.Name.StartsWith("Ring", StringComparison.Ordinal))
                    setting.SetValue(config, setting.GetValue(fresh));
            }

            Save();
        }

        ImGui.SameLine();
        if (Theme.Button("Close##ringfoot"))
            ImGui.CloseCurrentPopup();

        if (unsaved && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            Save();
    }

    private void RingParts()
    {
        var usual = new Configuration();
        Part("ring", "Ring", "the circle that fills up", PartPicture.Ring,
            () => Switch("Ring around the spot", config.RingShow, v => config.RingShow = v),
            !config.RingShow ? null : () =>
        {
            Number("Size##ring", config.RingSize, 50, 300, "%d%%", usual.RingSize, v => config.RingSize = v);
            Number("Thickness##ring", config.RingThickness, 1, 8, "%d", usual.RingThickness, v => config.RingThickness = v);
            Swatches("Colour##ring", "ringcolour", config.RingColor, v => config.RingColor = v, "Monster's", Theme.Pink,
                Theme.Pink, Vector4.One, Green, Gold);
        });

        Part("countdown", "Countdown", "the time written under it", PartPicture.Countdown,
            () => Switch("Countdown under the ring", config.RingCountdown, v => config.RingCountdown = v),
            !config.RingCountdown ? null : () =>
            {
                Number("Size##countdown", config.RingText, 60, 250, "%d%%", usual.RingText, v => config.RingText = v);
                Swatches("Colour##countdown", "textcolour", config.RingTextColor ?? Vector4.One, v => config.RingTextColor = v, null,
                    Vector4.One, Vector4.One, Theme.Pink, Green, Gold, Black);
            });
        if (!config.RingCountdown)
            return;

        Part("outline", "Countdown outline", "the edge around the numbers", PartPicture.Outline,
            () => Switch("Outline around the numbers", config.RingTextBorder > 0, v => config.RingTextBorder = v ? usual.RingTextBorder : 0),
            config.RingTextBorder <= 0 ? null : () =>
        {
            Number("Thickness##outline", config.RingTextBorder, 1, 6, "%d", usual.RingTextBorder,
                v => config.RingTextBorder = v);
            Swatches("Colour##outline", "bordercolour", config.RingTextBorderColor ?? Black, v => config.RingTextBorderColor = v, null,
                Black, Black, Vector4.One, Theme.Pink, Plum);
        });
    }

    private enum PartPicture
    {
        Ring,
        Countdown,
        Outline,
    }

    // A box with a shaded title: a picture of the part, its name, what it is, and a switch where it can be turned off.
    private void Part(string id, string name, string what, PartPicture picture, System.Action? toggle, System.Action? body)
    {
        var pad = S(10);
        ImGui.Dummy(new Vector2(0, S(4)));
        var start = ImGui.GetCursorScreenPos();
        var line = ImGui.GetTextLineHeight();
        var head = Math.Max((line * 2f) + S(10), S(42));
        // Never narrower than its own title and switch, however little room a menu says it has.
        var width = Math.Max(Wide(), Math.Max(ImGui.CalcTextSize(name).X, ImGui.CalcTextSize(what).X) + S(130));
        var draw = ImGui.GetWindowDrawList();
        var key = ImGui.GetID($"##box{id}");
        if (body != null && partHigh.TryGetValue(key, out var last) && last > head)
            draw.AddRectFilled(start, start + new Vector2(width, last), ImGui.GetColorU32(Looks.Card), S(8));
        draw.AddRectFilled(start, start + new Vector2(width, head), ImGui.GetColorU32(Looks.CardHead), S(8),
            body == null ? ImDrawFlags.RoundCornersAll : ImDrawFlags.RoundCornersTop);

        var box = start + new Vector2(pad, (head - S(30)) / 2f);
        var middle = box + new Vector2(S(22), S(15));
        draw.AddRectFilled(box, box + new Vector2(S(44), S(30)), ImGui.GetColorU32(Theme.Field), S(6));
        if (picture == PartPicture.Ring)
        {
            draw.AddCircle(middle, S(8), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.65f)), 24, S(5));
            var top = -MathF.PI / 2f;
            draw.PathArcTo(middle, S(8), top, top + (MathF.PI * 1.4f), 24);
            draw.PathStroke(ImGui.GetColorU32(Theme.Pink), ImDrawFlags.None, S(3));
        }
        else
        {
            var at = middle - (ImGui.CalcTextSize("1:27") / 2f);
            if (picture == PartPicture.Outline)
            {
                // Only the edge is lit: that is the part this box changes.
                foreach (var (x, y) in new[] { (-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1) })
                    draw.AddText(at + (new Vector2(x, y) * S(1.5f)), ImGui.GetColorU32(Theme.Pink), "1:27");
                draw.AddText(at, ImGui.GetColorU32(Theme.Field), "1:27");
            }
            else
            {
                draw.AddText(at, ImGui.GetColorU32(Vector4.One), "1:27");
            }
        }

        var words = new Vector2(box.X + S(54), start.Y + ((head - (line * 2f)) / 2f));
        draw.AddText(words, ImGui.GetColorU32(Found(name) ? Theme.Pink : Theme.Text), name);
        draw.AddText(words + new Vector2(0f, line), ImGui.GetColorU32(Theme.Muted), what);

        if (toggle != null)
        {
            ImGui.SetCursorScreenPos(new Vector2(start.X + width - S(36) - pad, start.Y + ((head - ImGui.GetFrameHeight()) / 2f)));
            toggle();
        }

        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, head));
        if (body != null)
        {
            ImGui.Indent(pad);
            if (ImGui.BeginTable($"##part{id}", 1, ImGuiTableFlags.None, new Vector2(width - (pad * 2f), 0f)))
            {
                ImGui.TableNextColumn();
                body();
                ImGui.EndTable();
            }

            ImGui.Unindent(pad);
            ImGui.Dummy(new Vector2(0, S(2)));
        }

        partHigh[key] = ImGui.GetCursorScreenPos().Y - start.Y;
        ImGui.GetWindowDrawList().AddRect(start, new Vector2(start.X + width, ImGui.GetCursorScreenPos().Y),
            ImGui.GetColorU32(Theme.Border), S(8));
    }

    private readonly Dictionary<uint, float> partHigh = new();

    // A row of colours, lined up with the bars above: a few to click, and a rainbow one that opens the full picker.
    // "none" is the word for no colour of its own, where there is such a thing.
    private void Swatches(string label, string id, Vector4? current, System.Action<Vector4?> set, string? none, Vector4 starts,
        params Vector4[] choices)
    {
        var size = S(18);
        var gap = S(7);
        var room = Wide();
        var left = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Found(label) ? Theme.Pink : Theme.Muted, label.Split("##")[0]);
        ImGui.SameLine();
        ImGui.SetCursorPosX(left + room - Math.Min(S(230), room * 0.58f));
        var draw = ImGui.GetWindowDrawList();

        void Picked(Vector4? to)
        {
            set(to);
            unsaved = true;
        }

        if (none != null)
        {
            var from = ImGui.GetCursorScreenPos();
            var box = new Vector2(ImGui.CalcTextSize(none).X + S(14), size);
            if (ImGui.InvisibleButton($"##none{id}", box))
                Picked(null);
            draw.AddRect(from, from + box, ImGui.GetColorU32(current == null ? Theme.Pink : Theme.Border), size / 2f,
                ImDrawFlags.None, current == null ? S(2) : 1f);
            draw.AddText(from + ((box - ImGui.CalcTextSize(none)) / 2f), ImGui.GetColorU32(ImGuiCol.Text), none);
            ImGui.SameLine(0, gap);
        }

        var listed = false;
        for (var i = 0; i < choices.Length; i++)
        {
            var from = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"##{id}{i}", new Vector2(size)))
                Picked(choices[i]);
            var centre = from + new Vector2(size / 2f);
            var on = current == choices[i];
            listed |= on;
            draw.AddCircleFilled(centre, size / 2f, ImGui.GetColorU32(choices[i]), 24);
            draw.AddCircle(centre, (size / 2f) + (on ? S(2) : 0f), ImGui.GetColorU32(on ? Theme.Pink : Theme.Border), 24, on ? S(2) : 1f);
            ImGui.SameLine(0, gap);
        }

        var at = ImGui.GetCursorScreenPos();
        if (ImGui.InvisibleButton($"##more{id}", new Vector2(size)))
            ImGui.OpenPopup($"##pick{id}");
        if (ImGui.IsItemHovered())
            Hint.Text("Any colour");
        var middle = at + new Vector2(size / 2f);
        for (var i = 0; i < 12; i++)
        {
            float r = 0f, g = 0f, b = 0f;
            ImGui.ColorConvertHSVtoRGB(i / 12f, 0.8f, 1f, ref r, ref g, ref b);
            draw.PathLineTo(middle);
            draw.PathArcTo(middle, size / 2f, MathF.PI * 2f * i / 12f, MathF.PI * 2f * (i + 1) / 12f, 4);
            draw.PathFillConvex(ImGui.GetColorU32(new Vector4(r, g, b, 1f)));
        }

        // Ringed when the colour in use is one of your own.
        var custom = current != null && !listed;
        draw.AddCircle(middle, (size / 2f) + (custom ? S(2) : 0f), ImGui.GetColorU32(custom ? Theme.Pink : Theme.Border), 24, custom ? S(2) : 1f);

        if (ImGui.BeginPopup($"##pick{id}"))
        {
            var colour = current ?? starts;
            if (ImGui.ColorPicker4($"##picker{id}", ref colour, ImGuiColorEditFlags.NoAlpha | ImGuiColorEditFlags.NoSidePreview))
                Picked(colour);
            Hint.MenuRow();
            ImGui.EndPopup();
        }
    }

    // Part way through a wait, as the map would draw it.
    private void RingPreview(Vector2 size)
    {
        var at = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(at, at + size, ImGui.GetColorU32(Theme.Field), S(8));
        draw.PushClipRect(at, at + size, true);
        var radius = S(5) * config.RingSize / 100f;
        var under = config.RingCountdown ? ImGui.GetFontSize() * 0.9f * config.RingText / 100f : 0f;
        var centre = at + new Vector2(size.X / 2f, ((size.Y - ((radius * 2f) + under)) / 2f) + radius);
        var thick = S(config.RingThickness);
        if (config.RingShow)
        {
            draw.AddCircle(centre, radius, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.65f)), 32, thick + 2f);
            var top = -MathF.PI / 2f;
            draw.PathArcTo(centre, radius, top, top + (MathF.PI * 1.3f), 32);
            draw.PathStroke(ImGui.GetColorU32(config.RingColor ?? Theme.Pink), ImDrawFlags.None, thick);
        }

        if (config.RingCountdown)
        {
            var text = "1:27";
            var font = ImGui.GetFont();
            var tall = ImGui.GetFontSize() * 0.9f * config.RingText / 100f;
            var wide = ImGui.CalcTextSize(text).X * tall / ImGui.GetFontSize();
            var where = new Vector2(centre.X - (wide / 2f), centre.Y + radius + S(2));
            var edge = ImGui.GetColorU32(config.RingTextBorderColor ?? new Vector4(0f, 0f, 0f, 1f));
            float border = config.RingTextBorder;
            if (border > 0f)
                foreach (var (x, y) in new[] { (-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1) })
                    draw.AddText(font, tall, where + (new Vector2(x, y) * border), edge, text);
            draw.AddText(font, tall, where, ImGui.GetColorU32(config.RingTextColor ?? Vector4.One), text);
        }

        draw.PopClipRect();
        ImGui.Dummy(size);
    }

    private void DrawOrderColours()
    {
        Check("A different colour for each ticked entry", config.ColorByOrder, v => config.ColorByOrder = v);
        if (!config.ColorByOrder)
            return;

        Looks.Section("Ticked colours", "one for each entry, in the order ticked", "dot");
        string[] places = { "1st", "2nd", "3rd", "4th", "5th", "6th", "7th", "8th" };
        if (ImGui.BeginTable("##ordercolours", 2))
        {
            for (var i = 0; i < config.OrderColors.Length && i < places.Length; i++)
            {
                ImGui.TableNextColumn();
                var colour = config.OrderColors[i];
                if (ImGui.ColorEdit4($"{places[i]} ticked", ref colour, ImGuiColorEditFlags.NoInputs))
                {
                    config.OrderColors[i] = colour;
                    unsaved = true;
                }
            }

            ImGui.EndTable();
        }

        if (Theme.Button("Reset colours##order"))
        {
            config.OrderColors = Configuration.DefaultOrderColors();
            Save();
        }

        Note("A colour you gave an entry yourself still wins. After the 8th they start over. Mining, botany and fishing keep to their own shades.");
        Looks.End();
    }

    private void DrawPanel()
    {
        Check("Show Lantern on the map", config.ShowStatusPanel, v => config.ShowStatusPanel = v);
        if (!config.ShowStatusPanel)
        {
            Note("Its buttons show in the list instead.");
            return;
        }

        Note("What it lists (also in its right-click menu, under Show):");
        PanelShows?.Invoke();

        var corner = (int)config.StatusCorner;
        if (Choice("Corner of the map", ref corner, "Upper left\0Upper right\0Lower right\0Lower left\0"))
        {
            config.StatusCorner = (MapCorner)corner;
            Save();
        }

        Number("Menu width", config.StatusWidth, 140, 500, "%d", new Configuration().StatusWidth, v => config.StatusWidth = v);
        Number("Menu text size", config.StatusTextSize, 70, 200, "%d%%", new Configuration().StatusTextSize, v => config.StatusTextSize = v);
        Check(config.NoAutomation ? "Show this session" : "Show the farm goal and session", config.StatusExpanded, v => config.StatusExpanded = v);
        if (Theme.Button("Reset menu colours"))
        {
            config.StatusBack = config.StatusText = config.StatusAccent = null;
            config.PanelEdge = config.TextEdge = config.TimerEdge = null;
            config.PanelEdgeWidth = config.TextEdgeWidth = config.TimerEdgeWidth = 0f;
            Save();
        }

        Note("Right-click Lantern on the map to change its colours.");
    }

    private void DrawTravel()
    {
        var walker = config.WalkWithRealm ? 1 : 0;
        if (Choice("Walk with", ref walker, "vnavmesh\0MappingTheRealm\0"))
        {
            config.WalkWithRealm = walker == 1;
            Save();
        }

        Note("If only one of them is loaded, that one is used.");
        Check("Mount up for longer trips", config.UseMount, v => config.UseMount = v);
        if (config.UseMount)
            Number("Ride trips longer than", config.MountDistance, 0, 500, "%d yalms", new Configuration().MountDistance, v => config.MountDistance = v);
        Check("Wait while you move or use something", config.YieldToPlayer, v => config.YieldToPlayer = v);
        if (config.YieldToPlayer)
            Number("Carry on after you stop for", config.YieldSeconds, 1, 30, "%d seconds", new Configuration().YieldSeconds, v => config.YieldSeconds = v);

    }

    /// <summary>The fighting classes there is a gearset for.</summary>
    public System.Func<System.Collections.Generic.List<(uint Id, string Name)>>? Jobs { get; set; }

    private void DrawFarmJob()
    {
        var jobs = Jobs?.Invoke() ?? new();
        var picked = jobs.FindIndex(j => j.Id == config.FarmJob) + 1;
        // A chosen class whose gearset has gone is still shown as chosen.
        var missing = picked == 0 && config.FarmJob != 0;
        var options = "Current class\0" + string.Concat(jobs.Select(j => j.Name + "\0")) + (missing ? "No gearset for the chosen class\0" : string.Empty);
        if (missing)
            picked = jobs.Count + 1;
        if (Choice("Fight as", ref picked, options) && picked <= jobs.Count)
        {
            config.FarmJob = picked == 0 ? 0 : jobs[picked - 1].Id;
            log.Information("[Settings] Farm fights as class {0} (0 is the current one).", config.FarmJob);
            Save();
        }

        Note("Farm puts on that class's highest item level gearset before it starts.");
    }

    private void DrawCombat()
    {
        DrawFarmJob();
        Number("Rest below this health", config.LowHealth, 0, 90, config.LowHealth == 0 ? "Off" : "%d%%", new Configuration().LowHealth, v => config.LowHealth = v);
        Note("Farm stops pulling new monsters until you recover. It still fights back.");
    }

    private void DrawHunting()
    {
        Number("Chase distance", config.ChaseDistance, 15, 100, "%d yalms", new Configuration().ChaseDistance, v => config.ChaseDistance = v);
        Number("Look around empty camps", config.LookSeconds, 0, 20, "up to %d s", new Configuration().LookSeconds, v => config.LookSeconds = v);
        Number("Kills per favourite", config.FavouriteKills, 1, 999, "%d", new Configuration().FavouriteKills, v => config.FavouriteKills = v);
        Number("Untimed monster dot returns after", config.RespawnSeconds, 15, 600, "%d s", new Configuration().RespawnSeconds, v => config.RespawnSeconds = v);
        Note("Lantern times each monster when you stay near where it died, and shows a countdown once it has. Hunt marks go by their rank.");
    }

    private static readonly (uint Icon, string Name)[] FateKinds =
    {
        (60501, "Slay"), (60502, "Boss"), (60503, "Pick up"), (60504, "Defend"), (60505, "Escort"),
    };

    private void DrawFates()
    {
        Note("When chaining, take on:");
        foreach (var (icon, name) in FateKinds)
        {
            Check($"{name} FATEs", !config.SkipFateKinds.Contains(icon), on =>
            {
                if (on)
                    config.SkipFateKinds.Remove(icon);
                else
                    config.SkipFateKinds.Add(icon);
            });
        }

        Check("Bonus experience FATEs first", config.PreferBonusFates, v => config.PreferBonusFates = v);
        Check("Go back to where you started while waiting", config.ReturnWhenWaiting, v => config.ReturnWhenWaiting = v);
        Number("Stop at level", config.StopAtLevel, 0, 100, config.StopAtLevel == 0 ? "Off" : "%d", new Configuration().StopAtLevel, v => config.StopAtLevel = v);
        Number("Stop after FATEs", config.StopAfterFates, 0, 200, config.StopAfterFates == 0 ? "Off" : "%d", new Configuration().StopAfterFates, v => config.StopAfterFates = v);
        Number("Stop after", config.StopAfterMinutes, 0, 480, config.StopAfterMinutes == 0 ? "Off" : "%d min", new Configuration().StopAfterMinutes, v => config.StopAfterMinutes = v);
        Number("Stop at gemstones held", config.StopAtGems, 0, 1500, config.StopAtGems == 0 ? "Off" : "%d", new Configuration().StopAtGems, v => config.StopAtGems = v);
        if (config.SkipFateNames.Count > 0)
            Note("Skipped by name (click to take back):");
        foreach (var name in config.SkipFateNames.ToList())
        {
            if (!ImGui.Selectable($"{name}##skip"))
                continue;

            config.SkipFateNames.Remove(name);
            Save();
        }
    }

    /// <summary>Settings codes and the bug report; set up by the plugin.</summary>
    public Extras? Extras { get; set; }

    /// <summary>Sends problem reports; set up by the plugin.</summary>
    public Reporter? Reporter { get; set; }
    private string code = string.Empty;
    private string shareNote = string.Empty;

    private static readonly string[] RunKinds = { "All", "Hunting", "Gathering", "Fishing", "FATEs", "Other" };
    private int runKind;
    private string runFind = string.Empty;
    private bool runsSure;

    private void DrawHistory()
    {
        if (config.RunHistory.Count == 0)
        {
            Note("No finished runs yet. Runs over 10 seconds are kept.");
            return;
        }

        Choice("Show", ref runKind, string.Join('\0', RunKinds) + "\0");
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##findrun", "Search runs (item, day, time)...", ref runFind, 60);
        Theme.ClearBox(ref runFind);

        RunRecord? gone = null;
        var shown = 0;
        for (var i = 0; i < config.RunHistory.Count; i++)
        {
            var run = config.RunHistory[i];
            var line = $"{run.At:ddd HH:mm}  {run.Summary}";
            if (runKind > 0 && KindOf(run) != RunKinds[runKind]
                || runFind.Length > 0 && !line.Contains(runFind, StringComparison.OrdinalIgnoreCase))
                continue;

            shown++;
            if (Theme.SmallButton($"\u00d7##run{i}"))
                gone = run;
            if (ImGui.IsItemHovered())
                Hint.Text("Delete this run");
            ImGui.SameLine();
            ImGui.TextWrapped(line);
        }

        if (shown == 0)
            Note("No runs match.");

        if (gone != null)
        {
            config.RunHistory.Remove(gone);
            Save();
        }

        // Asked twice, as there's no getting them back.
        if (Theme.Button(runsSure ? "Yes, delete every run##runs" : "Delete all##runs"))
        {
            if (runsSure)
            {
                log.Information("[Settings] Deleted all {0} past runs.", config.RunHistory.Count);
                config.RunHistory.Clear();
                Save();
            }

            runsSure = !runsSure;
        }

        if (!runsSure)
            return;

        ImGui.SameLine();
        if (Theme.Button("Keep them##runs"))
            runsSure = false;
    }

    // Runs from before the kind was kept are told apart only where their line says.
    private static string KindOf(RunRecord run) => run.Kind.Length > 0 ? run.Kind
        : run.Summary.Contains(" FATEs", StringComparison.Ordinal) ? "FATEs"
        : run.Summary.Contains("\u00b7 0 kills", StringComparison.Ordinal) ? "Other" : "Hunting";

    private void DrawShare()
    {
        if (Extras == null)
            return;

        if (Theme.Button("Copy settings code"))
        {
            ImGui.SetClipboardText(Extras.Export());
            shareNote = "Copied. Chat commands and your webhook are left out.";
        }

        ImGui.InputTextWithHint("##settingscode", "Paste a settings code", ref code, 100_000);
        if (Theme.Button("Import (replaces your settings)") && code.Length > 0)
        {
            shareNote = Extras.Import(code);
            code = string.Empty;
        }

        ImGui.Spacing();
        if (Theme.Button("Copy bug report"))
        {
            ImGui.SetClipboardText(Extras.Report());
            shareNote = "Copied Lantern's recent log lines. Read them over before you post them.";
        }

        if (shareNote.Length > 0)
            ImGui.TextWrapped(shareNote);

        if (Reporter == null || !Reporter.Available)
            return;

        ImGui.Spacing();
        Note("Lantern counts installs with a random ID.");
        Check("Send problem reports to the developer", config.SendReports, v => config.SendReports = v);
        Note("When Lantern logs a warning or error, sends it with the lines before it and the version. Character, player and world names and your Free Company tag are taken out first.");

        ImGui.Spacing();
        if (Reporter.HasProblem)
        {
            ImGui.TextColored(Theme.Muted, "Lantern logged a problem. Say what happened. Leave names out.");
            ImGui.InputTextMultiline("##bug", ref bug, 300, new System.Numerics.Vector2(-1f, ImGui.GetTextLineHeight() * 4f));
            // No description, no report: only real problems are wanted.
            var ready = bug.Trim().Length >= 15 && Reporter.Note != "Sending...";
            ImGui.BeginDisabled(!ready);
            if (Theme.Button("Send bug report"))
                Reporter.SendNow(bug);

            ImGui.EndDisabled();
        }
        else
            Note("A bug report can be sent once Lantern has logged a warning or error.");

        if (Reporter.Note.Length > 0)
            ImGui.TextWrapped(Reporter.Note);

        ImGui.Spacing();
        Check("NPC logging", config.SendNpcNotes, v => config.SendNpcNotes = v);
        Note("Helps with fixing the NPC lists: sends notes on which NPCs were or weren't where expected, with their zones and your quest steps. Character, player and world names and your Free Company tag are taken out first.");
    }

    private string bug = string.Empty;

    /// <summary>Draws the sky card's options; the sidebar owns them.</summary>
    public Action? SkyCardOptions { get; set; }
    public Action? PanelShows { get; set; }

    /// <summary>Draws the alarms; the sidebar owns them.</summary>
    public Action? Alarms { get; set; }

    public Action? TimerWarnings { get; set; }

    private void DrawCare()
    {
        Check("Stop Farm and Gather when your bags are full", config.StopWhenBagsFull, v => config.StopWhenBagsFull = v);
        Number("Stop when gear falls below", config.GearStopPercent, 0, 90, config.GearStopPercent == 0 ? "Off" : "%d%%", new Configuration().GearStopPercent, v => config.GearStopPercent = v);
        var food = (int)config.FoodItem;
        ImGui.TextColored(Theme.Muted, "Food to eat during runs (item id, 0 is none)");
        if (ImGui.InputInt("##food", ref food))
        {
            config.FoodItem = (uint)Math.Max(food, 0);
            unsaved = true;
        }

        if (config.FoodItem != 0)
            Note(FoodName?.Invoke(config.FoodItem) ?? string.Empty);
    }

    /// <summary>An item's name; set up by the plugin.</summary>
    public System.Func<uint, string>? FoodName { get; set; }

    private void DrawRunAlerts()
    {
        Check("Sound when someone sends you a tell", config.TellSound, v => config.TellSound = v);
        // Runs are what automation does.
        if (config.NoAutomation)
            return;

        Check("Sound when a run ends or gets stuck", config.RunSound, v => config.RunSound = v);
        Field("Discord webhook for finished runs", "##webhook", config.DiscordWebhook, v => config.DiscordWebhook = v);
        Note("Paste your own webhook. It is kept on this computer and left out of settings codes.");
    }

    private void DrawGathering()
    {
        Number("Starting amount", config.GatherAmount, 1, 999, "%d", new Configuration().GatherAmount, v => config.GatherAmount = v);
        Number("Give up after", config.GatherMisses, 2, 30, "%d nodes", new Configuration().GatherMisses, v => config.GatherMisses = v);
        Note("Gather gives up after this many nodes in a row without the item you picked.");
        Check("Stop gathering when your bags are full", config.StopWhenBagsFull, v => config.StopWhenBagsFull = v);

        ImGui.Dummy(new Vector2(0, S(6)));
        ImGui.TextColored(Theme.AccentText, "Gathering skills");
        DrawGatherSkills();

        ImGui.Dummy(new Vector2(0, S(6)));
        ImGui.TextColored(Theme.AccentText, "Cordials");
        DrawCordials();
    }

    private void DrawCordials()
    {
        Check("Drink cordials while gathering", config.GatherCordials, v => config.GatherCordials = v);
        Note("Uses up cordials from your bags. One is only drunk when all of what it gives back fits.");
        if (!config.GatherCordials)
            return;

        foreach (var (id, label) in new (uint, string)[] { (12669, "Hi-Cordial (400 GP)"), (6141, "Cordial (300 GP)"), (16911, "Watered Cordial (150 GP)") })
        {
            Check(label, !config.GatherCordialSkip.Contains(id), v =>
            {
                if (v)
                    config.GatherCordialSkip.Remove(id);
                else
                    config.GatherCordialSkip.Add(id);
            });
        }

        // Neither can pass the other.
        Number("Minimum GP", config.GatherCordialMin, 0, 2000, "%d GP", 0, v => config.GatherCordialMin = Math.Min(v, config.GatherCordialMax));
        Number("Maximum GP", config.GatherCordialMax, 0, 2000, "%d GP", 2000, v => config.GatherCordialMax = Math.Max(v, config.GatherCordialMin));
        Note("A cordial is only drunk while your GP is between these two.");
    }

    private void DrawGatherSkills()
    {
        Check("Use gathering skills", config.GatherSkills, v => config.GatherSkills = v);
        Note("Picks skills by what you have learned, your GP and the chance shown: reveals hidden items, raises the chance, "
            + "adds yield and attempts, and works collectables. For Lantern's own gathering, not a hand-off.");
        if (!config.GatherSkills)
            return;

        Number("Collectability", config.GatherCollectability, 0, 1000, "%d", 0, v => config.GatherCollectability = v);
        Note("0 aims for the best: the top reward mark, or the maximum for items you reduce.");
    }

    private void DrawHandoff()
    {
        var combat = (int)config.Combat;
        if (Choice("Combat plugin", ref combat, "Rotation Solver\0BossMod\0Wrath Combo\0Custom commands\0None (basic attack only)\0"))
        {
            config.Combat = (CombatPlugin)combat;
            Save();
        }

        if (config.Combat == CombatPlugin.Custom)
        {
            Field("Command to turn it on", "##combatstart", config.CombatStartCommand, v => config.CombatStartCommand = v);
            Field("Command to turn it off", "##combatstop", config.CombatStopCommand, v => config.CombatStopCommand = v);
        }

        Check("Keep today's hunt bills (turns off Henchman's discard)", config.KeepTodaysBills, v => config.KeepTodaysBills = v);
        Check("Pick a hand-off up again after Lantern reloads", config.PickUpHandoff, v => config.PickUpHandoff = v);
        Check("Show plugin on/off messages in chat", config.ShowPluginMessages, v => config.ShowPluginMessages = v);
        Check("Turn plugins on and off as their task needs them", config.AutoTogglePlugins, v => config.AutoTogglePlugins = v);
        if (config.AutoTogglePlugins)
        {
            Check("Don't turn off plugins that were already on before the task", config.RememberPluginState,
                v => config.RememberPluginState = v);
            Number("Finished after doing nothing for", config.AutoToggleIdleMinutes, 1, 30, "%d min", new Configuration().AutoToggleIdleMinutes, v => config.AutoToggleIdleMinutes = v);
            Note(config.RememberPluginState
                ? "A plugin that was off is turned on for the job, then off again when you press Stop, start another job, "
                  + "or it sits idle that long. One that was already on is never turned off."
                : "The plugin used is turned off after the job, even if it was already on before.");
        }

        ImGui.Dummy(new Vector2(0, S(6)));
        Order("Hunting (Farm)", Handoff.Hunting, config.HuntOrder, config.HuntCommand, v => config.HuntCommand = v);
        Order("Gathering", Handoff.Gathering, config.GatherOrder, config.GatherCommand, v => config.GatherCommand = v);
        Note("The gathering skill and cordial settings are for Lantern's own gathering, not a hand-off.");
        Order("Fishing", Handoff.Fishing, config.FishOrder, config.FishCommand, v => config.FishCommand = v,
            Handoff.FishingOrder(config.FishOrder).Count > 0 ? "WahTools Fishing does it" : null);
        Note("WahTools also buys missing bait, while its own \"Buy missing bait\" option is on.");
        DrawQuestChoice();
        Note("Choices are tried from the top. The next one is used if a plugin isn't loaded, doesn't know the command, "
             + "or your character hasn't started within 15 seconds. /lantern stop stops it. The favourites queue always uses Lantern.");
    }

    private static readonly (string Id, string Label)[] QuestChoices =
    {
        ("questionable", "Questionable"), ("custom", "Custom command"), ("", "Nothing: only walk me there"),
    };

    private void DrawQuestChoice()
    {
        ImGui.TextColored(Theme.AccentText, "Quests to be done with");
        var chosen = QuestChoices.FirstOrDefault(c => c.Id == config.QuestPlugin).Label ?? QuestChoices[0].Label;
        ImGui.SetNextItemWidth(-1f);
        if (Chevrons.BeginCombo("##questplugin", chosen))
        {
            foreach (var (id, label) in QuestChoices)
            {
                if (!ImGui.Selectable(label, id == config.QuestPlugin))
                    continue;

                config.QuestPlugin = id;
                log.Information("[Settings] Quests done with: {0}.", label);
                Save();
            }

            ImGui.EndCombo();
        }

        if (config.QuestPlugin == "questionable"
            && !Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == "Questionable" && p.IsLoaded))
            Note("Questionable isn't loaded, so there's no play button until it is.");

        if (config.QuestPlugin != "custom")
            return;

        var command = config.QuestCommand;
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputTextWithHint("##questcommand", "/command {quest}", ref command, 128))
        {
            config.QuestCommand = command;
            Save();
        }

        Note("{quest} becomes the quest's name.");
    }

    private void Order(string label, HandoffTarget[] targets, List<string> order, string command, System.Action<string> setCommand,
        string? whenEmpty = null)
    {
        ImGui.TextColored(Theme.AccentText, label);
        // The dropdown holds the whole list: the ones in use at the top, in the order they're tried.
        var preview = order.Count == 0
            ? whenEmpty ?? "Will-o-Lantern does it"
            : string.Join(", then ", order.Select(id => Handoff.Find(targets, id).Label));
        ImGui.SetNextItemWidth(-1f);
        if (Chevrons.BeginCombo($"##order{label}", preview, ImGuiComboFlags.HeightLargest))
        {
            var side = ImGui.GetFrameHeight();
            for (var i = 0; i < order.Count; i++)
            {
                var target = Handoff.Find(targets, order[i]);
                if (Theme.IconCircle($"##up{label}{i}", FontAwesomeIcon.ArrowUp, i > 0 ? Theme.Text : Theme.Muted, side) && i > 0)
                {
                    Move(label, order, i, i - 1);
                    break;
                }

                ImGui.SameLine(0, S(3));
                if (Theme.IconCircle($"##down{label}{i}", FontAwesomeIcon.ArrowDown, i < order.Count - 1 ? Theme.Text : Theme.Muted, side)
                    && i < order.Count - 1)
                {
                    Move(label, order, i, i + 1);
                    break;
                }

                ImGui.SameLine(0, S(3));
                if (Theme.IconCircle($"##drop{label}{i}", FontAwesomeIcon.Times, Theme.Text, side))
                {
                    order.RemoveAt(i);
                    log.Information("[Settings] {0}: removed {1}.", label, target.Label);
                    Save();
                    break;
                }

                Named(target, $"{i + 1}. {target.Label}");
            }

            var unused = targets.Where(t => !order.Contains(t.Id)).ToList();
            if (order.Count > 0 && unused.Count > 0)
                ImGui.Separator();

            foreach (var target in unused)
            {
                if (Theme.IconCircle($"##add{label}{target.Id}", FontAwesomeIcon.Plus, Theme.Text, side))
                {
                    order.Add(target.Id);
                    log.Information("[Settings] {0}: added {1}.", label, target.Label);
                    Save();
                    break;
                }

                Named(target, target.Label);
            }

            ImGui.EndCombo();
        }

        if (order.Contains("custom"))
            Field("Custom command", $"##command{label}", command, setCommand);
        ImGui.Dummy(new Vector2(0, S(6)));
    }

    // A plugin's name, with its pill, on the line of its buttons.
    private void Named(HandoffTarget target, string text)
    {
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(text);
        if (ImGui.IsItemHovered())
            Hint.Text(target.Note);
        StatePill(target, new Vector2(ImGui.GetItemRectMax().X, ImGui.GetItemRectMin().Y));
    }

    // A small coloured pill just after a plugin's name: green on, amber off, grey not installed.
    private void StatePill(HandoffTarget target, Vector2 after)
    {
        if (target.Plugin.Length == 0)
            return;

        var (text, fill) = PluginSwitch.Loaded(target.Plugin) ? ("on", Theme.Green)
            : PluginSwitch.Installed(target.Plugin) ? ("off", Theme.Amber)
            : ("not installed", new Vector4(0.6f, 0.6f, 0.66f, 1f));
        var words = ImGui.CalcTextSize(text);
        var from = after + new Vector2(S(8), 0f);
        var size = new Vector2(words.X + S(12), ImGui.GetTextLineHeight());
        var list = ImGui.GetWindowDrawList();
        list.AddRectFilled(from, from + size, ImGui.GetColorU32(fill), size.Y / 2f);
        list.AddText(from + new Vector2(S(6), 0f), ImGui.GetColorU32(new Vector4(0.09f, 0.08f, 0.11f, 1f)), text);
    }

    private void Move(string label, List<string> order, int from, int to)
    {
        (order[from], order[to]) = (order[to], order[from]);
        log.Information("[Settings] {0} order is now {1}.", label, string.Join(", ", order.Select(id => id.Length == 0 ? "lantern" : id)));
        Save();
    }

    private void DrawAlerts()
    {
        ImGui.TextColored(Theme.AccentText, "A rank");
        Check("Text alert (chat line and pop-up)##a", config.HuntAlertText, v =>
        {
            // S keeps what it had, now that the two are apart.
            config.HuntSText ??= config.HuntAlertText;
            config.HuntAlertText = v;
        });
        Check("Sound alert##a", config.HuntAlertSound, v =>
        {
            config.HuntSSound ??= config.HuntAlertSound;
            config.HuntAlertSound = v;
        });
        ImGui.TextColored(Theme.AccentText, "S rank");
        Check("Text alert (chat line and pop-up)##s", config.HuntSText ?? config.HuntAlertText, v => config.HuntSText = v);
        Check("Sound alert##s", config.HuntSSound ?? config.HuntAlertSound, v => config.HuntSSound = v);
        ImGui.TextColored(Theme.AccentText, "FATEs");
        Check("Text alert (chat line and pop-up)##fate", config.FateAlertText, v => config.FateAlertText = v);
        Check("Sound alert##fate", config.FateAlertSound, v => config.FateAlertSound = v);
        Note("For marks loaded near you, and FATEs appearing in your zone.");
    }

    /// <summary>Set once the alerts exist.</summary>
    public TimedAlert? Timed { get; set; }

    private void DrawTimed()
    {
        Check("Alert before a ticked timed fish or node comes up", config.TimedAlerts, v => config.TimedAlerts = v);
        if (!config.TimedAlerts)
            return;

        Check("Play a sound too##timed", config.TimedAlertSound, v => config.TimedAlertSound = v);
        Number("Warn this long before", config.AlertLeadMinutes, 1, 30, "%d min", new Configuration().AlertLeadMinutes, v => config.AlertLeadMinutes = v);
        if (config.Watched.Count == 0)
        {
            Note("Tick a timed fish, or an unspoiled, ephemeral or legendary item, in the lists and it shows here.");
            return;
        }

        foreach (var item in config.Watched.ToList())
        {
            if (Theme.IconCircle($"##unwatch{item.Item}{item.Key}", FontAwesomeIcon.Times, Theme.Text, ImGui.GetFrameHeight()))
            {
                config.Watched.Remove(item);
                Save();
                continue;
            }

            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            var state = Timed?.Of(item);
            var left = state?.Change is { } wait ? $" for {(int)wait.TotalMinutes}:{wait.Seconds:00}" : string.Empty;
            var when = state is not { } now ? string.Empty : now.Up ? $"up{left}" : now.Change is { } next
                ? $"in {(int)next.TotalMinutes}:{next.Seconds:00}" : "not for a while";
            Theme.Wrapped($"{Timed?.ItemName(item.Item)}, {Timed?.ZoneName(item.Territory)}: {when}", Theme.Text);
        }
    }

    /// <summary>Set once these exist.</summary>
    public UpdateChecker? Updates { get; set; }
    public Action? WhatsNew { get; set; }

    /// <summary>Opens where the gathering settings are.</summary>
    public void ShowGathering()
    {
        Open = true;
        tab = AutomationTab;
        section[tab] = "gathering";
    }

    private bool recentre;

    public void Recentre()
    {
        Open = true;
        recentre = true;
    }

    public void ShowLists()
    {
        Open = true;
        tab = 1;
        section[tab] = "lists";
    }

    /// <summary>Opens on the setup check, unfolded.</summary>
    public void ShowSetup()
    {
        Open = true;
        tab = 0;
        section[tab] = "setup";
    }
    public Func<List<SetupCheck.Line>>? Setup { get; set; }

    private void DrawUpdates()
    {
        ImGui.TextColored(Theme.Muted, $"Version {UpdateChecker.Shown}");
        Check("Check for updates when the plugin loads", config.CheckForUpdates, v => config.CheckForUpdates = v);
        if (config.CheckForUpdates)
            Check("Also say so in chat when there is one", config.UpdateChatNotice, v => config.UpdateChatNotice = v);
        Check("Show what's new after an update", config.ShowWhatsNew, v => config.ShowWhatsNew = v);
        if (Theme.Button("What's new"))
            WhatsNew?.Invoke();
        ImGui.SameLine();
        if (Theme.Button("Check now") && Updates != null)
            _ = Updates.Check();
        ImGui.SameLine();
        if (Theme.Button("Open on GitHub"))
            Dalamud.Utility.Util.OpenLink(UpdateChecker.Repository);

        Check("Offer Will-o-Patchwisp when updating", !config.SkipPatchwisp, v => config.SkipPatchwisp = !v);
        if (Updates != null)
            Check("Test: pretend an update is available", Updates.Pretend, v => Updates.Pretend = v);

        if (Updates is { Status.Length: > 0 })
            Theme.Wrapped(Updates.Status, Theme.Text);
    }

    private List<SetupCheck.Line> setupLines = new();
    private long setupAt;

    private void DrawSetup()
    {
        if (Setup == null)
            return;

        // Checked once a second, not every frame.
        if (System.Environment.TickCount64 - setupAt > 1000)
            (setupAt, setupLines) = (System.Environment.TickCount64, Setup());

        SetupHeading("Works either way");
        PluginTiles(setupLines.Where(l => l.Plugin is "vnavmesh" or "MappingTheRealm" or "WillOMuter"));
        foreach (var line in setupLines.Where(l => l.Title == "Zone mesh"))
            CheckRow(FontAwesomeIcon.Map, line.Ok ? "Zone mesh ready" : "Zone mesh still building", line.Ok, line.Detail);

        // Off means off: no automation plugins listed, and nothing about where to get them.
        if (config.NoAutomation)
            return;

        SetupHeading("Automation");
        // One tile each, even when a plugin does two jobs.
        PluginTiles(setupLines.Where(l => l.Plugin.Length > 0 && l.Plugin is not ("vnavmesh" or "MappingTheRealm" or "WillOMuter")));
        Theme.Wrapped("Third-party plugins aren't checked by Dalamud. Add them at your own risk.", Theme.AccentText);

        SetupHeading("Your character");
        var gear = setupLines.Where(l => l.Title.EndsWith(" gearset")).ToList();
        var missing = gear.Where(l => !l.Ok).Select(l => l.Title.Replace(" gearset", string.Empty)).ToList();
        CheckRow(FontAwesomeIcon.Hammer, missing.Count == 0 ? "Miner, botanist and fisher gearsets" : $"No gearset: {string.Join(", ", missing)}",
            missing.Count == 0, missing.Count == 0 ? "All saved." : "Lantern can't switch to a job without one.");
        foreach (var line in setupLines.Where(l => l.Title == "Bags"))
            CheckRow(FontAwesomeIcon.ShoppingBag, line.Ok ? "Bags have room" : "Bags are full", line.Ok, line.Detail);

        // Anything else worth knowing: a combat choice with no plugin, or a run that stopped.
        foreach (var line in setupLines.Where(l => l.Plugin.Length == 0 && l.Title is not ("Zone mesh" or "Bags") && !l.Title.EndsWith(" gearset")))
            CheckRow(FontAwesomeIcon.InfoCircle, $"{line.Title}: {line.Detail}", line.Ok, line.Detail);
    }

    // Plugins that aren't in Dalamud's own list: the repository to add first, and where the source is.
    // Anything not named here is in the default list.
    private static readonly Dictionary<string, (string Repo, string Source)> ThirdParty = new()
    {
        ["WillOMuter"] = ("https://raw.githubusercontent.com/NeonGhostCinnamon/WillOPlugins/HEAD/repo.json", "https://github.com/NeonGhostCinnamon/WillOMuter"),
        ["MappingTheRealm"] = ("https://love.puni.sh/ment.json", "https://love.puni.sh/ment.json"),
        ["vnavmesh"] = ("https://puni.sh/api/repository/veyn", "https://github.com/awgil/ffxiv_navmesh"),
        ["TextAdvance"] = ("https://raw.githubusercontent.com/NightmareXIV/MyDalamudPlugins/main/pluginmaster.json", "https://github.com/NightmareXIV/TextAdvance"),
        ["RotationSolver"] = ("https://raw.githubusercontent.com/FFXIV-CombatReborn/CombatRebornRepo/main/pluginmaster.json", "https://github.com/FFXIV-CombatReborn/RotationSolverReborn"),
        ["WrathCombo"] = ("https://love.puni.sh/ment.json", "https://github.com/PunishXIV/WrathCombo"),
        ["BossMod"] = ("https://puni.sh/api/repository/veyn", "https://github.com/awgil/ffxiv_bossmod"),
        ["BossModReborn"] = ("https://raw.githubusercontent.com/FFXIV-CombatReborn/CombatRebornRepo/main/pluginmaster.json", "https://github.com/FFXIV-CombatReborn/BossmodReborn"),
        ["Henchman"] = ("https://puni.sh/api/repository/knightmore", "https://github.com/Knightmore/Henchman"),
        ["WahTools"] = ("https://puni.sh/api/repository/wah", "https://git.wahapp.com/wah/WahTools"),
        ["GatherBuddyReborn"] = ("https://raw.githubusercontent.com/FFXIV-CombatReborn/CombatRebornRepo/main/pluginmaster.json", "https://github.com/FFXIV-CombatReborn/GatherBuddyReborn"),
        ["GatherChill"] = ("https://puni.sh/api/repository/ice", "https://github.com/LeontopodiumNivale14/Gather-Chill"),
        ["Questionable"] = ("https://love.puni.sh/ment.json", "https://github.com/PunishXIV/Questionable"),
        ["AutoHook"] = ("https://love.puni.sh/ment.json", "https://github.com/PunishXIV/AutoHook"),
        ["vsatisfy"] = ("https://puni.sh/api/repository/veyn", "https://github.com/awgil/ffxiv_satisfy"),
    };

    // Under a plugin you don't have: its repository to copy, and its source.
    private static void RepoLines(string plugin)
    {
        if (!ThirdParty.TryGetValue(plugin, out var from))
            return;

        ImGui.Indent(S(32));
        Theme.Wrapped($"Repository: {from.Repo}", Theme.Muted);
        if (Theme.SmallButton($"Copy repository##{plugin}"))
            ImGui.SetClipboardText(from.Repo);
        if (ImGui.IsItemHovered())
            Hint.Text("Paste it in /xlsettings, Experimental, Custom Plugin Repositories");
        ImGui.SameLine();
        if (Theme.SmallButton($"Source code##{plugin}"))
            Dalamud.Utility.Util.OpenLink(from.Source);
        if (ImGui.IsItemHovered())
            Hint.Text(from.Source);
        ImGui.Unindent(S(32));
    }

    private static void SetupHeading(string text)
    {
        ImGui.Spacing();
        ImGui.TextColored(Theme.Muted, text);
    }

    // A rounded row with an icon and a name; returns where it is so something can go at its right end.
    private (Vector2 From, Vector2 To, bool Hovered) SetupRow(string id, FontAwesomeIcon icon, string name, float taken)
    {
        var pad = S(8);
        var width = Wide();
        var from = ImGui.GetCursorScreenPos();
        var textWide = width - (pad * 2f) - S(24) - taken;
        var high = ImGui.CalcTextSize(name, false, textWide).Y + S(8);
        ImGui.InvisibleButton(id, new Vector2(width, high));
        var hovered = ImGui.IsItemHovered();
        var after = ImGui.GetCursorScreenPos();
        var to = from + new Vector2(width, high);
        ImGui.GetWindowDrawList().AddRectFilled(from, to, ImGui.GetColorU32(hovered ? Theme.GlassHover : Theme.Glass), S(7));

        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
        {
            ImGui.SetCursorScreenPos(from + new Vector2(pad, S(4)));
            ImGui.TextColored(Theme.AccentText, icon.ToIconString());
        }

        ImGui.SetCursorScreenPos(from + new Vector2(pad + S(24), S(4)));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + textWide);
        ImGui.TextUnformatted(name);
        ImGui.PopTextWrapPos();
        ImGui.SetCursorScreenPos(after);
        return (from, to, hovered);
    }

    private void CheckRow(FontAwesomeIcon icon, string name, bool ok, string detail)
    {
        var row = SetupRow($"##check{name}", icon, name, S(24));
        var after = ImGui.GetCursorScreenPos();
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
        {
            ImGui.SetCursorScreenPos(new Vector2(row.To.X - S(24), row.From.Y + S(4)));
            ImGui.TextColored(ok ? new Vector4(0.45f, 0.85f, 0.45f, 1f) : new Vector4(1f, 0.45f, 0.45f, 1f),
                (ok ? FontAwesomeIcon.Check : FontAwesomeIcon.Times).ToIconString());
        }

        ImGui.SetCursorScreenPos(after);
        if (row.Hovered)
            Hint.Text(detail);
    }

    private static string PluginJob(SetupCheck.Line line) => line.Plugin switch
    {
        "vnavmesh" or "MappingTheRealm" => "Walks you there",
        "WillOMuter" => "Muting from the player menu",
        _ => line.Title switch
        {
            "Combat plugin" => "Uses your skills",
            "TextAdvance" => "Talks and hands in",
            "Gathering hand-off" => "Gathering",
            "Fishing hand-off" => "Fishing",
            "Hunting hand-off" => "Hunting",
            "Henchman (hunt bills and log)" => "Hunt bills and log",
            "Custom deliveries" => "Custom deliveries",
            _ => "Quests",
        },
    };

    // Two to a row: the plugin, what it's for, and where it stands. Clicking opens it in Dalamud's plugin installer.
    private void PluginTiles(IEnumerable<SetupCheck.Line> lines)
    {
        var plugins = lines.GroupBy(l => l.Plugin).Select(g => g.FirstOrDefault(l => !l.Ok) is { Title: not null } bad ? bad : g.First()).ToList();
        var gap = S(6);
        var pad = S(8);
        var width = (Wide() - gap) / 2f;
        var line = ImGui.GetTextLineHeight();
        var high = (line * 3f) + (pad * 2f) + S(4);
        var missing = new List<(string Plugin, string Name)>();
        for (var i = 0; i < plugins.Count; i++)
        {
            var plugin = plugins[i];
            var copy = Plugin.PluginInterface.InstalledPlugins.FirstOrDefault(p => p.InternalName == plugin.Plugin);
            var installed = copy != null;
            var on = PluginSwitch.Loaded(plugin.Plugin);
            var said = on ? "On" : !installed ? "Get" : plugin.Ok ? "When needed" : "Off";
            var colour = on ? new Vector4(0.45f, 0.85f, 0.45f, 1f) : plugin.Ok && installed ? Theme.Muted : Theme.AccentText;
            var name = copy?.Name ?? plugin.Plugin;
            if (!installed)
                missing.Add((plugin.Plugin, name));

            if (i % 2 == 1)
                ImGui.SameLine(0f, gap);
            var from = ImGui.GetCursorScreenPos();
            var to = from + new Vector2(width, high);
            ImGui.InvisibleButton($"##plugin{plugin.Plugin}", new Vector2(width, high));
            var hovered = ImGui.IsItemHovered();

            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(from, to, ImGui.GetColorU32(hovered ? Theme.GlassHover : Theme.Glass), S(8));
            if (!on && !(plugin.Ok && installed))
                draw.AddRect(from, to, ImGui.GetColorU32(colour with { W = 0.7f }), S(8), ImDrawFlags.None, S(1));
            // Long names are cut at the tile's edge; the tooltip has them whole.
            draw.PushClipRect(from, to - new Vector2(pad, 0f), true);
            var at = from + new Vector2(pad, pad);
            draw.AddText(at, ImGui.GetColorU32(ImGuiCol.Text), name);
            draw.AddText(at + new Vector2(0f, line + S(2)), ImGui.GetColorU32(Theme.Muted), PluginJob(plugin));
            var dot = at + new Vector2(S(4), (line * 2.5f) + S(4));
            draw.AddCircleFilled(dot, S(4), ImGui.GetColorU32(colour));
            draw.AddText(dot + new Vector2(S(10), -line / 2f), ImGui.GetColorU32(colour), said);
            draw.PopClipRect();

            if (!hovered)
                continue;

            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            Hint.Text($"{name}\n{plugin.Title}: {plugin.Detail}\nClick to {(installed ? "see it in" : "find it in")} the plugin installer"
                + (installed ? ThirdParty.TryGetValue(plugin.Plugin, out var source) ? $"\nFrom {source.Source}" : string.Empty : "\nIf it isn't listed, add its repository first"));
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                Plugin.PluginInterface.OpenPluginInstallerTo(
                    installed ? Dalamud.Interface.PluginInstallerOpenKind.InstalledPlugins : Dalamud.Interface.PluginInstallerOpenKind.AllPlugins,
                    name);
            }
        }

        // Where to get the ones that aren't listed by default.
        foreach (var (plugin, name) in missing.Where(m => ThirdParty.ContainsKey(m.Plugin)))
        {
            ImGui.TextUnformatted(name);
            RepoLines(plugin);
        }
    }

    // A code from the clipboard, or a note that there wasn't one.
    private string shareStatus = string.Empty;

    private T? Paste<T>(string kind) where T : class
    {
        var read = ShareCodes.Read<T>(ImGui.GetClipboardText(), kind);
        shareStatus = read == null ? $"The clipboard doesn't hold a {kind} code." : $"Added the {kind}.";
        return read;
    }

    private void Copy(string kind, object value)
    {
        ImGui.SetClipboardText(ShareCodes.Make(kind, value));
        shareStatus = $"Copied the {kind} code.";
    }

    private static void Note(string text) => Theme.Wrapped(text, Theme.Muted);

    // Labels sit above their controls, so nothing is cut off at the card's right edge.
    private static bool Choice(string label, ref int value, string options)
    {
        ImGui.TextColored(Found(label) ? Theme.Pink : Theme.Muted, label);
        var over = ImGui.IsItemHovered();
        var changed = Chevrons.Combo($"##{label}", ref value, options);
        SettingsTips.Show(label, over || ImGui.IsItemHovered());
        return changed;
    }

    private void Field(string label, string id, string value, System.Action<string> set)
    {
        ImGui.TextColored(Found(label) ? Theme.Pink : Theme.Muted, label);
        var over = ImGui.IsItemHovered();
        var changed = ImGui.InputText(id, ref value, 300);
        SettingsTips.Show(label, over || ImGui.IsItemHovered());
        if (changed)
        {
            set(value.Trim());
            unsaved = true;
        }
    }

    // Name on the left, bar and number on the right.
    private void Number(string label, int value, int min, int max, string format, int usual, System.Action<int> set)
    {
        var room = Wide();
        var wide = Math.Min(S(230), room * 0.58f);
        var left = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.PushTextWrapPos(left + room - wide - S(8));
        ImGui.TextColored(Found(label) ? Theme.Pink : Theme.Muted, label.Split("##")[0]);
        ImGui.PopTextWrapPos();
        var over = ImGui.IsItemHovered();
        ImGui.SameLine();
        ImGui.SetCursorPosX(left + room - wide);
        var changed = Sliders.Int($"##{label}", ref value, min, max, format, wide, out _, usual);
        SettingsTips.Show(label, over);
        if (changed)
        {
            set(Math.Clamp(value, min, max));
            unsaved = true;
        }
    }

    // A pink on/off switch on its own, for a title line.
    private void Switch(string label, bool value, System.Action<bool> set)
    {
        var height = ImGui.GetFrameHeight() * 0.8f;
        var width = height * 1.9f;
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##switch{label}", new Vector2(width, ImGui.GetFrameHeight()));
        var hovered = ImGui.IsItemHovered();
        DrawSwitch(pos + new Vector2(0f, (ImGui.GetFrameHeight() - height) / 2f), width, height, value, hovered);
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            Hint.Text(label);
        }

        if (!clicked)
            return;

        set(!value);
        log.Information("[Settings] '{0}' is now {1}.", label, value ? "off" : "on");
        Save();
    }

    private static void DrawSwitch(Vector2 at, float width, float height, bool value, bool hovered)
    {
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(at, at + new Vector2(width, height), ImGui.GetColorU32(value ? Theme.Pink : hovered ? Theme.GlassHover : Theme.Field), height / 2f);
        draw.AddRect(at, at + new Vector2(width, height), ImGui.GetColorU32(value ? Theme.Outline : Theme.Border), height / 2f);
        var knob = new Vector2(value ? at.X + width - (height / 2f) : at.X + (height / 2f), at.Y + (height / 2f));
        draw.AddCircleFilled(knob, (height / 2f) - S(3), ImGui.GetColorU32(value ? Theme.OnPink : Theme.Text), 20);
    }

    internal void Check(string label, bool value, System.Action<bool> set)
    {
        // A row: the name on the left and the pink on/off switch at the right. Anything after ## only tells rows apart.
        var shown = label.Split("##")[0];
        var height = ImGui.GetFrameHeight() * 0.8f;
        var width = height * 1.9f;
        var room = Wide();
        var wrap = Math.Max(room - width - S(10), S(60));
        var text = ImGui.CalcTextSize(shown, false, wrap);
        var high = Math.Max(ImGui.GetFrameHeight(), text.Y + S(6));
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##{label}", new Vector2(room, high));
        var hovered = ImGui.IsItemHovered();

        var draw = ImGui.GetWindowDrawList();
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), pos + new Vector2(0f, (high - text.Y) / 2f),
            Found(label) ? ImGui.GetColorU32(Theme.Pink) : ImGui.GetColorU32(ImGuiCol.Text), shown, wrap);
        DrawSwitch(pos + new Vector2(room - width, (high - height) / 2f), width, height, value, hovered);
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        SettingsTips.Show(label, hovered);
        if (!clicked)
            return;

        set(!value);
        log.Information("[Settings] '{0}' is now {1}.", label, value ? "off" : "on");
        Save();
    }

    private void Save()
    {
        unsaved = false;
        pluginInterface.SavePluginConfig(config);
    }

    private void Flush()
    {
        if (unsaved)
            Save();
    }
}
