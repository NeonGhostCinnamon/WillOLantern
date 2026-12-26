using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace MapSidebar;

// "Timers" under Tools: the game's own resets and events, the ones you pick, with a bell if you want telling.
public sealed partial class MapSidebarWindow
{
    // Next is how long until it, or null when it can't be known just now. Server time is UTC.
    private sealed record GameTimer(string Id, string Name, string What, Func<TimeSpan?> Next);

    private List<GameTimer>? gameTimers;

    private List<GameTimer> GameTimers() => gameTimers ??= new List<GameTimer>
    {
        new("daily", "Daily reset", "Roulettes, Mini Cactpot and other dailies", () => Until(15)),
        new("weekly", "Weekly reset", "Tomestone caps, Custom Deliveries and other weeklies", () => Until(8, DayOfWeek.Tuesday)),
        new("jumbo", "Jumbo Cactpot draw", "Gold Saucer, weekly, at your region's time", JumboDraw),
        new("fashion", "Fashion Report judging", "Opens Friday, closes with the weekly reset", () => Until(8, DayOfWeek.Friday)),
        new("gate", "Gold Saucer GATE", "Every 20 minutes", () => Every(1200)),
        new("ocean", "Ocean fishing boarding", "Every two hours", () => Every(7200)),
        new("gc", "Grand Company turn-ins", "Supply and provisioning missions", () => Until(20)),
        new("leve", "Leve allowances", "Three more, twice a day", () => new[] { Until(0), Until(12) }.Min()),
        new("weather", "Next weather", "Every eight Eorzea hours", () => Every(WeatherSpan)),
        new("fete", "Firmament F\u00eate", "Visit the Firmament (Ishgard restoration) with your duty list showing and the time is saved here. "
            + "F\u00eates then come every two hours, but only while that day's run lasts", NextFete),
        new("retainer", "Retainer venture back", "The first one due; ring a summoning bell once", NextRetainer),
    };

    private static TimeSpan Every(long seconds) => TimeSpan.FromSeconds(seconds - (UnixNow % seconds));

    // The draw is at a fixed server time for each region.
    private TimeSpan? JumboDraw() =>
        objectTable.LocalPlayer?.HomeWorld.ValueNullable?.DataCenter.ValueNullable?.Region.RowId switch
        {
            1u => Until(12, DayOfWeek.Saturday),
            2u => Until(2, DayOfWeek.Sunday),
            3u => Until(19, DayOfWeek.Saturday),
            4u => Until(9, DayOfWeek.Saturday),
            _ => null,
        };

    private static unsafe TimeSpan? NextRetainer()
    {
        var retainers = RetainerManager.Instance();
        if (retainers == null)
            return null;

        long soonest = 0;
        foreach (var retainer in retainers->Retainers)
        {
            if (retainer.RetainerId != 0 && retainer.VentureId != 0 && (soonest == 0 || retainer.VentureComplete < soonest))
                soonest = retainer.VentureComplete;
        }

        return soonest == 0 ? null : TimeSpan.FromSeconds(Math.Max(soonest - UnixNow, 0));
    }

    private readonly Dictionary<string, TimeSpan> lastLeft = new();
    private long timerLook;

    // Reminds as each timer crosses the time you asked to be told at. A countdown's own end is rung by AlarmTick.
    private void TimerBellTick()
    {
        if (Environment.TickCount64 - timerLook < 1000)
            return;
        timerLook = Environment.TickCount64;
        FeteTick();

        foreach (var (key, name, next) in MyTimers().ToList())
        {
            if (next is not { } left || !Reminds(key))
            {
                lastLeft.Remove(key);
                continue;
            }

            var lead = TimeSpan.FromMinutes(OptionsFor(key).Before);
            var own = key.StartsWith("own:", StringComparison.Ordinal);
            if (lastLeft.TryGetValue(key, out var before))
            {
                if (lead > TimeSpan.Zero && before > lead && left <= lead && left > TimeSpan.Zero)
                    Tell(key, $"{name} in {OptionsFor(key).Before} min.");
                else if (lead == TimeSpan.Zero && !own
                    && (left > before + TimeSpan.FromSeconds(30) && before < TimeSpan.FromSeconds(30) || left == TimeSpan.Zero && before > TimeSpan.Zero))
                    Tell(key, $"{name}: it's time.");
            }

            lastLeft[key] = left;
        }
    }

    // For the row's name: whichever of your timers is nearly due, soonest first. GATEs come round so often
    // that they're only worth mentioning in their last two minutes.
    private string TimerSoon()
    {
        var due = MyTimers()
            .Where(t => OptionsFor(t.Key).OnRow && t.Left is { } left && left > TimeSpan.Zero
                && left <= TimeSpan.FromMinutes(t.Key == "gate" ? 2 : 5))
            .OrderBy(t => t.Left)
            .FirstOrDefault();
        if (due.Left is not { } wait)
            return string.Empty;

        return wait.TotalSeconds < 60 ? $" \u00b7 {due.Name} now" : $" \u00b7 {due.Name} in {(int)Math.Ceiling(wait.TotalMinutes)} min";
    }

    private void DrawTimerSection()
    {
        var size = ImGui.GetFrameHeight() * 0.85f;
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        string? gone = null;
        foreach (var timer in config.ListTimers.Select(id => GameTimers().FirstOrDefault(t => t.Id == id)).OfType<GameTimer>())
        {
            var belled = Reminds(timer.Id);
            if (Theme.AccentIcon($"##bell{timer.Id}", FontAwesomeIcon.Bell, belled ? Theme.AccentText : Theme.Muted, Theme.AccentText, size))
            {
                SetReminds(timer.Id, !belled);
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(belled ? "You'll be told. Click to stop." : "Tell me when");

            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.TextUnformatted(Label(timer.Id, timer.Name));
            var left = timer.Next();
            ImGui.TextColored(Theme.Muted, left is not { } wait ? timer.Id == "fete" ? "visit the Firmament" : "not known yet" : wait == TimeSpan.Zero ? "now" : $"in {Wait(wait)}");
            ImGui.EndGroup();
            if (GoesSomewhere(timer.Id) && ImGui.IsItemClicked())
                GoToTimer(timer.Id);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(GoesSomewhere(timer.Id)
                    ? $"{timer.What}\nClick to go there, right-click for options"
                    : $"{timer.What}\nRight-click for options");
            if (DrawTimerMenu(timer.Id, timer.Name))
                gone = timer.Id;

            ImGui.SameLine(Math.Max(ImGui.GetContentRegionMax().X - size - scale, 0f));
            if (Theme.AccentIcon($"##drop{timer.Id}", FontAwesomeIcon.Times, Theme.Muted, Theme.AccentText, size))
                gone = timer.Id;
        }

        if (gone != null)
        {
            config.ListTimers.Remove(gone);
            config.TimerBells.Remove(gone);
            saveConfig();
        }

        DrawOwnCountdowns(size, scale);

        var spare = GameTimers().Where(t => !config.ListTimers.Contains(t.Id)).ToList();
        if (spare.Count == 0)
            return;

        ImGui.SetNextItemWidth(-1f);
        if (!Chevrons.BeginCombo("##addtimer", "Add a game timer"))
            return;

        // Ready to type into as soon as it opens.
        if (ImGui.IsWindowAppearing())
        {
            timerSearch = string.Empty;
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##timersearch", "Search...", ref timerSearch, 40);
        Theme.ClearBox(ref timerSearch);
        var found = spare.Where(t => t.Name.Contains(timerSearch.Trim(), StringComparison.OrdinalIgnoreCase)
            || t.What.Contains(timerSearch.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0)
            ImGui.TextColored(Theme.Muted, "No timer by that name.");

        foreach (var timer in found)
        {
            if (ImGui.Selectable(timer.Name))
            {
                config.ListTimers.Add(timer.Id);
                saveConfig();
                log.Information("[Lists] Timer added: {0}.", timer.Name);
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(timer.What);
        }

        ImGui.EndCombo();
    }

    private string timerSearch = string.Empty;

    // Your own countdowns, the same ones the card lists.
    private void DrawOwnCountdowns(float size, float scale)
    {
        Countdown? gone = null;
        for (var i = 0; i < config.Countdowns.Count; i++)
        {
            var timer = config.Countdowns[i];
            if (Theme.AccentIcon($"##again{i}", FontAwesomeIcon.Undo, Theme.Muted, Theme.AccentText, size))
            {
                (timer.Ends, timer.Rang) = (UnixNow + (timer.Minutes * 60L), false);
                saveConfig();
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Start again");

            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.TextUnformatted(Label(OwnKey(timer), timer.Name));
            var left = timer.Ends - UnixNow;
            ImGui.TextColored(Theme.Muted, left > 0 ? $"in {Wait(TimeSpan.FromSeconds(left))}" : "done");
            ImGui.EndGroup();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Right-click for options");
            if (DrawTimerMenu(OwnKey(timer), timer.Name))
                gone = timer;

            ImGui.SameLine(Math.Max(ImGui.GetContentRegionMax().X - size - scale, 0f));
            if (Theme.AccentIcon($"##dropown{i}", FontAwesomeIcon.Times, Theme.Muted, Theme.AccentText, size))
                gone = timer;
        }

        if (gone != null)
        {
            config.Countdowns.Remove(gone);
            saveConfig();
        }

        if (!Chevrons.Tree("Your own timer##owntimer"))
            return;

        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##ownname", "Timer name", ref countdownName, 30);
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 6f);
        if (ImGui.InputInt("minutes##own", ref countdownMinutes))
            countdownMinutes = Math.Clamp(countdownMinutes, 1, 10080);
        if (Theme.Button("Add timer##own"))
        {
            var name = countdownName.Trim();
            config.Countdowns.Add(new Countdown
            {
                Name = name.Length > 0 ? name : $"Timer {config.Countdowns.Count + 1}",
                Minutes = countdownMinutes, Ends = UnixNow + (countdownMinutes * 60L),
            });
            countdownName = string.Empty;
            saveConfig();
        }

        ImGui.TreePop();
    }
}
