using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace MapSidebar;

// The clocks and resets behind the sky card, and alarms on any of them. Server time is UTC.
public sealed partial class MapSidebarWindow
{
    // An Eorzea day is 4200 real seconds; weather changes every 8 Eorzea hours.
    private const long WeatherSpan = 1400;

    private static long UnixNow => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static string Wait(TimeSpan left) => left.TotalDays >= 1 ? $"{left.Days} d {left.Hours} h"
        : left.TotalHours >= 1 ? $"{(int)left.TotalHours} h {left.Minutes:00} min"
        : left.TotalMinutes >= 1 ? $"{left.Minutes} min {left.Seconds:00} s" : $"{left.Seconds} s";

    // Until the next time the server clock reads this, on any day or on one day of the week.
    private static TimeSpan Until(int hour, DayOfWeek? weekday = null)
    {
        var now = DateTime.UtcNow;
        var next = now.Date.AddHours(hour);
        while (next <= now || (weekday is { } day && next.DayOfWeek != day))
            next = next.AddDays(1);
        return next - now;
    }

    private static string EorzeaClock()
    {
        var seconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 144 / 7 / 1000;
        return $"{seconds / 3600 % 24:00}:{seconds / 60 % 60:00}";
    }

    // The timers that can be listed under the card, in the order of their bits in CardTimers.
    private static readonly string[] TimerNames =
    {
        "Eorzea time", "Your time", "Server time", "Next weather", "Daily reset", "Grand Company turn-ins",
        "Weekly reset", "More leve allowances", "Ocean fishing boarding",
    };

    private string ClockText(DateTime at, string day = "")
    {
        var shape = (config.Card12Hour ? "h:mm" : "HH:mm") + (config.CardSeconds ? ":ss" : string.Empty) + (config.Card12Hour ? " tt" : string.Empty);
        return day + at.ToString(shape, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static DateTime EorzeaNow(long? seconds = null) =>
        DateTime.UnixEpoch.AddSeconds(seconds ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 144 / 7 / 1000);

    private string TimerValue(int which)
    {
        var unix = UnixNow;
        return which switch
        {
            0 => ClockText(EorzeaNow()),
            1 => ClockText(DateTime.Now),
            2 => ClockText(DateTime.UtcNow),
            3 => Wait(TimeSpan.FromSeconds(WeatherSpan - (unix % WeatherSpan))),
            4 => Wait(Until(15)),
            5 => Wait(Until(20)),
            6 => Wait(Until(8, DayOfWeek.Tuesday)),
            7 => Wait(new[] { Until(0), Until(12) }.Min()),
            _ => Wait(TimeSpan.FromSeconds(7200 - (unix % 7200))),
        };
    }

    private string countdownName = string.Empty;
    private int countdownMinutes = 10;

    // Which clocks the card shows, as bits: Eorzea, yours, the server's. None ticked yet means the single one of old.
    private int ClocksShown() => config.CardClocks != 0 ? config.CardClocks : 1 << Math.Clamp(config.CardClock, 0, 2);

    private void DrawClockChoice()
    {
        var names = new[] { "Eorzea time", "Local time", "Server time" };
        var shown = string.Join(" \u00b7 ", new[] { "ET", "Local", "Server" }.Where((_, i) => (ClocksShown() & (1 << i)) != 0));
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 11f);
        if (!Chevrons.BeginCombo("Clock##clockshown", shown))
            return;

        // More than one can show at once, so the list stays open while you pick.
        for (var i = 0; i < names.Length; i++)
        {
            var on = (ClocksShown() & (1 << i)) != 0;
            if (!ImGui.Selectable($"{names[i]}##clock", on, ImGuiSelectableFlags.DontClosePopups))
                continue;

            var next = on ? ClocksShown() & ~(1 << i) : ClocksShown() | (1 << i);
            // The last one stays: a card with no time has its own switch.
            if (next == 0)
                continue;

            config.CardClocks = next;
            saveConfig();
        }

        ImGui.EndCombo();
    }

    // The card's right-click menu when the click is on the time.
    private void DrawTimeOptions()
    {
        void Toggle(string label, bool value, Action<bool> set)
        {
            if (!ImGui.Checkbox(label, ref value))
                return;
            set(value);
            saveConfig();
        }

        // Appearance leads; the numbers below are clock 0, timers 1, appearance 2, alarms 3.
        var tab = TabRow("time", "Appearance", "Clock", "Timers", "Alarms") switch { 0 => 2, 1 => 0, 2 => 1, _ => 3 };
        var width = ImGui.GetFontSize() * 9f;
        if (tab == 0)
        {
            Looks.Section("Clock", "how the time reads", "1:27");
            if (!config.CardTime)
            {
                Toggle("Show the time on the card##card", config.CardTime, v => config.CardTime = v);
            }
            else
            {
                DrawClockChoice();

                Toggle("12-hour clock##card", config.Card12Hour, v => config.Card12Hour = v);
                Toggle("Seconds##card", config.CardSeconds, v => config.CardSeconds = v);
                Toggle("Name the clock (ET, LT, ST)##card", config.CardClockName, v => config.CardClockName = v);
            }

            Looks.End();
        }
        else if (tab == 1)
        {
            Looks.Section("Where timers show", "the row of countdowns", "box", true);
            StripShowing();
            Looks.End();
            Looks.Section("Which timers", "the ones in that row", "1:27");
            StripWhich();
            Looks.End();
        }
        else if (tab == 2)
        {
            if (config.CardTime)
            {
                Looks.Next = new()
                {
                    Size = config.CardTimeSize, Colour = config.CardTimeColour ?? config.CardDayText,
                    Stroke = config.CardTimeEdge ?? config.CardTextEdge, StrokeWidth = config.CardTimeEdgeWidth ?? config.CardTextEdgeWidth,
                    Font = config.Look("sky.time").Font,
                };
                Looks.Section("The time", "the clock on the card", "1:27");
                var size = config.CardTimeSize;
                if (Sliders.Int("Size %##cardtime", ref size, 60, 220, "%d", width + ImGui.GetFrameHeight(), out var sized, new Configuration().CardTimeSize))
                    config.CardTimeSize = size;
                if (sized)
                    saveConfig();

                var colour = config.CardTimeColour ?? config.CardDayText ?? DayWords;
                if (Looks.Colour("Colour##cardtime", ref colour, ImGuiColorEditFlags.NoInputs))
                {
                    config.CardTimeColour = colour;
                    saveConfig();
                }

                if (config.CardTimeColour != null)
                {
                    ImGui.SameLine();
                    if (Theme.SmallButton("Usual##cardtimecolour"))
                    {
                        config.CardTimeColour = null;
                        saveConfig();
                    }
                }

                Looks.End();
                DrawPartStroke("cardtime", config.CardTimeEdge, config.CardTimeEdgeWidth,
                    (edge, thick) => (config.CardTimeEdge, config.CardTimeEdgeWidth) = (edge, thick));
            }

            ImGui.Spacing();
            StripLook();
        }
        else
        {
            ImGui.TextColored(Theme.AccentText, "Your own countdowns");
            Countdown? gone = null;
            for (var i = 0; i < config.Countdowns.Count; i++)
            {
                var timer = config.Countdowns[i];
                ImGui.TextUnformatted($"{timer.Name} ({timer.Minutes} min)");
                ImGui.SameLine();
                if (Theme.SmallButton($"Restart##countdown{i}"))
                {
                    (timer.Ends, timer.Rang) = (UnixNow + (timer.Minutes * 60L), false);
                    saveConfig();
                }

                ImGui.SameLine();
                if (Theme.SmallButton($"x##countdown{i}"))
                    gone = timer;
            }

            if (gone != null)
            {
                config.Countdowns.Remove(gone);
                saveConfig();
            }

            ImGui.SetNextItemWidth(width);
            ImGui.InputTextWithHint("##countdownname", "Timer name", ref countdownName, 30);
            ImGui.SetNextItemWidth(width);
            if (ImGui.InputInt("minutes##countdown", ref countdownMinutes))
                countdownMinutes = Math.Clamp(countdownMinutes, 1, 10080);
            if (Theme.Button("Add timer"))
            {
                var name = countdownName.Trim();
                config.Countdowns.Add(new Countdown
                {
                    Name = name.Length > 0 ? name : $"Timer {config.Countdowns.Count + 1}",
                    Minutes = countdownMinutes, Ends = UnixNow + (countdownMinutes * 60L),
                });
                countdownName = string.Empty;
                saveConfig();
                log.Information("[Alert] Countdown added for {0} minutes.", countdownMinutes);
            }

            ImGui.Separator();
            if (Chevrons.Tree("Alarms##cardtimemenu"))
            {
                DrawAlarms();
                ImGui.TreePop();
            }
        }
    }

    private List<string> AllTimers()
    {
        var unix = UnixNow;
        var every = TimeSpan.FromSeconds(7200 - (unix % 7200));
        return new List<string>
        {
            $"{Label("row:Eorzea time", "Eorzea time")}  {EorzeaClock()}",
            $"{Label("row:Your time", "Your time")}  {DateTime.Now:ddd HH:mm}",
            $"{Label("row:Server time", "Server time")}  {DateTime.UtcNow:ddd HH:mm}",
            string.Empty,
            $"{Label("row:Next weather", "Next weather")}  {Wait(TimeSpan.FromSeconds(WeatherSpan - (unix % WeatherSpan)))}",
            $"{Label("row:Daily reset", "Daily reset")}  {Wait(Until(15))}",
            $"{Label("row:Grand Company turn-ins", "Grand Company turn-ins")}  {Wait(Until(20))}",
            $"{Label("row:Weekly reset", "Weekly reset")}  {Wait(Until(8, DayOfWeek.Tuesday))}",
            $"{Label("row:More leve allowances", "More leve allowances")}  {Wait(new[] { Until(0), Until(12) }.Min())}",
            $"{Label("row:Ocean fishing boarding", "Ocean fishing boarding")}  {Wait(every)}",
        };
    }

    // The weather now and the next few for the zone you're in, each with its picture.
    private void DrawForecast(string now, int nowIcon)
    {
        var sheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Weather>(Dalamud.Game.ClientLanguage.English);
        var side = new Vector2(ImGui.GetTextLineHeight() * 1.3f);
        void Row(int icon, string text)
        {
            if (icon > 0 && Plugin.Textures.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup((uint)icon)).TryGetWrap(out var picture, out _))
                ImGui.Image(picture.Handle, side = new Vector2(picture.Width / 2f));
            else
                ImGui.Dummy(side);
            ImGui.SameLine();
            ImGui.TextUnformatted(text);
        }

        if (!Hint.Begin("tip:forecast", "Weather forecast"))
            return;
        Row(nowIcon, $"Now: {now}");
        var unix = UnixNow;
        var start = unix - (unix % WeatherSpan);
        for (var i = 1; i <= 4; i++)
        {
            var at = start + (i * WeatherSpan);
            var name = Sky.Weather(at / 175, clientState.TerritoryType, dataManager);
            if (name.Length == 0)
                continue;

            var row = sheet.FirstOrDefault(w => w.Name.ExtractText() == name);
            var shown = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Weather>().GetRowOrDefault(row.RowId)?.Name.ExtractText() ?? name;
            Row(row.Icon, $"In {Wait(TimeSpan.FromSeconds(at - unix))}: {shown}");
        }

        ImGui.EndTooltip();
    }

    // The minute a clock is on, counted from the start of its time so it only ever rises.
    private static long MinuteOf(AlarmClock clock) => clock switch
    {
        AlarmClock.Eorzea => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 144 / 7 / 1000 / 60,
        AlarmClock.Local => DateTime.Now.Ticks / TimeSpan.TicksPerMinute,
        _ => DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute,
    };

    private readonly long[] alarmMinute = new long[3];

    // Rings any alarm whose minute has come since the last look, so a loading screen doesn't swallow it.
    private void AlarmTick()
    {
        foreach (var timer in config.Countdowns.Where(c => !c.Rang && c.Ends <= UnixNow))
        {
            timer.Rang = true;
            if (Reminds(OwnKey(timer)))
                Tell(OwnKey(timer), $"{timer.Name}: time's up.");
            log.Information("[Alert] Countdown finished: {0} minutes.", timer.Minutes);
            saveConfig();
        }

        foreach (var clock in Enum.GetValues<AlarmClock>())
        {
            var now = MinuteOf(clock);
            var last = alarmMinute[(int)clock];
            alarmMinute[(int)clock] = now;
            if (last == 0 || now <= last || config.Alarms.Count == 0)
                continue;

            for (var minute = Math.Max(last + 1, now - 60); minute <= now; minute++)
            {
                foreach (var alarm in config.Alarms.Where(a => a.On && a.Clock == clock && (a.Hour * 60) + a.Minute == minute % 1440).ToList())
                {
                    var name = alarm.Label.Length > 0 ? alarm.Label : "Alarm";
                    Extras?.Alarm($"{name}: it's {alarm.Hour:00}:{alarm.Minute:00} {ClockName(clock)}.");
                    log.Information("[Alert] Alarm at {0:00}:{1:00} {2}.", alarm.Hour, alarm.Minute, clock);
                    if (!alarm.Repeat)
                        alarm.On = false;
                    saveConfig();
                }
            }
        }
    }

    private static string ClockName(AlarmClock clock) => clock switch
    {
        AlarmClock.Eorzea => "Eorzea time",
        AlarmClock.Local => "your time",
        _ => "server time",
    };

    private int alarmClock, alarmHour = 12, alarmMinutes;
    private string alarmLabel = string.Empty;
    private bool alarmRepeat;

    /// <summary>The alarms and the form to add one; shown from the card and in Settings.</summary>
    public void DrawAlarms()
    {
        var chime = config.AlarmSound;
        if (ImGui.Checkbox("Sound with alarms##alarmsound", ref chime))
        {
            config.AlarmSound = chime;
            saveConfig();
        }

        Alarm? gone = null;
        for (var i = 0; i < config.Alarms.Count; i++)
        {
            var alarm = config.Alarms[i];
            var on = alarm.On;
            if (ImGui.Checkbox($"##alarmon{i}", ref on))
            {
                alarm.On = on;
                saveConfig();
            }

            ImGui.SameLine();
            ImGui.TextUnformatted($"{alarm.Hour:00}:{alarm.Minute:00} {ClockName(alarm.Clock)}{(alarm.Repeat ? ", every day" : string.Empty)}"
                + (alarm.Label.Length > 0 ? $"  \u00b7  {alarm.Label}" : string.Empty));
            ImGui.SameLine();
            if (Theme.SmallButton($"x##alarm{i}"))
                gone = alarm;
        }

        if (gone != null)
        {
            config.Alarms.Remove(gone);
            saveConfig();
        }

        if (config.Alarms.Count == 0)
            ImGui.TextDisabled("No alarms yet.");

        var width = ImGui.GetFontSize() * 6f;
        ImGui.SetNextItemWidth(width * 1.8f);
        Chevrons.Combo("##alarmclock", ref alarmClock, "Eorzea time\0Your time\0Server time\0");
        ImGui.SetNextItemWidth(width);
        if (ImGui.InputInt("hour##alarm", ref alarmHour))
            alarmHour = (alarmHour + 24) % 24;
        ImGui.SetNextItemWidth(width);
        if (ImGui.InputInt("minute##alarm", ref alarmMinutes))
            alarmMinutes = (alarmMinutes + 60) % 60;
        ImGui.SetNextItemWidth(width * 1.8f);
        ImGui.InputTextWithHint("##alarmlabel", "What's it for? (optional)", ref alarmLabel, 40);
        ImGui.Checkbox("Every day##alarm", ref alarmRepeat);
        if (Theme.Button("Set alarm"))
        {
            config.Alarms.Add(new Alarm
            {
                Clock = (AlarmClock)alarmClock, Hour = Math.Clamp(alarmHour, 0, 23), Minute = Math.Clamp(alarmMinutes, 0, 59),
                Label = alarmLabel.Trim(), Repeat = alarmRepeat,
            });
            alarmLabel = string.Empty;
            saveConfig();
        }
    }
}
