using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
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
        new("deliveries", "Custom deliveries reset", "The week's delivery allowances come back", () => Until(8, DayOfWeek.Tuesday)),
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

    // One card to a timer, the soonest at the top and the time out on the right.
    private void DrawTimerSection()
    {
        var rows = config.ListTimers.Select(id => GameTimers().FirstOrDefault(t => t.Id == id)).OfType<GameTimer>()
            .Select(t => (Key: t.Id, Name: Label(t.Id, t.Name), Left: t.Next(), Game: (GameTimer?)t, Own: (Countdown?)null))
            .Concat(config.Countdowns.Select(c => (Key: OwnKey(c), Name: Label(OwnKey(c), c.Name),
                Left: (TimeSpan?)TimeSpan.FromSeconds(Math.Max(c.Ends - UnixNow, 0)), Game: (GameTimer?)null, Own: (Countdown?)c)))
            // The ones that can't be told just now go last.
            .OrderBy(r => r.Left ?? TimeSpan.MaxValue)
            .ToList();

        GameTimer? dropped = null;
        Countdown? droppedOwn = null;
        foreach (var row in rows)
        {
            if (!DrawTimerCard(row.Key, row.Name, row.Left, row.Game, row.Own))
                continue;

            (dropped, droppedOwn) = (row.Game, row.Own);
        }

        if (dropped != null)
        {
            config.ListTimers.Remove(dropped.Id);
            config.TimerBells.Remove(dropped.Id);
            saveConfig();
        }

        if (droppedOwn != null)
        {
            config.Countdowns.Remove(droppedOwn);
            saveConfig();
        }

        DrawTimerAdding();
    }

    private static string ShortWait(TimeSpan wait) =>
        wait.TotalDays >= 1 ? $"{(int)wait.TotalDays}d {wait.Hours}h"
        : wait.TotalHours >= 1 ? $"{(int)wait.TotalHours}h {wait.Minutes}m"
        : wait.TotalMinutes >= 1 ? $"{wait.Minutes}m"
        : $"{wait.Seconds}s";

    // True when it is to be taken off the list.
    private bool DrawTimerCard(string key, string name, TimeSpan? left, GameTimer? game, Countdown? own)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var size = ImGui.GetFrameHeight() * 0.85f;
        var pad = 6f * scale;
        var gap = 7f * scale;
        var line = ImGui.GetTextLineHeight();
        var under = left == null ? game?.Id == "fete" ? "visit the Firmament" : "not known yet"
            : key == "deliveries" && clientState.IsLoggedIn ? $"{DeliveriesLeft()} left to use" : string.Empty;
        var height = MathF.Max(size, under.Length > 0 ? line * 2f : line) + (pad * 2f);
        var at = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(at, at + new Vector2(width, height), ImGui.GetColorU32(Theme.GlassHover), 6f * scale);
        var gone = false;
        ImGui.PushID(key);

        var warning = Warning(key, left);
        var look = OptionsFor(key).WarnLook;
        var speed = OptionsFor(key).WarnSpeed;
        var tint = WarnTint(key);
        var effect = warning ? OptionsFor(key).WarnText : 0;
        if (warning)
            WarnUnder(look, at, new Vector2(width, height), speed, tint, WarnShare(key, left!.Value));

        ImGui.SetCursorScreenPos(at + new Vector2(pad, (height - size) / 2f));
        var iconVertex = draw.VtxBuffer.Size;
        var iconMiddle = ImGui.GetCursorScreenPos() + new Vector2(size / 2f);
        if (own != null)
        {
            if (Theme.AccentIcon("##again", FontAwesomeIcon.Undo, Theme.Muted, Theme.AccentText, size))
            {
                (own.Ends, own.Rang) = (UnixNow + (own.Minutes * 60L), false);
                saveConfig();
            }

            if (ImGui.IsItemHovered())
                Hint.Text("Start again\nRight-click for options");
            OpenMenuOnRightClick(key);
        }
        else
        {
            var belled = Reminds(key);
            if (Theme.AccentIcon("##bell", belled ? FontAwesomeIcon.Bell : FontAwesomeIcon.BellSlash, belled ? Theme.AccentText : Theme.Muted, Theme.AccentText, size))
                SetReminds(key, !belled);
            if (ImGui.IsItemHovered())
                Hint.Text((belled ? "You'll be told. Click to stop." : "Tell me when") + "\nRight-click for options");
            OpenMenuOnRightClick(key);
        }

        if (warning && look == WarnBell)
            WarnRing(iconVertex, iconMiddle, speed);

        var ready = left == TimeSpan.Zero;
        var time = left is not { } wait ? string.Empty : ready ? "Ready" : ShortWait(wait);
        var timeSize = ImGui.CalcTextSize(time);
        var closeAt = at.X + width - pad - size;
        var timeAt = new Vector2(closeAt - gap - timeSize.X - (ready ? pad : 0f), at.Y + ((height - line) / 2f));
        var textAt = new Vector2(at.X + pad + size + gap, at.Y + ((height - (under.Length > 0 ? line * 2f : line)) / 2f));

        // Everything between the two buttons is the card itself: click to go there, right-click for options.
        ImGui.SetCursorScreenPos(new Vector2(textAt.X, at.Y));
        ImGui.InvisibleButton("##card", new Vector2(MathF.Max(closeAt - gap - textAt.X, 1f), height));
        var goes = game != null && GoesSomewhere(key);
        if (goes && ImGui.IsItemClicked())
            GoToTimer(key);
        if (ImGui.IsItemHovered())
            Hint.Text(game == null ? $"{name}\nRight-click for options"
                : goes ? $"{name}: {game.What}\nClick to go there, right-click for options"
                : $"{name}: {game.What}\nRight-click for options");
        if (DrawTimerMenu(key, own?.Name ?? game!.Name))
            gone = true;

        draw.PushClipRect(textAt with { Y = at.Y }, new Vector2(timeAt.X - gap, at.Y + height), true);
        WarnText(textAt, ImGui.GetColorU32(Theme.Text), name, effect, OptionsFor(key));
        if (under.Length > 0)
            draw.AddText(textAt + new Vector2(0f, line), ImGui.GetColorU32(Theme.Muted), under);
        draw.PopClipRect();

        if (ready)
        {
            var edge = new Vector2(pad, 1f * scale);
            draw.AddRectFilled(timeAt - edge, timeAt + timeSize + edge, ImGui.GetColorU32(Theme.Green), 8f * scale);
            WarnText(timeAt, ImGui.GetColorU32(new Vector4(0.07f, 0.19f, 0.12f, 1f)), time, effect, OptionsFor(key));
        }
        else if (warning && look == WarnBell)
        {
            var edge = new Vector2(6f * scale, 1f * scale);
            draw.AddRectFilled(timeAt - edge, timeAt + timeSize + edge, ImGui.GetColorU32(tint), 8f * scale);
            WarnText(timeAt, ImGui.GetColorU32(WarnInk(tint)), time, effect, OptionsFor(key));
        }
        else if (time.Length > 0)
        {
            WarnText(timeAt, ImGui.GetColorU32(Theme.AccentText), time, effect, OptionsFor(key));
        }

        if (warning)
            WarnOver(look, at, new Vector2(width, height), WarnShare(key, left!.Value), speed, tint);

        ImGui.SetCursorScreenPos(new Vector2(closeAt, at.Y + ((height - size) / 2f)));
        if (Theme.AccentIcon("##drop", FontAwesomeIcon.Times, Theme.Muted, Theme.AccentText, size))
            gone = true;

        ImGui.PopID();
        ImGui.SetCursorScreenPos(at);
        ImGui.Dummy(new Vector2(width, height));
        return gone;
    }

    // The button at a card's left end opens the same menu as the card itself.
    private static void OpenMenuOnRightClick(string key)
    {
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup($"##timermenu{key}");
    }

    private string timerSearch = string.Empty;
    private bool ownTimerOpen, ownTimerOther;

    // Two buttons under the cards; the one for your own swaps them for a little form.
    private void DrawTimerAdding()
    {
        if (ownTimerOpen)
        {
            DrawOwnTimerForm();
            return;
        }

        var spare = GameTimers().Where(t => !config.ListTimers.Contains(t.Id)).ToList();
        var width = ImGui.GetContentRegionAvail().X;
        var half = spare.Count > 0 ? (width - ImGui.GetStyle().ItemSpacing.X) / 2f : width;
        if (spare.Count > 0)
        {
            if (Theme.Button("+ Game timer##addgame", new Vector2(half, 0f)))
                ImGui.OpenPopup("##addtimer");
            ImGui.SameLine();
        }

        if (Theme.Button("+ My own##addown", new Vector2(half, 0f)))
            ownTimerOpen = true;

        if (!ImGui.BeginPopup("##addtimer"))
            return;

        // Ready to type into as soon as it opens.
        if (ImGui.IsWindowAppearing())
        {
            timerSearch = string.Empty;
            ImGui.SetKeyboardFocusHere();
        }

        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 14f);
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
                Hint.Text(timer.What);
        }

        Hint.MenuRow();
        ImGui.EndPopup();
    }

    private void DrawOwnTimerForm()
    {
        ImGui.TextUnformatted("New timer");
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##ownname", "Timer name", ref countdownName, 30);

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var each = (ImGui.GetContentRegionAvail().X - (spacing * 4f)) / 5f;
        foreach (var (label, minutes) in new[] { ("5m", 5), ("10m", 10), ("30m", 30), ("1h", 60) })
        {
            if (Theme.Button($"{label}##own", new Vector2(each, 0f), !ownTimerOther && countdownMinutes == minutes))
                (countdownMinutes, ownTimerOther) = (minutes, false);
            ImGui.SameLine();
        }

        if (Theme.Button("Other##own", new Vector2(each, 0f), ownTimerOther))
            ownTimerOther = true;

        if (ownTimerOther)
        {
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 6f);
            if (ImGui.InputInt("minutes##own", ref countdownMinutes))
                countdownMinutes = Math.Clamp(countdownMinutes, 1, 10080);
        }

        var half = (ImGui.GetContentRegionAvail().X - spacing) / 2f;
        if (Theme.Button("Start timer##own", new Vector2(half, 0f)))
        {
            var name = countdownName.Trim();
            config.Countdowns.Add(new Countdown
            {
                Name = name.Length > 0 ? name : $"Timer {config.Countdowns.Count + 1}",
                Minutes = countdownMinutes, Ends = UnixNow + (countdownMinutes * 60L),
            });
            countdownName = string.Empty;
            ownTimerOpen = false;
            saveConfig();
        }

        ImGui.SameLine();
        if (Theme.Button("Cancel##own", new Vector2(half, 0f)))
            ownTimerOpen = false;
    }
}
