using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace MapSidebar;

/// <summary>
/// What monsters drop, from LuminaSupplemental's MobDrop table (Data/monster_drops.csv, embedded in the plugin).
/// The game client has no drop list, so this community-observed table is used; it may be incomplete.
/// </summary>
public static class MonsterDrops
{
    private static ILookup<uint, uint>? byMonster;

    /// <summary>Item ids dropped by the monster with this BNpcName id.</summary>
    public static IEnumerable<uint> Of(uint nameId)
    {
        byMonster ??= Load().ToLookup(d => d.NameId, d => d.ItemId);
        return byMonster[nameId].Distinct();
    }

    private static ILookup<uint, uint>? byItem;

    /// <summary>The monsters (BNpcName ids) that drop an item.</summary>
    public static IEnumerable<uint> Droppers(uint itemId)
    {
        byItem ??= Load().ToLookup(d => d.ItemId, d => d.NameId);
        return byItem[itemId].Distinct();
    }

    /// <summary>Every item some monster drops.</summary>
    public static IEnumerable<uint> Items() => Load().Select(d => d.ItemId).Distinct();

    // Columns: ItemId,BNpcNameId
    private static IEnumerable<(uint ItemId, uint NameId)> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("monster_drops.csv");
        if (stream == null)
            yield break;

        using var reader = new StreamReader(stream);
        reader.ReadLine();
        while (reader.ReadLine() is { } line)
        {
            var columns = line.Split(',');
            if (columns.Length >= 2 && uint.TryParse(columns[0], out var item) && uint.TryParse(columns[1], out var name))
                yield return (item, name);
        }
    }
}
