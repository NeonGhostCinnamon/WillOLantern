using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;

namespace MapSidebar;

/// <summary>
/// Monster spawn points from FFXIV Teamcraft's monsters.json (trimmed to Data/monster_spawns.csv, embedded in the
/// plugin). The game client does not say which monster stands where, so this community-gathered data is used.
/// Positions are map coordinates: the X, Y and Z shown in game.
/// </summary>
public static class MonsterSpawns
{
    public sealed record Spawn(uint BaseId, uint NameId, uint Map, float MapX, float MapY, float MapZ, bool Fate, int Level)
    {
        /// <summary>
        /// One of a pile of different monsters on one spot, none with a level. These were recorded inside quest or
        /// duty instances that share the zone's map, and aren't out in the zone.
        /// </summary>
        public bool Stacked { get; set; }

        /// <summary>The world position, given the map's scale and offsets.</summary>
        public Vector3 World(ushort sizeFactor, short offsetX, short offsetY, short offsetZ)
        {
            var scale = sizeFactor / 100f;
            float ToWorld(float map, short offset) => (((map - 1f) * scale * 2048f / 41f) - 1024f) / scale - offset;
            return new Vector3(ToWorld(MapX, offsetX), (MapZ * 100f) + offsetZ, ToWorld(MapY, offsetY));
        }
    }

    private static ILookup<uint, Spawn>? byMap;

    public static IEnumerable<Spawn> In(uint mapId)
    {
        byMap ??= MarkStacks(Load().ToList()).ToLookup(s => s.Map);
        return byMap[mapId];
    }

    /// <summary>The maps where any of these monsters is out in the zone.</summary>
    public static IEnumerable<uint> MapsOf(HashSet<uint> nameIds)
    {
        byMap ??= MarkStacks(Load().ToList()).ToLookup(s => s.Map);
        return byMap.Where(m => m.Any(s => !s.Fate && !s.Stacked && nameIds.Contains(s.NameId))).Select(m => m.Key);
    }

    // 0.6 map units is about 30 yalms; five kinds of monster that close together with no level is not the open world.
    private static List<Spawn> MarkStacks(List<Spawn> spawns)
    {
        foreach (var map in spawns.Where(s => s.Level == 0).GroupBy(s => s.Map))
        {
            var unknown = map.ToList();
            foreach (var spawn in unknown)
            {
                spawn.Stacked = unknown
                    .Where(o => Math.Abs(o.MapX - spawn.MapX) <= 0.6f && Math.Abs(o.MapY - spawn.MapY) <= 0.6f)
                    .Select(o => o.NameId).Distinct().Count() >= 5;
            }
        }

        return spawns;
    }

    // Columns: BNpcBaseId,BNpcNameId,MapId,X,Y,Z,Fate,Level
    private static IEnumerable<Spawn> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("monster_spawns.csv");
        if (stream == null)
            yield break;

        static float Number(string text) => float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

        using var reader = new StreamReader(stream);
        reader.ReadLine();
        while (reader.ReadLine() is { } line)
        {
            var c = line.Split(',');
            if (c.Length == 8)
                yield return new Spawn(uint.Parse(c[0]), uint.Parse(c[1]), uint.Parse(c[2]),
                    Number(c[3]), Number(c[4]), Number(c[5]), c[6] == "1", int.Parse(c[7]));
        }
    }
}
