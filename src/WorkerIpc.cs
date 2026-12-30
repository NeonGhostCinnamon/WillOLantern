using System;
using System.Linq;

namespace MapSidebar;

/// <summary>
/// What Will-o-Worker asks of Lantern while a plan needs a monster's drop: tick the monster (so its spots show on the
/// map, as if picked in the list) and farm it here, in the zone the player is in.
/// </summary>
public sealed partial class MapSidebarWindow
{
    /// <summary>Ticks this monster and starts farming it for an item (0 counts kills). Returns what happened.</summary>
    public string HuntForWorker(uint nameId, uint item, int amount)
    {
        if (Manual)
            return "Automation is off in Will-o-Lantern.";

        var group = MapDataSource.Load(clientState.TerritoryType, dataManager, log)
            .Where(e => e.DataId == nameId && e.Category is EntityCategory.Monster or EntityCategory.HuntMark).ToList();
        if (group.Count == 0)
        {
            log.Information("[Worker] No spot for monster {0} in zone {1}.", nameId, clientState.TerritoryType);
            return "Lantern has no spot for that monster in this zone.";
        }

        var name = group[0].Name;
        selectedGroups.Add(group[0].GroupKey);
        if (item != 0)
            huntDrops[name] = item;
        else
            huntDrops.Remove(name);
        if (amount > 0)
            huntAmounts[name] = amount;
        else
            huntAmounts.Remove(name);

        log.Information("[Worker] Will-o-Worker asked to hunt {0} (item {1}, amount {2}); ticked on the map.", name, item, amount);
        // "own" so it neither offers a choice nor passes the job on to another plugin.
        StartFarm(group, false, true);
        return farm.Name != null ? string.Empty : (navStatus.Length > 0 ? navStatus : "The farm wouldn't start.");
    }

    /// <summary>Whether a farm is running.</summary>
    public bool Hunting => farm.Name != null;

    /// <summary>Ends the farm and unticks what Worker ticked.</summary>
    public void StopHuntForWorker(uint nameId)
    {
        // The others that drop the same thing were ticked along with it.
        var drops = MonsterDrops.Of(nameId).ToHashSet();
        farm.Stop();
        foreach (var key in selectedGroups.Where(k => groupedEntities.TryGetValue(k, out var g)
                     && (g[0].DataId == nameId || (huntDrops.TryGetValue(g[0].Name, out var item) && drops.Contains(item)))).ToList())
            selectedGroups.Remove(key);
        log.Information("[Worker] Stopped hunting {0} for Will-o-Worker.", nameId);
    }
}
