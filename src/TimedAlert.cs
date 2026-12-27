using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>Warns a few minutes before a ticked fish or gathering item that is only there some of the time comes up.</summary>
public sealed class TimedAlert
{
    // Real seconds in an Eorzea hour.
    private const double Hour = 175;

    private readonly IDataManager data;
    private readonly IChatGui chat;
    private readonly IToastGui toasts;
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly FishTimes fishTimes;
    private readonly Stopwatch timer = Stopwatch.StartNew();
    private readonly Dictionary<uint, List<(double Start, double Length)>> windows = new();

    public TimedAlert(IDataManager data, IChatGui chat, IToastGui toasts, Configuration config, IPluginLog log)
    {
        this.data = data;
        this.chat = chat;
        this.toasts = toasts;
        this.config = config;
        this.log = log;
        fishTimes = new FishTimes(data);
    }

    public static bool TimedFish(uint item) => FishTips.Of(item) is { } tip
        && (tip.Window.Length == 2 || tip.Weather.Length > 0 || tip.WeatherBefore.Length > 0);

    /// <summary>The Eorzea hours a node area is up for; none means it always is.</summary>
    public List<(double Start, double Length)> Windows(uint nodeBase)
    {
        if (windows.TryGetValue(nodeBase, out var found))
            return found;

        found = new List<(double, double)>();
        var transient = data.GetExcelSheet<GatheringPointTransient>();
        foreach (var point in data.GetExcelSheet<GatheringPoint>().Where(p => p.GatheringPointBase.RowId == nodeBase))
        {
            if (transient.GetRowOrDefault(point.RowId) is not { } times)
                continue;

            // Ephemeral nodes give a start and an end; unspoiled and legendary ones a table of starts and lengths.
            if (times.EphemeralStartTime != 65535 && times.EphemeralEndTime != 65535
                && times.EphemeralStartTime != times.EphemeralEndTime)
            {
                var from = Clock(times.EphemeralStartTime);
                found.Add((from, (Clock(times.EphemeralEndTime) - from + 24) % 24));
            }

            if (times.GatheringRarePopTimeTable.ValueNullable is { } table)
            {
                for (var i = 0; i < table.StartTime.Count; i++)
                {
                    // 65535 marks an unused slot. A length is written like a time: 200 is two hours.
                    if (table.StartTime[i] != 65535 && table.Duration[i] > 0)
                        found.Add((Clock(table.StartTime[i]), Clock(table.Duration[i])));
                }
            }
        }

        return windows[nodeBase] = found.Distinct().ToList();
    }

    private static double Clock(ushort written) => (written / 100) + (written % 100 / 60.0);

    /// <summary>Whether it is up now, and how long until that changes.</summary>
    public FishTimes.State Of(WatchedItem item)
    {
        if (item.Nodes.Count == 0)
        {
            return FishTips.Of(item.Item) is { } tip
                ? fishTimes.Of(item.Item, item.Territory, tip)
                : new FishTimes.State(false, null);
        }

        var hour = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 / Hour % 24;
        var up = false;
        double? change = null;
        foreach (var (start, length) in item.Nodes.SelectMany(Windows))
        {
            var since = (hour - start + 24) % 24;
            var here = since < length;
            var hours = here ? length - since : 24 - since;
            // Up in any window counts as up; otherwise the soonest one to open.
            if (here && !up)
                (up, change) = (true, hours);
            else if (here == up && (change == null || (here ? hours > change : hours < change)))
                change = hours;
        }

        return new FishTimes.State(up, change is { } left ? TimeSpan.FromSeconds(left * Hour) : null);
    }

    /// <summary>
    /// For a node item that is only there some of the time: whether it's up, how long until that changes, and how
    /// much of the window (or of the wait) has gone by, from 0 to 1.
    /// </summary>
    public (bool Up, TimeSpan Left, float Gone) Progress(IReadOnlyCollection<uint> nodes)
    {
        var hour = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 / Hour % 24;
        var up = false;
        double left = 24, since = 24, gone = 0;
        foreach (var (start, length) in nodes.SelectMany(Windows))
        {
            var into = (hour - start + 24) % 24;
            if (into < length)
            {
                if (!up || length - into > left)
                    (up, left, gone) = (true, length - into, into / length);
                continue;
            }

            if (up)
                continue;

            left = Math.Min(left, 24 - into);
            since = Math.Min(since, into - length);
        }

        if (!up)
            gone = since / Math.Max(since + left, 0.01);
        return (up, TimeSpan.FromSeconds(left * Hour), (float)gone);
    }

    public string ItemName(uint id) =>
        data.GetExcelSheet<Item>().GetRowOrDefault(id)?.Name.ExtractText() is { Length: > 0 } name ? name : $"Item {id}";

    public string ZoneName(uint territory) =>
        data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "another zone";

    public void Tick()
    {
        if (!config.TimedAlerts || timer.ElapsedMilliseconds < 2000)
            return;

        timer.Restart();
        var now = DateTime.UtcNow;
        var changed = false;
        foreach (var item in config.Watched.ToList())
        {
            var state = Of(item);
            var soon = state.Up || (state.Change is { } wait && wait.TotalMinutes <= config.AlertLeadMinutes);
            if (!soon)
            {
                changed |= config.TimedTold.Remove(item.Item);
                continue;
            }

            // Kept in the config so a reload doesn't repeat it. An Eorzea day is 70 minutes.
            if (config.TimedTold.TryGetValue(item.Item, out var told) && now - told < TimeSpan.FromMinutes(70))
                continue;

            config.TimedTold[item.Item] = now;
            changed = true;
            var when = state.Up ? "is up now"
                : $"comes up in {Math.Max(1, (int)Math.Ceiling(state.Change!.Value.TotalMinutes))} min";
            var message = $"{ItemName(item.Item)} {when} in {ZoneName(item.Territory)}.";
            chat.Say(message);
            toasts.ShowNormal(message);
            if (config.TimedAlertSound)
                UIGlobals.PlayChatSoundEffect(6);
            log.Information("[Alerts] {0}", message);
        }

        if (changed)
            Plugin.PluginInterface.SavePluginConfig(config);
    }
}
