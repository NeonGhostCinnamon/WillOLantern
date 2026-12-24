using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace MapSidebar;

/// <summary>Farm kills and drops gained since the plugin loaded or the summary was reset.</summary>
public sealed class SessionStats
{
    private readonly Dictionary<string, int> kills = new(StringComparer.OrdinalIgnoreCase);
    // How many of each drop was in the bags when its monster was first farmed.
    private readonly Dictionary<uint, int> before = new();

    public IEnumerable<(string Name, int Count)> Kills => kills.Select(k => (k.Key, k.Value));

    public IEnumerable<(uint Item, int Count)> Gained =>
        before.Select(b => (Item: b.Key, Count: InBags(b.Key) - b.Value)).Where(g => g.Count > 0);

    public bool Any => kills.Count > 0;

    public void Watch(IEnumerable<uint> nameIds)
    {
        foreach (var item in nameIds.SelectMany(MonsterDrops.Of))
            before.TryAdd(item, InBags(item));
    }

    public void Kill(string name) => kills[name] = kills.GetValueOrDefault(name) + 1;

    public void Reset()
    {
        kills.Clear();
        foreach (var item in before.Keys.ToList())
            before[item] = InBags(item);
    }

    /// <summary>No empty slot left in the four bags.</summary>
    public static unsafe bool BagsFull()
    {
        var inventory = InventoryManager.Instance();
        return inventory != null && inventory->GetEmptySlotsInBag() == 0;
    }

    /// <summary>Normal and high quality together.</summary>
    public static unsafe int Carried(uint item)
    {
        var inventory = InventoryManager.Instance();
        return inventory == null ? 0 : inventory->GetInventoryItemCount(item) + inventory->GetInventoryItemCount(item, true);
    }

    public static unsafe int InBags(uint item)
    {
        var inventory = InventoryManager.Instance();
        return inventory == null ? 0 : inventory->GetInventoryItemCount(item);
    }
}
