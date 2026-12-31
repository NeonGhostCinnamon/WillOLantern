using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Dalamud.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Firmament Fêtes: the game only says when the next one is on the duty list while you're there, so that is
// read and saved, and counted on from in two-hour steps for the rest of that day's run.
public sealed partial class MapSidebarWindow
{
    private const long FeteGap = 7200;
    private bool feteLogged;

    private bool InFirmament() => dataManager.GetExcelSheet<TerritoryType>(ClientLanguage.English)
        .GetRowOrDefault(clientState.TerritoryType)?.PlaceName.ValueNullable?.Name.ExtractText() == "The Firmament";

    // A run is twelve Fêtes; past that the saved time says nothing.
    private TimeSpan? NextFete()
    {
        if (config.FeteAt == 0)
            return null;

        var past = UnixNow - config.FeteAt;
        if (past <= 0)
            return TimeSpan.FromSeconds(-past);

        var next = config.FeteAt + (((past + FeteGap - 1) / FeteGap) * FeteGap);
        // The one read may have been a later session of the run, leaving fewer to count on.
        return next >= config.FeteAt + ((13 - Math.Clamp(config.FeteSession, 1, 12)) * FeteGap) ? null : TimeSpan.FromSeconds(next - UnixNow);
    }

    private unsafe void FeteTick()
    {
        if (!config.ListTimers.Contains("fete") || !InFirmament())
        {
            feteLogged = false;
            return;
        }

        var manager = RaptureAtkUnitManager.Instance();
        var list = manager == null ? null : manager->GetAddonByName("_ToDoList");
        if (list == null || !list->IsVisible)
            return;

        var lines = new List<string>();
        ReadTexts(&list->UldManager, lines, 0);
        for (var i = 0; i < lines.Count; i++)
        {
            if (!lines[i].Contains("Fête", StringComparison.OrdinalIgnoreCase) && !lines[i].Contains("Fete", StringComparison.OrdinalIgnoreCase))
                continue;

            // The time is in that line or in one of its neighbours.
            foreach (var at in new[] { i, i + 1, i - 1 })
            {
                if (at < 0 || at >= lines.Count || TimeIn(lines[at]) is not { } seconds)
                    continue;

                var when = UnixNow + seconds;
                // "less than 1 minute" is rougher than what was read before it: taken as a new time, it alerted twice.
                if (lines[at].Contains("less than", StringComparison.OrdinalIgnoreCase) && Math.Abs(when - config.FeteAt) <= 180)
                    return;

                var count = Regex.Match(string.Join(" ", lines), @"Session (\d+)/12");
                var session = count.Success ? int.Parse(count.Groups[1].Value) : 1;
                if (Math.Abs(when - config.FeteAt) > 90 || session != config.FeteSession)
                {
                    config.FeteAt = when;
                    config.FeteSession = session;
                    saveConfig();
                    log.Information("[Alert] Next Fête read from the duty list: in {0} s ('{1}').", seconds, lines[at]);
                }

                return;
            }
        }

        // Not recognised: put what the duty list says in the log once, so the reading can be fixed.
        if (!feteLogged && lines.Count > 0)
        {
            feteLogged = true;
            log.Information("[Alert] No Fête time found on the duty list. It reads: {0}", string.Join(" | ", lines));
        }
    }

    private static long? TimeIn(string text)
    {
        var clock = Regex.Match(text, @"(?:(\d+):)?(\d{1,2}):(\d{2})");
        if (clock.Success)
        {
            var hours = clock.Groups[1].Success ? long.Parse(clock.Groups[1].Value) : 0;
            return (hours * 3600) + (long.Parse(clock.Groups[2].Value) * 60) + long.Parse(clock.Groups[3].Value);
        }

        // Otherwise in units, as "1d 19h 27m", "22h 31m" or "31 min".
        long total = 0;
        var found = false;
        foreach (Match part in Regex.Matches(text, @"(\d+)\s*(d(?:ays?)?|h(?:ours?|rs?)?|m(?:in(?:ute)?s?)?|s(?:ec(?:ond)?s?)?)(?![a-z])", RegexOptions.IgnoreCase))
        {
            var unit = char.ToLowerInvariant(part.Groups[2].Value[0]);
            total += long.Parse(part.Groups[1].Value) * (unit == 'd' ? 86400 : unit == 'h' ? 3600 : unit == 'm' ? 60 : 1);
            found = true;
        }

        return found ? total : null;
    }

    private static unsafe void ReadTexts(AtkUldManager* manager, List<string> lines, int depth)
    {
        if (manager->NodeList == null || depth > 3)
            return;

        for (var i = 0; i < manager->NodeListCount; i++)
        {
            var node = manager->NodeList[i];
            if (node == null || !node->IsVisible())
                continue;

            if (node->Type == NodeType.Text)
            {
                var text = ((AtkTextNode*)node)->NodeText.ToString();
                if (text.Length > 0)
                    lines.Add(text);
            }
            else if ((int)node->Type >= 1000)
            {
                var component = ((AtkComponentNode*)node)->Component;
                if (component != null)
                    ReadTexts(&component->UldManager, lines, depth + 1);
            }
        }
    }
}
