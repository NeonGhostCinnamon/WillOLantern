using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;

namespace MapSidebar;

/// <summary>A card shown once when the plugin is first installed, and again with what changed after an update.</summary>
public sealed class WelcomeWindow
{
    // Newest first. Add an entry at the top with each release; only the top one is shown.
    private static readonly (string Version, (FontAwesomeIcon Icon, string Head, string Text)[] Lines)[] Changes =
    {
        ("1.0.5", new[]
        {
            (FontAwesomeIcon.ShoePrints, "Walk with", "vnavmesh by default, or pick MappingTheRealm"),
            (FontAwesomeIcon.Dragon, "Pixel fights", "Blows both ways, then victory or defeat"),
            (FontAwesomeIcon.Fish, "Pixel gathering", "Ore, logs, and fish held up"),
            (FontAwesomeIcon.Box, "Hand-off parcel", "Your pixel self carries the plugin’s icon"),
            (FontAwesomeIcon.Flag, "FATE banner", "Fills with gold as the FATE goes"),
            (FontAwesomeIcon.Clone, "Card games", "A desk and cards during Triple Triad"),
            (FontAwesomeIcon.Map, "Treasure maps", "Pick one in the Toolbox and go gather it"),
            (FontAwesomeIcon.Hammer, "Pixel moments", "Crafting, level ups and full bags"),
            (FontAwesomeIcon.EyeSlash, "Finished rows", "Can hide until they are available again"),
            (FontAwesomeIcon.Thumbtack, "Unlock", "Right-click the swap button to free it from the map"),
            (FontAwesomeIcon.Eraser, "Unticking", "One group at a time, or everything"),
        }),
        ("1.0.4", new[]
        {
            (FontAwesomeIcon.Search, "Search", "Every gatherable item, in every zone"),
            (FontAwesomeIcon.Leaf, "Gathering lists", "Icons and timers, hidden items included"),
            (FontAwesomeIcon.MapMarkerAlt, "Faster gathering", "Flies to the nodes, bonus ones first"),
            (FontAwesomeIcon.Magic, "Gathering skills", "Lantern reveals, boosts and collects for you"),
            (FontAwesomeIcon.ExchangeAlt, "Backup item", "What to take while a hidden one is missing"),
            (FontAwesomeIcon.MugHot, "Cordials", "Drunk between your lowest and highest GP"),
            (FontAwesomeIcon.Fish, "Fishing", "WahTools takes it, bait and all"),
            (FontAwesomeIcon.Share, "Hand-off", "Your whole list goes to the other plugin"),
            (FontAwesomeIcon.Crosshairs, "Hunt bills", "Picks them up and takes you to each mark"),
            (FontAwesomeIcon.Save, "Your ticks", "Back after a reload or a crash"),
            (FontAwesomeIcon.LocationArrow, "Teleport", "Works without automation"),
            (FontAwesomeIcon.ShoePrints, "Walking", "To fishing and gathering spots too"),
        }),
        ("1.0.3", new[]
        {
            (FontAwesomeIcon.Tshirt, "Fashion report", "This week's lists, in the Toolbox"),
            (FontAwesomeIcon.Toolbox, "Toolbox", "Tools, now folded away until you want it"),
            (FontAwesomeIcon.EyeSlash, "Your buttons", "Hide the ones you don't use"),
            (FontAwesomeIcon.Dragon, "Instances", "Send in the monsters you find"),
        }),
        ("1.0.2", new[]
        {
            (FontAwesomeIcon.ArrowCircleUp, "Updates", "One click with Will-o-Patchwisp"),
            (FontAwesomeIcon.Clock, "Sooner", "New versions are noticed within minutes"),
        }),
        ("1.0.1", new[]
        {
            (FontAwesomeIcon.Minus, "Duties", "Closes itself and stops what it's doing"),
            (FontAwesomeIcon.EyeSlash, "Players", "Blacklisted people can be hidden"),
            (FontAwesomeIcon.Smile, "Your pixel self", "Moves properly and fights random monsters"),
            (FontAwesomeIcon.Heart, "Special thanks", "To the player who reported the blacklist"),
        }),
        ("1.0.0", new[]
        {
            (FontAwesomeIcon.ExclamationTriangle, "Automation", "Now off until you turn it on in Settings"),
            (FontAwesomeIcon.CloudSun, "Sky card", "Time, weather, timers and alarms"),
            (FontAwesomeIcon.Smile, "Your pixel self", "Dresses for your class and follows what you do"),
            (FontAwesomeIcon.Lightbulb, "Lantern window", "A new look for the window on the map"),
            (FontAwesomeIcon.Users, "Players", "Nearby, friends and Free Company"),
            (FontAwesomeIcon.Scroll, "Quests and societies", "What you can pick up, and your allied societies"),
            (FontAwesomeIcon.Coins, "Hunt bills and sights", "What's left today, and vistas ready now"),
            (FontAwesomeIcon.Star, "FATEs and marks", "Filter FATEs; see what brings special ones out"),
            (FontAwesomeIcon.LocationArrow, "Quick teleport", "With favourites, beside the search box"),
            (FontAwesomeIcon.PaintBrush, "Appearance", "Your own fonts, new menus and a settings search"),
        }),
    };

    private static readonly (FontAwesomeIcon Icon, string Text)[] Steps =
    {
        (FontAwesomeIcon.Map, "Open your map"),
        (FontAwesomeIcon.CheckSquare, "Tick what to find"),
        (FontAwesomeIcon.MousePointer, "Right click for options"),
    };

    private readonly Configuration config;
    private readonly Action save;
    private readonly SettingsWindow settings;
    private bool open, first;
    // The lantern with its background cut away, for the night sky.
    private readonly Dalamud.Interface.Textures.ISharedImmediateTexture cutOut = Plugin.Textures.GetFromFile(System.IO.Path.Combine(
        Plugin.PluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, "images", "banner.png"));

    public WelcomeWindow(Configuration config, SettingsWindow settings, Action save, bool newInstall)
    {
        this.config = config;
        this.settings = settings;
        this.save = save;
        first = newInstall;
        open = newInstall || (config.ShowWhatsNew && config.SeenVersion != UpdateChecker.Shown);
    }

    public bool IsOpen => open;

    /// <summary>The sidebar's button: opens the welcome, or closes the card if it's up.</summary>
    public void Toggle()
    {
        if (open)
            Close();
        else
            Show(true);
    }

    /// <summary>Opened by hand, showing the welcome or the changes.</summary>
    public void Show(bool welcome)
    {
        first = welcome;
        open = true;
    }

    private void Close()
    {
        open = false;
        if (config.SeenVersion == UpdateChecker.Shown)
            return;

        config.SeenVersion = UpdateChecker.Shown;
        save();
    }

    public void Draw()
    {
        if (!open)
            return;

        var scale = ImGuiHelpers.GlobalScale;
        using var theme = Theme.Scope();
        var width = 380f * scale;
        // As tall as it needs, up to the screen; a long changelog scrolls on its own above the buttons.
        ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0f), new Vector2(width, ImGui.GetMainViewport().Size.Y));
        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f));
        if (ImGui.Begin("Will-o-Lantern##welcome", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize))
        {
            // Nothing drifting behind the changelog: it's there to be read.
            if (first)
                Seasons.Decorate();
            var top = ImGui.GetCursorPos();
            if (first)
                DrawWelcome();
            else
                DrawChanges();
            // Drawn after the card, so it sits on top of the night sky.
            var next = ImGui.GetCursorPos();
            ImGui.SetCursorPos(top);
            CloseCross();
            ImGui.SetCursorPos(next);
            ImGui.Spacing();
            DrawButtons();
        }

        ImGui.End();
    }

    // A cross in the top right corner; the cursor is put back so the card lays out as before.
    private void CloseCross()
    {
        var at = ImGui.GetCursorPos();
        var side = ImGui.GetFrameHeight();
        ImGui.SetCursorPos(new Vector2(ImGui.GetWindowWidth() - side - ImGui.GetStyle().WindowPadding.X, at.Y));
        if (Theme.IconCircle("##welcomecross", FontAwesomeIcon.Times, first ? Vector4.One : Theme.Text, side))
            Close();
        if (ImGui.IsItemHovered())
            Hint.Text("Close");
        ImGui.SetCursorPos(at);
    }

    private void DrawWelcome()
    {
        NightSky();
        for (var i = 0; i < Steps.Length; i++)
            Step($"##step{i}", Steps[i].Icon, Steps[i].Text, false);

        if (Step("##stepplugins", FontAwesomeIcon.Plug, PluginsText(config.NoAutomation ? "Needed plugins" : "Optional and needed plugins"), true))
            settings.ShowSetup();

        ImGui.Spacing();
        ImGui.TextColored(Theme.AccentText, "Heads up");
        ImGui.TextWrapped(Configuration.AutomationWarning);
        if (config.NoAutomation)
        {
            ImGui.TextWrapped("Automation is off. If you accept that risk, you can turn it on in Settings, under General.");
            return;
        }

        if (Theme.SmallButton("Turn automation off##welcomemanual"))
        {
            config.NoAutomation = true;
            save();
        }
    }

    // The banner: the lantern under a few twinkling stars.
    private void NightSky()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var draw = ImGui.GetWindowDrawList();
        var corner = ImGui.GetWindowPos();
        var width = ImGui.GetWindowWidth();
        var logo = 56f * scale;
        var tall = logo + (ImGui.GetTextLineHeight() * 3f) + (28f * scale);
        draw.AddRectFilled(corner, corner + new Vector2(width, tall), ImGui.GetColorU32(new Vector4(0.16f, 0.14f, 0.3f, 1f)),
            ImGui.GetStyle().WindowRounding, ImDrawFlags.RoundCornersTop);

        var time = ImGui.GetTime();
        for (var i = 0; i < 22; i++)
        {
            // Each star lives a few seconds, fading in and out, then comes back somewhere else at another size.
            var life = 2.0 + (3.5 * Jumble(i, 0));
            var age = (time / life) + Jumble(i, 3);
            var turn = (int)(age % 997);
            var seed = i + (turn * 31);
            var at = corner + new Vector2((Jumble(seed, 1) * (width - (44f * scale))) + (8f * scale),
                (Jumble(seed, 2) * (tall - (16f * scale))) + (8f * scale));
            var glow = 0.85f * MathF.Sin(MathF.PI * (float)(age - Math.Floor(age)));
            var radius = (0.6f + (1.8f * Jumble(seed, 4))) * scale;
            draw.AddCircleFilled(at, radius, ImGui.GetColorU32(new Vector4(1f, 0.91f, 0.64f, glow)));
        }

        if (cutOut.TryGetWrap(out var wrap, out _))
        {
            ImGui.SetCursorPosX((width - logo) / 2f);
            ImGui.Image(wrap.Handle, new Vector2(logo));
        }

        Title("Will-o-Lantern");
        Centred("Guides the way", new Vector4(0.95f, 0.93f, 1f, 1f));
        ImGui.SetCursorPosY(tall + (8f * scale));
    }

    // A number from 0 to 1 that looks random but is the same every time.
    private static float Jumble(int star, int which)
    {
        var x = MathF.Sin((star * 127.1f) + (which * 311.7f)) * 43758.547f;
        return x - MathF.Floor(x);
    }

    // One step in its own rounded row. True when a clickable one is clicked.
    private static bool Step(string id, FontAwesomeIcon icon, string text, bool link)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var size = new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetTextLineHeight() + (16f * scale));
        var at = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size) && link;
        var over = link && ImGui.IsItemHovered();
        if (over)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            Hint.Text("Click to see which you have");
        }

        var draw = ImGui.GetWindowDrawList();
        var back = ImGui.GetColorU32(Theme.Text with { W = over ? 0.14f : 0.07f });
        draw.AddRectFilled(at, at + size, back, 8f * scale);
        var middle = at.Y + (8f * scale);
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            draw.AddText(new Vector2(at.X + (10f * scale), middle), ImGui.GetColorU32(Theme.AccentText), icon.ToIconString());
        draw.AddText(new Vector2(at.X + (36f * scale), middle), ImGui.GetColorU32(Theme.Text), text);
        return clicked;
    }

    private string counted = string.Empty;
    private long countedAt;

    // The plugins line with how many of the ones the setup check lists are on; counted once a second.
    private string PluginsText(string text)
    {
        if (Environment.TickCount64 - countedAt > 1000 && settings.Setup != null)
        {
            countedAt = Environment.TickCount64;
            var names = settings.Setup().Select(l => l.Plugin).Where(n => n.Length > 0 && (!config.NoAutomation || n is "vnavmesh" or "MappingTheRealm" or "WillOMuter"))
                .Distinct().ToList();
            counted = $" ({names.Count(PluginSwitch.Loaded)} of {names.Count} on)";
        }

        return text + counted;
    }

    // Lines about automated features, by heading; left out for those who keep automation off.
    private static readonly System.Collections.Generic.HashSet<string> Automated = new()
        { "Faster gathering", "Gathering skills", "Backup item", "Cordials", "Fishing", "Hand-off", "Hand-off parcel" };

    // Only what the latest version added.
    private void DrawChanges()
    {
        var newest = Changes[0];
        Title("Will-o-Lantern");
        Centred($"What's new in {newest.Version}", Theme.Muted);
        ImGui.Spacing();
        // Room is left for the title above and the three rows of buttons below.
        var room = ImGui.GetMainViewport().Size.Y - (220f * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginChild("##changes", new Vector2(0f, Math.Min(changesTall, room))))
        {
            Lines(Array.FindAll(newest.Lines, l => !config.NoAutomation || !Automated.Contains(l.Head)));
            changesTall = ImGui.GetCursorPosY();
        }

        ImGui.EndChild();
    }

    // How tall the rows came out last time they were drawn.
    private float changesTall = 600f;

    // Each change in its own soft row: an icon, a short heading, and a plain sentence under it.
    private static void Lines((FontAwesomeIcon Icon, string Head, string Text)[] lines)
    {
        var scale = ImGuiHelpers.GlobalScale;
        foreach (var (icon, head, text) in lines)
        {
            var width = ImGui.GetContentRegionAvail().X;
            var inset = 38f * scale;
            var wrap = width - inset - (10f * scale);
            var line = ImGui.GetTextLineHeight();
            var high = line + ImGui.CalcTextSize(text, false, wrap).Y + (14f * scale);
            var at = ImGui.GetCursorScreenPos();
            var after = ImGui.GetCursorPos();

            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(at, at + new Vector2(width, high), ImGui.GetColorU32(Theme.Field), 8f * scale);
            using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            {
                draw.AddText(new Vector2(at.X + (12f * scale), at.Y + ((high - ImGui.GetTextLineHeight()) / 2f)),
                    ImGui.GetColorU32(Theme.AccentText), icon.ToIconString());
            }

            draw.AddText(at + new Vector2(inset, 6f * scale), ImGui.GetColorU32(Theme.AccentText), head);
            ImGui.SetCursorPos(after + new Vector2(inset, (8f * scale) + line));
            ImGui.PushTextWrapPos(after.X + inset + wrap);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
            ImGui.SetCursorPos(after);
            ImGui.Dummy(new Vector2(width, high));
        }
    }

    // An icon, then text that wraps beside it.
    private static void Row(FontAwesomeIcon icon, Vector4 colour, string text)
    {
        var at = ImGui.GetCursorPosX();
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            ImGui.TextColored(colour, icon.ToIconString());
        ImGui.SameLine(at + (26f * ImGuiHelpers.GlobalScale));
        ImGui.TextWrapped(text);
    }

    private void Title(string text)
    {
        using (settings.SidebarFont.Available ? settings.SidebarFont.Push() : null)
            Centred(text, Theme.AccentText);
    }

    private static void Centred(string text, Vector4 colour)
    {
        ImGui.SetCursorPosX(Math.Max(0f, (ImGui.GetWindowWidth() - ImGui.CalcTextSize(text).X) / 2f));
        ImGui.TextColored(colour, text);
    }

    private void DrawButtons()
    {
        if (Theme.LinkButton("##welcomedone", FontAwesomeIcon.Check, first ? "Get started" : "Close", width: ImGui.GetContentRegionAvail().X))
            Close();

        // Two to a row, so "Changelog" fits.
        var half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        if (Theme.LinkButton("##welcomesettings", FontAwesomeIcon.Cog, "Settings", width: half))
            settings.Open = true;
        ImGui.SameLine();
        // Swaps between the steps and the changelog.
        if (Theme.LinkButton("##welcomeswap", first ? FontAwesomeIcon.List : FontAwesomeIcon.Lightbulb, first ? "Changelog" : "Tips", width: half))
            first = !first;
        if (Theme.LinkButton("##welcomegit", FontAwesomeIcon.CodeBranch, "GitHub", width: half))
            Dalamud.Utility.Util.OpenLink(UpdateChecker.Repository);
        ImGui.SameLine();
        if (Theme.LinkButton("##welcomediscord", FontAwesomeIcon.Comments, "Discord", width: half))
            Dalamud.Utility.Util.OpenLink(Theme.DiscordUrl);
    }
}
