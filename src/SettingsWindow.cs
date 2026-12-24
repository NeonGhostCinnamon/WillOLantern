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

    private static readonly string[] Tabs = { "General", "Appearance", "Map", "Farming", "Gathering", "Hand-off", "Alerts", "Setup" };
    private int tab;
    private bool unsaved;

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

            var footer = ImGui.GetFrameHeight() + S(4) + ImGui.GetStyle().ItemSpacing.Y;
            var height = ImGui.GetContentRegionAvail().Y - footer;
            DrawNav(height);
            ImGui.SameLine(0, S(8));
            // Only the page scrolls, so the title, pages and links stay in reach.
            if (ImGui.BeginChild($"##page{tab}", new Vector2(0, height)))
                DrawPage();
            ImGui.EndChild();

            DrawFooter();
        }

        ImGui.End();

        // Choosing an icon works here with the map closed too.
        if (Icons.PickingFor)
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
            for (var i = 0; i < Tabs.Length; i++)
                NavRow(i);

            ImGui.Dummy(new Vector2(0, S(6)));
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + S(10));
            ImGui.TextColored(Theme.Muted, $"v{UpdateChecker.Shown}");
            if (Updates?.Newer != null)
            {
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
            tab = index;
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
            ImGui.TextColored(Theme.AccentText, Tabs[index]);
            ImGui.SetWindowFontScale(1f);
        }

        ImGui.SetCursorScreenPos(after);
    }

    private void DrawFooter()
    {
        var width = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        if (Theme.LinkButton("##github", FontAwesomeIcon.CodeBranch, "GitHub", width: width))
            Dalamud.Utility.Util.OpenLink(GitHubUrl);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(GitHubUrl);
        ImGui.SameLine();
        if (Theme.DiscordButton("##discord", discordLogo, width))
            Dalamud.Utility.Util.OpenLink(Theme.DiscordUrl);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Join the Will-o Discord");
    }

    // A card with a pink title that folds it away, remembered between sessions.
    private void Card(string id, string title, Action body)
    {
        Theme.Card(id, () =>
        {
            var closed = config.CollapsedCards.Contains(id);
            var start = ImGui.GetCursorScreenPos();
            using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
                ImGui.TextColored(Theme.Muted, (closed ? FontAwesomeIcon.ChevronRight : FontAwesomeIcon.ChevronDown).ToIconString());
            ImGui.SameLine(0, S(6));
            using (SidebarFont.Available ? SidebarFont.Push() : null)
            {
                ImGui.SetWindowFontScale(0.85f);
                ImGui.TextColored(Theme.AccentText, title);
                ImGui.SetWindowFontScale(1f);
            }

            var end = ImGui.GetItemRectMax();
            var after = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(start);
            if (ImGui.InvisibleButton("##fold", new Vector2(end.X - start.X, end.Y - start.Y)))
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
                Card("lists", "Lists to show", DrawLists);
                Card("updates", "Updates", DrawUpdates);
                break;
            case 1:
                Card("appearance", "Position", DrawPosition);
                Card("theme", "Theme", DrawThemes);
                Card("season", "Seasons and holidays", DrawSeasons);
                break;
            case 2:
                Card("mapmarks", "On the map", DrawMap);
                Card("ordercolours", "Colours for ticked entries", DrawOrderColours);
                Card("panel", "Map panel", DrawPanel);
                break;
            case 3:
                Card("travel", "Travel", DrawTravel);
                Card("combat", "Combat", DrawCombat);
                Card("hunting", "Hunting behaviour", DrawHunting);
                break;
            case 4:
                Card("gathering", "Gathering and fishing", DrawGathering);
                break;
            case 5:
                Card("handoff", "Let another plugin do it", DrawHandoff);
                break;
            case 6:
                Card("alerts", "Hunt marks (A and S rank)", DrawAlerts);
                Card("timed", "Timed fish and nodes", DrawTimed);
                break;
            default:
                Card("setup", "Is everything ready?", DrawSetup);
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

        ImGui.SetCursorPos(top);
        if (Icon.TryGetWrap(out var icon, out _))
            ImGui.Image(icon.Handle, new Vector2(button));

        ImGui.SetCursorPos(new Vector2(top.X + width - button, top.Y));
        if (Theme.IconCircle("##close", FontAwesomeIcon.Times, Theme.Text, button))
            Open = false;

        ImGui.SetCursorPos(new Vector2(top.X + width - (button * 2) - S(6), top.Y));
        if (Theme.ThemeButton("##theme", config, button))
        {
            log.Information("[Settings] Theme {0}, season {1}, seasonal {2}.", config.Theme, config.Season,
                config.SeasonDecorations ? "on" : "off");
            Save();
        }

        ImGui.SetCursorPos(new Vector2(after.X, Math.Max(after.Y, top.Y + button)));
        Theme.AccentBar();
        ImGui.Dummy(new Vector2(0, S(4)));
    }

    private void DrawSeasons()
    {
        Check("Holiday and season decorations", config.SeasonDecorations, v =>
        {
            config.SeasonDecorations = v;
            Seasons.Decorated = v;
        });
        if (config.SeasonDecorations)
        {
            Check("Rotate the items", config.SeasonRotate, v => config.SeasonRotate = Seasons.Rotate = v);
            Number("Fewest items at a time", config.SeasonMinAmount, 0, 60, "%d", v =>
            {
                config.SeasonMinAmount = Seasons.MinAmount = v;
                config.SeasonMaxAmount = Seasons.MaxAmount = Math.Max(config.SeasonMaxAmount, v);
            });
            Number("Most items at a time", config.SeasonMaxAmount, 1, 60, "%d", v =>
            {
                config.SeasonMaxAmount = Seasons.MaxAmount = v;
                config.SeasonMinAmount = Seasons.MinAmount = Math.Min(config.SeasonMinAmount, v);
            });
            Number("Item opacity", config.SeasonOpacity, 5, 100, "%d%%", v => config.SeasonOpacity = Seasons.Opacity = v);
            Number("Item speed", config.SeasonSpeed, 10, 400, "%d%%", v => config.SeasonSpeed = Seasons.Speed = v);
            // Moving one size past the other takes the other with it.
            Number("Smallest item", config.SeasonMinSize, 6, 48, "%d", v =>
            {
                config.SeasonMinSize = Seasons.MinSize = v;
                config.SeasonMaxSize = Seasons.MaxSize = Math.Max(config.SeasonMaxSize, v);
            });
            Number("Largest item", config.SeasonMaxSize, 6, 48, "%d", v =>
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

        if (ImGui.TreeNode("Which to show"))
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
            if (!ImGui.TreeNode($"{holiday.Name}###holiday{holiday.Id}"))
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

        Swatch("Background", own.Background, v => own.Background = v);
        Swatch("Side bar", own.Sidebar, v => own.Sidebar = v);
        Swatch("Text", own.Text, v => own.Text = v);
        Swatch("Accent", own.Accent, v => own.Accent = v);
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

    private void Swatch(string label, Vector4 value, System.Action<Vector4> set)
    {
        if (!ImGui.ColorEdit4($"{label}##theme", ref value, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha))
            return;

        set(value with { W = 1f });
        unsaved = true;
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
        var corner = (int)config.StatusCorner;
        // In the same order as MapCorner.
        if (Choice("Little menu on the map", ref corner, "Upper left\0Upper right\0Lower right\0Lower left\0"))
        {
            config.StatusCorner = (MapCorner)corner;
            log.Information("[Settings] Map panel moved to {0}.", config.StatusCorner);
            Save();
        }

        if (!config.ShowStatusPanel)
            Note("The little menu is turned off under Map.");
    }

    private static readonly (string Id, string Name)[] SidebarLists =
    {
        ("npc", "NPCs"), ("monster", "Monsters"), ("hunt", "Hunt Marks"),
        ("fate", "FATEs"), ("aether", "Aethercurrents"), ("gathering", "Gathering"),
    };

    private void DrawLists()
    {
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
    }

    private void DrawMap()
    {
        Check("Shade spawn areas", config.ShowZones, v => config.ShowZones = v);
        Check("Show ticked entries on the minimap", config.ShowOnMinimap, v => config.ShowOnMinimap = v);
        Check("Respawn timers (map, list and panel)", config.ShowRespawnRing, v => config.ShowRespawnRing = v);
        Check("Draw the route you're travelling", config.ShowRoute, v => config.ShowRoute = v);
        Check("Mark aether currents you haven't got yet", config.AutoTickAether, v => config.AutoTickAether = v);
        Check("Show FATE monsters", config.ShowAllMonsters, v => config.ShowAllMonsters = v);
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
        Check("Show the panel on the map", config.ShowStatusPanel, v => config.ShowStatusPanel = v);
        if (!config.ShowStatusPanel)
        {
            Note("Its buttons show in the list instead.");
            return;
        }

        var corner = (int)config.StatusCorner;
        if (Choice("Corner", ref corner, "Upper left\0Upper right\0Lower right\0Lower left\0"))
        {
            config.StatusCorner = (MapCorner)corner;
            Save();
        }

        Number("Menu width", config.StatusWidth, 140, 500, "%d", v => config.StatusWidth = v);
        Number("Menu text size", config.StatusTextSize, 70, 200, "%d%%", v => config.StatusTextSize = v);
        Check("Show the farm goal and session", config.StatusExpanded, v => config.StatusExpanded = v);
        if (Theme.Button("Reset panel colours"))
        {
            config.StatusBack = config.StatusText = config.StatusAccent = null;
            config.PanelEdge = config.TextEdge = config.TimerEdge = null;
            config.PanelEdgeWidth = config.TextEdgeWidth = config.TimerEdgeWidth = 0f;
            Save();
        }

        Note("Right-click the panel to change its colours.");
    }

    private void DrawTravel()
    {
        Check("Mount up for longer trips", config.UseMount, v => config.UseMount = v);
        if (config.UseMount)
            Number("Ride trips longer than", config.MountDistance, 0, 500, "%d yalms", v => config.MountDistance = v);

        Check("Stop Farm and Gather when your bags are full", config.StopWhenBagsFull, v => config.StopWhenBagsFull = v);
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

        Number("Rest below this health", config.LowHealth, 0, 90, config.LowHealth == 0 ? "Off" : "%d%%", v => config.LowHealth = v);
        Note("Farm stops pulling new monsters until you recover. It still fights back.");
    }

    private void DrawHunting()
    {
        Number("Chase distance", config.ChaseDistance, 15, 100, "%d yalms", v => config.ChaseDistance = v);
        Number("Look around empty camps", config.LookSeconds, 0, 20, "up to %d s", v => config.LookSeconds = v);
        Number("Kills per favourite", config.FavouriteKills, 1, 999, "%d", v => config.FavouriteKills = v);
        Number("Monster dot returns after", config.RespawnSeconds, 15, 600, "%d s", v => config.RespawnSeconds = v);
        Number("Hunt mark dot returns after", config.HuntRespawnMinutes, 1, 60, "%d min", v => config.HuntRespawnMinutes = v);
        Note("The game doesn't report respawn times, so these are your estimate. Ctrl-click a bar to type a number.");
    }

    private void DrawGathering()
    {
        Number("Starting amount", config.GatherAmount, 1, 999, "%d", v => config.GatherAmount = v);
        Number("Give up after", config.GatherMisses, 2, 30, "%d nodes", v => config.GatherMisses = v);
        Note("Gather gives up after this many nodes in a row without the item you picked.");
    }

    private void DrawHandoff()
    {
        Check("Show plugin on/off messages in chat", config.ShowPluginMessages, v => config.ShowPluginMessages = v);
        Check("Turn plugins on and off as their task needs them", config.AutoTogglePlugins, v => config.AutoTogglePlugins = v);
        Check("Don't turn off plugins that were already on before the task", config.RememberPluginState,
            v => config.RememberPluginState = v);
        if (config.AutoTogglePlugins)
        {
            Number("Finished after doing nothing for", config.AutoToggleIdleMinutes, 1, 30, "%d min", v => config.AutoToggleIdleMinutes = v);
            Note(config.RememberPluginState
                ? "A plugin that was off is turned on for the job, then off again when you press Stop, start another job, "
                  + "or it sits idle that long. One that was already on is never turned off."
                : "The plugin used is turned off after the job, even if it was already on before.");
        }

        ImGui.Dummy(new Vector2(0, S(6)));
        Order("Gathering", Handoff.Gathering, config.GatherOrder, config.GatherCommand, v => config.GatherCommand = v);
        Order("Hunting (Farm)", Handoff.Hunting, config.HuntOrder, config.HuntCommand, v => config.HuntCommand = v);
        Order("Fishing", Handoff.Fishing, config.FishOrder, config.FishCommand, v => config.FishCommand = v);
        Note("Choices are tried from the top. The next one is used if a plugin isn't loaded, doesn't know the command, "
             + "or your character hasn't started within 15 seconds. /lantern stop stops it. The favourites queue always uses Lantern.");
    }

    private void Order(string label, HandoffTarget[] targets, List<string> order, string command, System.Action<string> setCommand)
    {
        ImGui.TextColored(Theme.AccentText, label);
        // The dropdown holds the whole list: the ones in use at the top, in the order they're tried.
        var preview = order.Count == 0
            ? "Will-o-Lantern does it"
            : string.Join(", then ", order.Select(id => Handoff.Find(targets, id).Label));
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.BeginCombo($"##order{label}", preview, ImGuiComboFlags.HeightLargest))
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
        Check("Text alert (chat line and pop-up)", config.HuntAlertText, v => config.HuntAlertText = v);
        Check("Sound alert", config.HuntAlertSound, v => config.HuntAlertSound = v);
        Note("For marks that are loaded near you.");
    }

    /// <summary>Set once the alerts exist.</summary>
    public TimedAlert? Timed { get; set; }

    private void DrawTimed()
    {
        Check("Alert before a ticked timed fish or node comes up", config.TimedAlerts, v => config.TimedAlerts = v);
        Check("Play a sound too##timed", config.TimedAlertSound, v => config.TimedAlertSound = v);
        Number("Warn this long before", config.AlertLeadMinutes, 1, 30, "%d min", v => config.AlertLeadMinutes = v);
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
    public Func<List<SetupCheck.Line>>? Setup { get; set; }

    private void DrawUpdates()
    {
        ImGui.TextColored(Theme.Muted, $"Version {UpdateChecker.Shown}");
        Check("Check for updates when the plugin loads", config.CheckForUpdates, v => config.CheckForUpdates = v);
        Check("Also say so in chat when there is one", config.UpdateChatNotice, v => config.UpdateChatNotice = v);
        if (Theme.Button("Check now") && Updates != null)
            _ = Updates.Check();
        ImGui.SameLine();
        if (Theme.Button("Open on GitHub"))
            Dalamud.Utility.Util.OpenLink(UpdateChecker.Repository);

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

        foreach (var line in setupLines)
        {
            using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            {
                ImGui.TextColored(line.Ok ? new Vector4(0.45f, 0.85f, 0.45f, 1f) : new Vector4(1f, 0.45f, 0.45f, 1f),
                    (line.Ok ? FontAwesomeIcon.Check : FontAwesomeIcon.Times).ToIconString());
            }

            ImGui.SameLine(0, S(8));
            Theme.Wrapped($"{line.Title}: {line.Detail}", Theme.Text);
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
        ImGui.TextColored(Theme.Muted, label);
        return ImGui.Combo($"##{label}", ref value, options);
    }

    private void Field(string label, string id, string value, System.Action<string> set)
    {
        ImGui.TextColored(Theme.Muted, label);
        if (ImGui.InputText(id, ref value, 300))
        {
            set(value.Trim());
            unsaved = true;
        }
    }

    private void Number(string label, int value, int min, int max, string format, System.Action<int> set)
    {
        ImGui.TextColored(Theme.Muted, label);
        if (!ImGui.SliderInt($"##{label}", ref value, min, max, format))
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
