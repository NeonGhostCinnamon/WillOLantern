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
public sealed class SettingsWindow : IDisposable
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

    private static readonly string[] Tabs = { "General", "Lists", "Map", "Lantern", "Appearance", "Farming", "FATEs", "Gathering", "Hand-off", "Alerts" };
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
        ImGui.SetNextWindowSize(new Vector2(S(580), S(470)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(S(500), S(360)), new Vector2(float.MaxValue, float.MaxValue));
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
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
            if (ImGui.BeginChild(find.Length > 0 ? "##pagefound" : $"##page{tab}", new Vector2(0, height)))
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
        if (ImGui.BeginChild("##nav", new Vector2(S(124), height)))
        {
            ImGui.Dummy(new Vector2(0, S(4)));
            // With automation off, the tabs with nothing left on them go too.
            if (config.NoAutomation && tab is >= 6 and <= 8)
                tab = 0;
            for (var i = 0; i < Tabs.Length; i++)
            {
                if (!(config.NoAutomation && i is >= 6 and <= 8))
                    NavRow(i);
            }

            if (Updates?.Newer != null)
            {
                ImGui.Dummy(new Vector2(0, S(6)));
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + S(10));
                ImGui.TextColored(Theme.AccentText, "Update ready");
                if (ImGui.IsItemClicked())
                    tab = 0;
            }
        }

        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    }

    private void NavRow(int index)
    {
        var rowHeight = MathF.Round(ImGui.GetFontSize() * 1.8f);
        var width = ImGui.GetContentRegionAvail().X;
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
        var width = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        if (Theme.LinkButton("##github", FontAwesomeIcon.CodeBranch, $"GitHub v{UpdateChecker.Shown}", width: width))
            Dalamud.Utility.Util.OpenLink(GitHubUrl);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(GitHubUrl);
        ImGui.SameLine();
        if (Theme.DiscordButton("##discord", discordLogo, width))
            Dalamud.Utility.Util.OpenLink(Theme.DiscordUrl);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Join the Will-o Discord");
    }

    // All that is left of Farming with automation off is how you travel.
    private string TabName(int index) => config.NoAutomation && index == 5 ? "Travel" : Tabs[index];

    // A card with a pink title that folds it away, remembered between sessions.
    private void Card(string id, string title, Action body)
    {
        // With automation off, the settings that only steer it (and name its plugins) aren't there at all.
        if (config.NoAutomation && id is "history" or "combat" or "hunting" or "care" or "fates" or "gathering" or "gatherskills" or "cordials" or "gatherhandoff" or "handoff")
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
            // Found cards show open, whatever was folded.
            var closed = !searching && config.CollapsedCards.Contains(id);
            var start = ImGui.GetCursorScreenPos();
            using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
                ImGui.TextColored(Theme.Muted, (closed ? FontAwesomeIcon.ChevronRight : FontAwesomeIcon.ChevronDown).ToIconString());
            ImGui.SameLine(0, S(6));
            using (SidebarFont.Available ? SidebarFont.Push() : null)
            {
                ImGui.SetWindowFontScale(0.85f);
                ImGui.TextColored(Theme.AccentText, searching ? $"{TabName(tab)}: {title}" : title);
                ImGui.SetWindowFontScale(1f);
            }

            var end = ImGui.GetItemRectMax();
            var after = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(start);
            if (ImGui.InvisibleButton("##fold", new Vector2(end.X - start.X, end.Y - start.Y)) && !searching)
            {
                if (!config.CollapsedCards.Remove(id))
                    config.CollapsedCards.Add(id);
                Save();
            }

            if (ImGui.IsItemHovered())
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetCursorScreenPos(after);
            if (!closed)
                body();
        });
    }

    private void DrawPage()
    {
        switch (tab)
        {
            case 0:
                Card("setup", "Is everything ready?", DrawSetup);
                Card("updates", "Updates", DrawUpdates);
                Card("share", "Share your settings", DrawShare);
                Card("history", "Past runs", DrawHistory);
                Card("automation", "Automation", DrawAutomation);
                break;
            case 1:
                Card("lists", "Lists to show", DrawLists);
                Card("players", "Players", DrawPlayerSettings);
                Card("extratabs", "Your tabs in the Toolbox", DrawExtraTabs);
                Card("fashion", "Fashion report", DrawFashionSettings);
                Card("flashing", "Flashing", DrawFlashing);
                Card("instances", "Monsters in dungeons and instances", DrawInstanceSharing);
                Card("buttons", "Buttons above the search box", DrawQuickButtons);
                break;
            case 2:
                Card("mapmarks", "On the map", DrawMap);
                Card("ordercolours", "Colours for ticked entries", DrawOrderColours);
                break;
            case 3:
                Card("panel", "Lantern on the map", DrawPanel);
                break;
            case 4:
                Card("appearance", "List position", DrawPosition);
                Card("skycard", "Sky card", () => SkyCardOptions?.Invoke());
                Card("theme", "Theme", DrawThemes);
                Card("font", "Font", DrawFont);
                Card("season", "Seasons and holidays", DrawSeasons);
                break;
            case 5:
                Card("combat", "Combat", DrawCombat);
                Card("hunting", "Hunting behaviour", DrawHunting);
                Card("travel", "Travel", DrawTravel);
                Card("care", "Gear, food and bags", DrawCare);
                break;
            case 6:
                Card("fates", "FATEs", DrawFates);
                break;
            case 7:
                Card("gathering", "Gathering and fishing", DrawGathering);
                Card("gatherskills", "Gathering skills", DrawGatherSkills);
                Card("cordials", "Cordials", DrawCordials);
                Card("gatherhandoff", "Gathering hand-off", DrawGatherHandoff);
                break;
            case 8:
                Card("handoff", "Let another plugin do it", DrawHandoff);
                break;
            default:
                Card("alerts", "Hunt marks and FATEs", DrawAlerts);
                Card("timed", "Timed fish and nodes", DrawTimed);
                Card("runs", config.NoAutomation ? "Tells" : "Runs and tells", DrawRunAlerts);
                Card("alarms", "Alarms", () => Alarms?.Invoke());
                break;
        }
    }

    private void DrawHeader()
    {
        var button = S(30);
        var top = ImGui.GetCursorPos();
        var width = ImGui.GetContentRegionAvail().X;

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
                ImGui.SetTooltip("Delete this holiday");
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
        ImGui.TextColored(Theme.Muted, "Theme");
        ImGui.SetNextItemWidth(-1f);
        if (Theme.ThemeCombo("##themepick", config))
        {
            log.Information("[Settings] Theme {0} {1}.", config.Theme, Theme.Custom?.Name ?? string.Empty);
            Save();
        }

        var heading = Theme.AccentText;
        if (ImGui.ColorEdit4("Pink text colour##headingtext", ref heading, ImGuiColorEditFlags.NoInputs))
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

        if (Theme.Custom is not { } own)
        {
            Note("Press New theme to make your own from the colours you see now.");
            return;
        }

        var name = own.Name;
        ImGui.TextColored(Theme.Muted, "Name");
        ImGui.SetNextItemWidth(-1f);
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
    }

    private void Swatch(string label, Vector4 value, Vector4 usual, System.Action<Vector4> set)
    {
        var changed = ImGui.ColorEdit4($"{label}##theme", ref value, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha);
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
        ImGui.TextColored(Theme.Muted, "Font");
        var over = ImGui.IsItemHovered();
        var picked = Fonts.Combo("##lanternfont", ref face);
        SettingsTips.Show("Font", over || ImGui.IsItemHovered());
        if (picked)
        {
            config.Font = face;
            Save();
        }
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

        ImGui.Dummy(new Vector2(0, S(4)));
        Check("Show the sky card at the top of the list", config.SkyCard, v => config.SkyCard = v);
        Check("Auto close Will-o-Lantern in dungeons, trials and raids", config.MinimizeInDuties, v => config.MinimizeInDuties = v);
        Theme.Wrapped("It shrinks to its narrow bar. Press + to open it any time.", Theme.Muted);
    }

    private static readonly (string Id, string Name)[] SidebarLists =
    {
        ("npc", "NPCs"), ("players", "Players"), ("monster", "Monsters"), ("hunt", "Hunt Marks"),
        ("fate", "FATEs"), ("quest", "Quests"), ("aether", "Crystals & Currents"), ("gathering", "Gathering"),
        ("sight", "Sightseeing"), ("favourites", "Favourites"), ("sets", "Saved sets"), ("shopping", "Shopping list"), ("bills", "Hunt bills"), ("societies", "Allied society quests"), ("log", "Hunting log"), ("fashion", "Fashion report"), ("relic", "Relic"), ("zones", "Other zones"), ("timers", "Timers"),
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
        if (Theme.Button("Check now##fashionsettings"))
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

    private void DrawLists()
    {
        Check("Also list the ones with nothing in them", config.ShowEmptyLists, v => config.ShowEmptyLists = v);
        if (!ImGui.BeginTable("##lists", 2))
            return;

        foreach (var (id, name) in SidebarLists)
        {
            ImGui.TableNextColumn();
            Check(name, !config.HiddenLists.Contains(id), show =>
            {
                if (show)
                    config.HiddenLists.Remove(id);
                else
                    config.HiddenLists.Add(id);
            });
        }

        ImGui.EndTable();

        ImGui.Spacing();
        Check("Hide Crystals & Currents once all are found", config.HideFoundCrystals, v => config.HideFoundCrystals = v);
        Check("Sightseeing: only ones you can do now", config.SightsNowOnly, v => config.SightsNowOnly = v);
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
        Check("Respawn timers (map, list and panel)", config.ShowRespawnRing, v => config.ShowRespawnRing = v);
        Check("Draw the route you're travelling", config.ShowRoute, v => config.ShowRoute = v);
        Check("Mark crystals and currents you haven't got yet", config.AutoTickAether, v => config.AutoTickAether = v);
        Check("Show FATE monsters", config.ShowAllMonsters, v => config.ShowAllMonsters = v);
        // Its usual card is about hunting, which isn't there with automation off.
        if (config.NoAutomation)
            Number("Untimed monster dot returns after", config.RespawnSeconds, 15, 600, "%d s", new Configuration().RespawnSeconds, v => config.RespawnSeconds = v);
    }

    private void DrawOrderColours()
    {
        Check("A different colour for each ticked entry", config.ColorByOrder, v => config.ColorByOrder = v);
        if (!config.ColorByOrder)
            return;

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
        Check("Mount up for longer trips", config.UseMount, v => config.UseMount = v);
        if (config.UseMount)
            Number("Ride trips longer than", config.MountDistance, 0, 500, "%d yalms", new Configuration().MountDistance, v => config.MountDistance = v);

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
    private string code = string.Empty;
    private string shareNote = string.Empty;

    private void DrawHistory()
    {
        if (config.RunHistory.Count == 0)
            Note("No finished runs yet. Runs over 10 seconds are kept.");
        foreach (var run in config.RunHistory)
            ImGui.TextWrapped($"{run.At:ddd HH:mm}  {run.Summary}");
    }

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
    }

    /// <summary>Draws the sky card's options; the sidebar owns them.</summary>
    public Action? SkyCardOptions { get; set; }
    public Action? PanelShows { get; set; }

    /// <summary>Draws the alarms; the sidebar owns them.</summary>
    public Action? Alarms { get; set; }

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
    }

    private void DrawGatherHandoff()
    {
        Order("Gathering", Handoff.Gathering, config.GatherOrder, config.GatherCommand, v => config.GatherCommand = v);
        Note("Another plugin does the gathering, tried from the top. The skill and cordial settings here are for Lantern's own.");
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
        Number("Collectability", config.GatherCollectability, 0, 1000, "%d", 0, v => config.GatherCollectability = v);
        Note("0 aims for the best: the top reward mark, or the maximum for items you reduce.");
    }

    private void DrawHandoff()
    {
        Check("Show plugin on/off messages in chat", config.ShowPluginMessages, v => config.ShowPluginMessages = v);
        Check("Turn plugins on and off as their task needs them", config.AutoTogglePlugins, v => config.AutoTogglePlugins = v);
        Check("Don't turn off plugins that were already on before the task", config.RememberPluginState,
            v => config.RememberPluginState = v);
        if (config.AutoTogglePlugins)
        {
            Number("Finished after doing nothing for", config.AutoToggleIdleMinutes, 1, 30, "%d min", new Configuration().AutoToggleIdleMinutes, v => config.AutoToggleIdleMinutes = v);
            Note(config.RememberPluginState
                ? "A plugin that was off is turned on for the job, then off again when you press Stop, start another job, "
                  + "or it sits idle that long. One that was already on is never turned off."
                : "The plugin used is turned off after the job, even if it was already on before.");
        }

        ImGui.Dummy(new Vector2(0, S(6)));
        Order("Hunting (Farm)", Handoff.Hunting, config.HuntOrder, config.HuntCommand, v => config.HuntCommand = v);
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
            ImGui.SetTooltip(target.Note);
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

    /// <summary>Opens on the Gathering tab.</summary>
    public void ShowGathering()
    {
        Open = true;
        tab = 7;
    }

    /// <summary>Opens on the setup check, unfolded.</summary>
    public void ShowSetup()
    {
        Open = true;
        tab = 0;
        config.CollapsedCards.Remove("setup");
    }
    public Func<List<SetupCheck.Line>>? Setup { get; set; }

    private void DrawUpdates()
    {
        ImGui.TextColored(Theme.Muted, $"Version {UpdateChecker.Shown}");
        Check("Check for updates when the plugin loads", config.CheckForUpdates, v => config.CheckForUpdates = v);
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
            ImGui.SetTooltip("Paste it in /xlsettings, Experimental, Custom Plugin Repositories");
        ImGui.SameLine();
        if (Theme.SmallButton($"Source code##{plugin}"))
            Dalamud.Utility.Util.OpenLink(from.Source);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(from.Source);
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
        var width = ImGui.GetContentRegionAvail().X;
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
            ImGui.SetTooltip(detail);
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
            _ => "Quests",
        },
    };

    // Two to a row: the plugin, what it's for, and where it stands. Clicking opens it in Dalamud's plugin installer.
    private void PluginTiles(IEnumerable<SetupCheck.Line> lines)
    {
        var plugins = lines.GroupBy(l => l.Plugin).Select(g => g.FirstOrDefault(l => !l.Ok) is { Title: not null } bad ? bad : g.First()).ToList();
        var gap = S(6);
        var pad = S(8);
        var width = (ImGui.GetContentRegionAvail().X - gap) / 2f;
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
            ImGui.SetTooltip($"{name}\n{plugin.Title}: {plugin.Detail}\nClick to {(installed ? "see it in" : "find it in")} the plugin installer"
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

    private void Number(string label, int value, int min, int max, string format, int usual, System.Action<int> set)
    {
        ImGui.TextColored(Found(label) ? Theme.Pink : Theme.Muted, label);
        var over = ImGui.IsItemHovered();
        var changed = Sliders.Int($"##{label}", ref value, min, max, format, ImGui.CalcItemWidth(), out _, usual);
        SettingsTips.Show(label, over || ImGui.IsItemHovered());
        if (!changed)
            return;

        set(Math.Clamp(value, min, max));
        unsaved = true;
    }

    private void Check(string label, bool value, System.Action<bool> set)
    {
        // The pink on/off switch of the other Will-o windows, with its label beside it.
        var height = ImGui.GetFrameHeight() * 0.8f;
        var width = height * 1.9f;
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##{label}", new Vector2(width, ImGui.GetFrameHeight()));
        var hovered = ImGui.IsItemHovered();
        ImGui.SameLine(0, S(8));
        ImGui.AlignTextToFramePadding();
        // Anything after ## only tells switches with the same words apart.
        if (Found(label))
            ImGui.TextColored(Theme.Pink, label.Split("##")[0]);
        else
            ImGui.TextUnformatted(label.Split("##")[0]);
        clicked |= ImGui.IsItemClicked();
        hovered |= ImGui.IsItemHovered();

        var draw = ImGui.GetWindowDrawList();
        var at = pos + new Vector2(0, (ImGui.GetFrameHeight() - height) / 2f);
        draw.AddRectFilled(at, at + new Vector2(width, height), ImGui.GetColorU32(value ? Theme.Pink : hovered ? Theme.GlassHover : Theme.Field), height / 2f);
        draw.AddRect(at, at + new Vector2(width, height), ImGui.GetColorU32(value ? Theme.Outline : Theme.Border), height / 2f);
        var knob = new Vector2(value ? at.X + width - (height / 2f) : at.X + (height / 2f), at.Y + (height / 2f));
        draw.AddCircleFilled(knob, (height / 2f) - S(3), ImGui.GetColorU32(value ? Theme.OnPink : Theme.Text), 20);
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
