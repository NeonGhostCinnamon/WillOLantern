using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace MapSidebar;

// The timers listed with the card: where they go, which show, and how they look, apart from the card's own settings.
public sealed partial class MapSidebarWindow
{
    private const int StripUnder = 0, StripAbove = 1, StripInLantern = 2, StripNowhere = 3;

    private static readonly int[] StripWithinChoices = { 0, 5, 30, 60, 360, 1440 };

    private static string WithinName(int minutes) => minutes == 0 ? "All of them"
        : minutes < 60 ? $"Due within {minutes} min" : $"Due within {minutes / 60} h";

    // What the ticked timers come to, after the time filter and in the order asked. Clocks have no time left.
    // Which timer each row of the last list is, and the one right-clicked.
    private readonly List<string> stripKeys = new();
    private readonly List<TimeSpan?> stripLeft = new();
    private string stripPicked = string.Empty;

    private List<(string Name, string Value)> StripRows()
    {
        var rows = new List<(string Key, string Name, string Value, TimeSpan? Left)>();
        var unix = UnixNow;
        for (var i = 0; i < TimerNames.Length; i++)
        {
            if ((config.CardTimers & (1 << i)) == 0)
                continue;

            TimeSpan? left = i switch
            {
                < 3 => null,
                3 => TimeSpan.FromSeconds(WeatherSpan - (unix % WeatherSpan)),
                4 => Until(15),
                5 => Until(20),
                6 => Until(8, DayOfWeek.Tuesday),
                7 => new[] { Until(0), Until(12) }.Min(),
                _ => TimeSpan.FromSeconds(7200 - (unix % 7200)),
            };
            rows.Add(($"row:{TimerNames[i]}", Label($"row:{TimerNames[i]}", TimerNames[i]), TimerValue(i), left));
        }

        foreach (var timer in config.Countdowns)
        {
            var left = TimeSpan.FromSeconds(Math.Max(timer.Ends - unix, 0));
            rows.Add((OwnKey(timer), Label(OwnKey(timer), timer.Name), left > TimeSpan.Zero ? Wait(left) : "done", left));
        }

        // Game timers asked onto the card. Your own countdowns are there already.
        rows.AddRange(MyTimers()
            .Where(t => !t.Key.StartsWith("own:", StringComparison.Ordinal) && OptionsFor(t.Key).OnCard && t.Left != null)
            .Select(t => (t.Key, t.Name, t.Left == TimeSpan.Zero ? "now" : Ticking(t.Left!.Value), t.Left)));

        var within = TimeSpan.FromMinutes(config.StripWithin);
        var kept = rows.Where(r => config.StripWithin == 0 || r.Left == null || r.Left <= within);
        if (config.StripSoonestFirst)
            kept = kept.OrderBy(r => r.Left ?? TimeSpan.MaxValue);
        var shown = kept.ToList();
        stripKeys.Clear();
        stripKeys.AddRange(shown.Select(r => r.Key));
        stripLeft.Clear();
        stripLeft.AddRange(shown.Select(r => r.Left));
        return shown.Select(r => (r.Name, r.Value)).ToList();
    }

    // The strip's own right-click menu.
    private void DrawStripMenu()
    {
        // Says which timer it is, even once you've given it words of your own.
        MenuTitle(stripPicked.Length > 0 ? $"Timer: {UsualName(stripPicked)}" : "Editing: Timers");
        if (stripPicked.Length > 0)
        {
            RenameBox(stripPicked);
            ImGui.Spacing();
        }

        // A row with a time to run down leads with its warning; the clocks have none.
        var picked = stripKeys.IndexOf(stripPicked);
        var timed = stripPicked.Length > 0 && picked >= 0 && stripLeft[picked] != null;
        var tab = timed ? TabRow("stripwarn", "Warning", "Appearance", "Show", "Which") - 1 : TabRow("strip", "Appearance", "Show", "Which");
        switch (tab)
        {
            case -1:
                DrawWarnChoices(stripPicked);
                if (!stripPicked.StartsWith("row:", StringComparison.Ordinal))
                    DrawReminderBox(stripPicked);

                break;
            case 0:
                StripPreview();
                StripLook();
                break;
            case 1:
                Looks.Section("Where timers show", "the row of countdowns", "box", true);
                StripShowing();
                Looks.End();
                break;
            default:
                Looks.Section("Which timers", "the ones in that row", "1:27");
                StripWhich();
                Looks.End();
                break;
        }

        if (!MenuFoot("Puts this tab back as it started"))
            return;

        switch (tab)
        {
            case -1:
                UsualTimer(stripPicked, 0);
                UsualTimer(stripPicked, 1);
                break;
            case 0:
                config.ItemLooks.Remove("sky.strip");
                Usual(n => n is nameof(Configuration.StripNameColour) or nameof(Configuration.StripValueColour) or nameof(Configuration.StripBack)
                    or nameof(Configuration.StripSize) or nameof(Configuration.StripWeather));
                break;
            case 1:
                Usual(n => n is nameof(Configuration.StripPlace) or nameof(Configuration.StripWithin) or nameof(Configuration.StripSoonestFirst));
                break;
            default:
                Usual(n => n == nameof(Configuration.CardTimers));
                break;
        }
    }

    private void StripShowing()
    {
        var width = ImGui.GetFontSize() * 10f;


        void Choose(string label, string[] names, int now, Action<int> set)
        {
            ImGui.SetNextItemWidth(width);
            if (Chevrons.Combo(label, ref now, string.Join('\0', names) + "\0"))
            {
                set(now);
                saveConfig();
            }
        }

        Choose("Where##strip", new[] { "Under the card", "Above the card", "In the Lantern window", "Nowhere" },
            Math.Clamp(config.StripPlace, 0, 3), v => config.StripPlace = v);
        // Nowhere: there is nothing to choose for.
        if (config.StripPlace == StripNowhere)
            return;

        Choose("Show##strip", StripWithinChoices.Select(WithinName).ToArray(),
            Math.Max(Array.IndexOf(StripWithinChoices, config.StripWithin), 0), v => config.StripWithin = StripWithinChoices[v]);
        Choose("Order##strip", new[] { "As listed", "Soonest first" }, config.StripSoonestFirst ? 1 : 0,
            v => config.StripSoonestFirst = v == 1);
    }

    private void StripLook()
    {
        var width = ImGui.GetFontSize() * 10f;

        void Colour(string label, Vector4? chosen, Vector4 usual, Action<Vector4> set)
        {
            var colour = chosen ?? usual;
            if (!Looks.Colour(label, ref colour, ImGuiColorEditFlags.NoInputs))
                return;

            set(colour);
            saveConfig();
        }

        if (config.StripPlace == StripNowhere && !config.StripPinned)
            return;

        var onCard = config.StripPlace != StripInLantern;
        Looks.Next = new() { Size = config.StripSize, Colour = config.StripNameColour ?? config.CardDayText, Font = config.Look("sky.strip").Font };
        Looks.Section("Timers under the card", "the row of countdowns", "1:27");
        var size = config.StripSize;
        if (Sliders.Int("Size %##strip", ref size, 60, 180, "%d", width + ImGui.GetFrameHeight(), out var sized, 100))
            config.StripSize = size;
        if (sized)
            saveConfig();
        Colour("Names##strip", config.StripNameColour, new Vector4(0.82f, 0.79f, 0.96f, 1f), v => config.StripNameColour = v);
        Colour("Times##strip", config.StripValueColour, new Vector4(0.95f, 0.93f, 1f, 1f), v => config.StripValueColour = v);
        if (onCard)
            Colour("Background##strip", config.StripBack, CardNightColour, v => config.StripBack = v);
        var weather = config.StripWeather;
        if (onCard && ImGui.Checkbox("Show the weather##strip", ref weather))
        {
            config.StripWeather = weather;
            saveConfig();
        }

        Looks.End();
        if (Theme.SmallButton("Usual appearance##strip"))
        {
            (config.StripSize, config.StripNameColour, config.StripValueColour, config.StripBack) = (100, null, null, null);
            config.StripWeather = true;
            saveConfig();
        }
    }

    private void StripWhich()
    {
        for (var i = 0; i < TimerNames.Length; i++)
        {
            var bit = 1 << i;
            var on = (config.CardTimers & bit) != 0;
            if (ImGui.Checkbox($"{TimerNames[i]}##striptimer", ref on))
            {
                config.CardTimers = on ? config.CardTimers | bit : config.CardTimers & ~bit;
                saveConfig();
            }

            OwnWords($"row:{TimerNames[i]}");
        }

        // Game timers and your own countdowns can be renamed here too.
        var others = MyTimers().Select(t => t.Key).ToList();
        if (others.Count == 0)
            return;

        ImGui.Separator();
        foreach (var key in others)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(UsualName(key));
            OwnWords(key);
        }
    }

    // A box beside a timer's name for the words shown instead of it; empty leaves the usual name.
    private void OwnWords(string key)
    {
        ImGui.SameLine(ImGui.GetFontSize() * 14f);
        var text = config.TimerLabels.GetValueOrDefault(key) ?? string.Empty;
        // Stops short of the box it sits in, however long the name beside it.
        var room = Looks.Right is { } right
            ? right - ImGui.GetCursorScreenPos().X - (8f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale)
            : ImGui.GetFontSize() * 9f;
        ImGui.SetNextItemWidth(Math.Max(room, ImGui.GetFontSize() * 4f));
        if (ImGui.InputTextWithHint($"##words{key}", "Shown as...", ref text, 40))
        {
            if (text.Length == 0)
                config.TimerLabels.Remove(key);
            else
                config.TimerLabels[key] = text;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
            saveConfig();
    }
}
