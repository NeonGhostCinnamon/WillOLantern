using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>
/// What a node area holds. The game keeps the hidden items (Titanium Ore and the like) in a list of their own,
/// so the area's ordinary eight slots alone would miss them.
/// </summary>
public static class NodeContents
{
    private static ILookup<uint, uint>? hiddenByBase;
    private static HashSet<uint>? hiddenItems;
    private static HashSet<uint>? chanceItems;

    /// <summary>The GatheringItem rows of an area: the ordinary ones, then those the game lists apart.</summary>
    public static IEnumerable<uint> Rows(IDataManager data, uint nodeBase)
    {
        if (data.GetExcelSheet<GatheringPointBase>().GetRowOrDefault(nodeBase) is not { } node)
            return Enumerable.Empty<uint>();

        Load(data);
        return node.Item.Select(i => i.RowId).Where(i => i != 0).Concat(hiddenByBase![nodeBase]).Distinct();
    }

    /// <summary>Whether this item only turns up as a hidden one.</summary>
    public static bool IsHidden(IDataManager data, uint item)
    {
        Load(data);
        return hiddenItems!.Contains(item);
    }

    /// <summary>Whether this item only turns up by chance (not a hidden one).</summary>
    public static bool IsChance(IDataManager data, uint item)
    {
        Load(data);
        return chanceItems!.Contains(item);
    }

    private static void Load(IDataManager data)
    {
        if (hiddenByBase != null)
            return;

        var gathering = data.GetExcelSheet<GatheringItem>();
        var points = data.GetExcelSheet<GatheringPoint>();
        var placed = data.GetSubrowExcelSheet<GatheringItemPoint>();
        var bases = data.GetExcelSheet<GatheringPointBase>();
        var found = new List<(uint Base, uint Row)>();
        hiddenItems = new HashSet<uint>();
        chanceItems = new HashSet<uint>();
        foreach (var entry in gathering.Where(g => g.Item.RowId > 0))
        {
            if (!placed.HasRow(entry.RowId))
                continue;

            foreach (var spot in placed.GetRow(entry.RowId))
            {
                if (points.GetRowOrDefault(spot.GatheringPoint.RowId) is not { } point
                    || bases.GetRowOrDefault(point.GatheringPointBase.RowId) is not { } node)
                    continue;

                // Already one of the area's ordinary items.
                if (!entry.IsHidden && node.Item.Any(i => i.RowId == entry.RowId))
                    continue;

                found.Add((node.RowId, entry.RowId));
                (entry.IsHidden ? hiddenItems : chanceItems).Add(entry.Item.RowId);
            }
        }

        // Treasure maps turn up by chance too, at areas the game doesn't list them under.
        foreach (var (map, nodes) in TreasureMaps.All)
        {
            var row = gathering.FirstOrDefault(g => g.Item.RowId == map).RowId;
            if (row == 0)
                continue;

            found.AddRange(nodes.Select(node => (node, row)));
            chanceItems.Add(map);
        }

        hiddenByBase = found.Distinct().ToLookup(f => f.Base, f => f.Row);
    }
}
