using System;
using System.Collections.Generic;
using System.Linq;

namespace MapSidebar;

// Hunting for an item takes every monster in the zone that drops it, not just the one that was picked.
public sealed partial class MapSidebarWindow
{
    private List<MapEntity> WithOtherDroppers(List<MapEntity> group)
    {
        // What each picked monster is being hunted for: the drop set on its row, or what the shopping list wants from it.
        var wanted = group.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => (Item: huntDrops.GetValueOrDefault(m.Key), Amount: huntAmounts.GetValueOrDefault(m.Key)))
            .Where(w => w.Item != 0).GroupBy(w => w.Item).Select(g => g.First()).ToList();
        if (wanted.Count == 0)
        {
            var drops = group.SelectMany(e => MonsterDrops.Of(e.DataId)).ToHashSet();
            if (config.Shopping.FirstOrDefault(s => drops.Contains(s.Item) && SessionStats.Carried(s.Item) < s.Amount) is not { } entry)
                return group;
            wanted.Add((entry.Item, 0));
        }

        var known = new List<MapEntity>(MapDataSource.Load(clientState.TerritoryType, dataManager, log));
        known.AddRange(seen.Extra(clientState.TerritoryType, known));

        var all = new List<MapEntity>(group);
        var names = group.Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, amount) in wanted)
        {
            var droppers = MonsterDrops.Droppers(item).ToHashSet();
            // Hunt marks and FATE-only ones are not farmed for items.
            foreach (var monster in known.Where(e => e.Category == EntityCategory.Monster && !e.Unusual && !e.Doubtful
                         && e.HasPosition && droppers.Contains(e.DataId) && !names.Contains(e.Name))
                         .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                all.AddRange(monster);
                selectedGroups.Add(monster.First().GroupKey);
                huntDrops[monster.Key] = item;
                if (amount > 0)
                    huntAmounts[monster.Key] = amount;
                else
                    huntAmounts.Remove(monster.Key);
                log.Information("[Farm] {0} also drops it; hunting them too.", monster.Key);
            }
        }

        return all;
    }
}
