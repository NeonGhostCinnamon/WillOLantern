using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// The sightseeing log for the zone you're in: what can be done right now, then what's coming up.
public sealed partial class MapSidebarWindow
{
    private sealed record Sight(uint Id, string Name, Vector3 At, string Command, string Hours, string[] Weathers,
        string About, bool Seen, TimeSpan? Wait);

    private List<Sight> sights = new();
    private (uint Zone, long Second) sightsFor;
    private Dictionary<string, int>? weatherIcons;

    // Worked out once a second: the header shows the count even while the list is closed.
    private unsafe void ReadSights()
    {
        var zone = clientState.TerritoryType;
        var key = (zone, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (key == sightsFor)
            return;
        sightsFor = key;

        var found = new List<Sight>();
        var state = PlayerState.Instance();
        var first = uint.MaxValue;
        foreach (var sight in dataManager.GetExcelSheet<Adventure>())
        {
            first = Math.Min(first, sight.RowId);
            if (sight.Level.ValueNullable is not { } at || at.Territory.RowId != zone || sight.Name.ExtractText().Length == 0)
                continue;

            var index = sight.RowId - first;
            var timed = sight.MinTime != 0 || sight.MaxTime != 0;
            var weathers = index < VistaWeather.Length ? WeatherNames(VistaWeather[(int)index]) : Array.Empty<string>();
            var wait = timed || weathers.Length > 0
                ? Sky.Until(sight.MinTime / 100, sight.MaxTime / 100, weathers, zone, dataManager)
                : TimeSpan.Zero;
            var about = sight.Description.ExtractText();
            if (index >= 20 && index < VistaWeather.Length)
                about += "\n\nNeeds the first 20 vistas done.";

            found.Add(new Sight(sight.RowId, sight.Name.ExtractText(), new Vector3(at.X, at.Y, at.Z),
                sight.Emote.ValueNullable?.TextCommand.ValueNullable?.Command.ExtractText() ?? string.Empty,
                timed ? $"{sight.MinTime / 100:00}:{sight.MinTime % 100:00}\u2013{sight.MaxTime / 100:00}:{sight.MaxTime % 100:00}" : string.Empty,
                weathers, about, state != null && state->IsAdventureComplete(index), wait));
        }

        sights = found;
    }

    private static FontAwesomeIcon EmoteIcon(string command) => command switch
    {
        "/lookout" => FontAwesomeIcon.Eye,
        "/pray" => FontAwesomeIcon.PrayingHands,
        "/sit" or "/groundsit" => FontAwesomeIcon.Chair,
        _ => FontAwesomeIcon.HandPaper,
    };

    private void DrawSightSection()
    {
        ReadSights();
        var ready = sights.Where(s => !s.Seen && s.Wait == TimeSpan.Zero).ToList();
        // Only the number you can do right now, at the end of the row.
        var title = $"Sightseeing ({ready.Count})";
        if (!Header($"{title}###sights", "sight"))
            return;

        var only = config.SightsNowOnly;
        if (ImGui.Checkbox("Only ones you can do now", ref only))
        {
            config.SightsNowOnly = only;
            saveConfig();
        }

        if (sights.Count == 0)
        {
            Theme.Wrapped("None in this zone.", Theme.Muted);
            return;
        }

        if (ready.Count > 0)
        {
            SightHeading(FontAwesomeIcon.CheckCircle, "Ready now", Theme.Green);
            foreach (var sight in ready)
                DrawSight(sight, ready: true);
        }
        else if (only)
        {
            Theme.Wrapped("None you can do right now.", Theme.Muted);
        }

        if (only)
            return;

        var waiting = sights.Where(s => !s.Seen && s.Wait != TimeSpan.Zero).OrderBy(s => s.Wait ?? TimeSpan.MaxValue).ToList();
        if (waiting.Count > 0)
        {
            SightHeading(FontAwesomeIcon.Hourglass, "Next up", Theme.Muted);
            foreach (var sight in waiting)
                DrawSight(sight, ready: false);
        }

        var seen = sights.Where(s => s.Seen).ToList();
        if (seen.Count > 0 && Chevrons.Tree($"Already seen ({seen.Count})###seensights"))
        {
            foreach (var sight in seen)
                DrawSight(sight, ready: false);
            ImGui.TreePop();
        }
    }

    private static void SightHeading(FontAwesomeIcon icon, string text, Vector4 colour)
    {
        ImGui.Spacing();
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            ImGui.TextColored(colour, icon.ToIconString());
        ImGui.SameLine();
        ImGui.TextColored(colour, text);
    }

    // One sight: what to do there and its name, how long to wait, and under it the hours and weather it wants.
    private void DrawSight(Sight sight, bool ready)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var pad = 5f * scale;
        var draw = ImGui.GetWindowDrawList();
        var from = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;

        draw.ChannelsSplit(2);
        draw.ChannelsSetCurrent(1);
        ImGui.SetCursorScreenPos(from + new Vector2(pad));
        ImGui.BeginGroup();

        var accent = ready ? Theme.Green : Theme.AccentText;
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            ImGui.TextColored(accent, EmoteIcon(sight.Command).ToIconString());
        var overIcon = ImGui.IsItemHovered();
        ImGui.SameLine();

        var wait = sight.Seen || ready ? string.Empty
            : sight.Wait is not { } left ? "later"
            : left.TotalHours >= 1 ? $"{(int)left.TotalHours} h {left.Minutes:00} m"
            : $"{Math.Max(left.Minutes, 1)} m";
        var button = ImGui.GetFrameHeight();
        var side = button + (wait.Length > 0 ? ImGui.CalcTextSize(wait).X + ImGui.GetStyle().ItemSpacing.X : 0f);
        var right = from.X + width - pad;
        var nameRight = right - side - ImGui.GetStyle().ItemSpacing.X;
        ImGui.PushTextWrapPos(nameRight - ImGui.GetWindowPos().X + ImGui.GetScrollX());
        ImGui.TextWrapped(sight.Name);
        ImGui.PopTextWrapPos();
        var overName = ImGui.IsItemHovered();

        var below = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(right - side, from.Y + pad));
        if (wait.Length > 0)
        {
            ImGui.TextColored(Theme.Muted, wait);
            ImGui.SameLine();
        }

        if (Manual)
        {
            ImGui.Dummy(Vector2.Zero);
        }
        else if (Theme.AccentIcon($"##go{sight.Id}", FontAwesomeIcon.MapMarkerAlt, Theme.Muted, accent, button))
        {
            StopAll();
            WalkTo("the vista", sight.At);
        }

        if (ImGui.IsItemHovered())
            Hint.Text("Go there");

        ImGui.SetCursorScreenPos(new Vector2(from.X + pad, Math.Max(below.Y, from.Y + pad + button)));
        DrawSightNeeds(sight);
        ImGui.EndGroup();

        var to = new Vector2(from.X + width, ImGui.GetItemRectMax().Y + pad);
        if (ImGui.IsMouseHoveringRect(from, to) && ImGui.IsWindowHovered())
            overlay.Pointed.Add(sight.At);
        if ((overIcon || overName) && sight.About.Length > 0 && Hint.Begin("tip:sight", "Sightseeing vista details"))
        {
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 24f);
            ImGui.TextUnformatted($"{sight.Command} at the spot\n\n{sight.About}");
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }

        draw.ChannelsSetCurrent(0);
        draw.AddRectFilled(from, to, ImGui.GetColorU32(accent with { W = ready ? 0.17f : 0.06f }), 5f * scale);
        draw.AddRect(from, to, ImGui.GetColorU32(accent with { W = ready ? 0.7f : 0.25f }), 5f * scale, ImDrawFlags.None, scale);
        draw.ChannelsMerge();

        ImGui.SetCursorScreenPos(new Vector2(from.X, to.Y + (4f * scale)));
        ImGui.Dummy(Vector2.Zero);
    }

    // A clock and the hours, then the game's own picture for each weather that will do.
    private void DrawSightNeeds(Sight sight)
    {
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
            ImGui.TextColored(Theme.Muted, FontAwesomeIcon.Clock.ToIconString());
        ImGui.SameLine();
        ImGui.TextColored(Theme.Muted, sight.Hours.Length > 0 ? sight.Hours : "any time");

        if (weatherIcons == null)
        {
            weatherIcons = new Dictionary<string, int>();
            foreach (var weather in dataManager.GetExcelSheet<Lumina.Excel.Sheets.Weather>())
            {
                if (weather.Icon > 0)
                    weatherIcons.TryAdd(weather.Name.ExtractText(), weather.Icon);
            }
        }

        var high = ImGui.GetTextLineHeight();
        foreach (var name in sight.Weathers)
        {
            ImGui.SameLine();
            if (weatherIcons.TryGetValue(name, out var icon)
                && Plugin.Textures.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup((uint)icon)).TryGetWrap(out var picture, out _))
                ImGui.Image(picture.Handle, new Vector2(high));
            else
                ImGui.TextColored(Theme.Muted, name);
            if (ImGui.IsItemHovered())
                Hint.Text(name);
        }
    }
}
