using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Services;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>
/// Whole-territory entries: NPCs (Level sheet), monsters (spawn table), mining and botany nodes, and fishing spots.
/// Cached per territory, since this data does not change.
/// </summary>
public static class MapDataSource
{
    // Level.Type 8 places an NPC; its object id is shared by ENpcBase and ENpcResident.
    private const byte TypeNpc = 8;

    private static readonly Dictionary<uint, List<MapEntity>> cache = new();

    public static List<MapEntity> Load(uint territoryId, IDataManager data, IPluginLog log)
    {
        if (cache.TryGetValue(territoryId, out var cached))
            return cached;

        var result = new List<MapEntity>();
        if (data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territoryId)?.Map.ValueNullable is not { } map)
            return result;

        var npcNames = data.GetExcelSheet<ENpcResident>();
        var listed = new HashSet<uint>();
        foreach (var level in data.GetExcelSheet<Level>())
        {
            if (level.Type != TypeNpc || level.Territory.RowId != territoryId || level.Map.RowId != map.RowId)
                continue;

            var id = level.Object.RowId;
            var npcName = npcNames.GetRowOrDefault(id)?.Singular.ExtractText();
            var spot = new Vector3(level.X, level.Y, level.Z);
            listed.Add(id);
            AddNamed(result, EntityCategory.Npc, npcName, id, spot);

            // Vendors and card players get their own lists as well.
            var role = NpcRoles.Of(id, data);
            if (role.IsVendor)
                AddNamed(result, EntityCategory.Vendor, npcName, id, spot);
            if (role.CardPlayer != 0)
                AddNamed(result, EntityCategory.CardPlayer, npcName, id, spot);
            if (role.Repairs)
                AddNamed(result, EntityCategory.Repair, npcName, id, spot);
        }

        // The Level sheet only has the NPCs that quests point at, so most shopkeepers out in the field are not on it.
        // The zone's own layout file places them.
        var extra = 0;
        foreach (var (id, spot) in Placed(territoryId, data, log))
        {
            if (listed.Contains(id))
                continue;

            var role = NpcRoles.Of(id, data);
            var npcName = npcNames.GetRowOrDefault(id)?.Singular.ExtractText();
            if ((!role.IsVendor && !role.Repairs && role.CardPlayer == 0) || string.IsNullOrWhiteSpace(npcName))
                continue;

            extra++;
            AddNamed(result, EntityCategory.Npc, npcName, id, spot);
            if (role.IsVendor)
                AddNamed(result, EntityCategory.Vendor, npcName, id, spot);
            if (role.CardPlayer != 0)
                AddNamed(result, EntityCategory.CardPlayer, npcName, id, spot);
            if (role.Repairs)
                AddNamed(result, EntityCategory.Repair, npcName, id, spot);
        }

        log.Information("[Lists] {0} shopkeepers, menders and card players found in the zone's layout.", extra);

        var monsterNames = data.GetExcelSheet<BNpcName>();
        var marks = data.GetExcelSheet<NotoriousMonster>().Where(n => n.BNpcName.RowId != 0)
            .GroupBy(n => n.BNpcName.RowId).ToDictionary(g => g.Key, g => g.First().Rank);
        var heightOffset = data.GetExcelSheet<TerritoryTypeTransient>().GetRowOrDefault(territoryId)?.OffsetZ ?? 0;
        var piled = new List<(string Name, uint Id, Vector3 World)>();
        foreach (var spawn in MonsterSpawns.In(map.RowId))
        {
            // Hunt marks get their own list; FATE enemies are hidden unless the setting shows them.
            var hunt = marks.TryGetValue(spawn.NameId, out var rank);
            // Piled-up spots are set aside. Hunt marks do share their spawn points, so theirs never count as piled.
            if (spawn.Stacked && !hunt)
            {
                piled.Add((monsterNames.GetRowOrDefault(spawn.NameId)?.Singular.ExtractText() ?? string.Empty, spawn.NameId,
                    spawn.World(map.SizeFactor, map.OffsetX, map.OffsetY, heightOffset)));
                continue;
            }

            AddNamed(result, hunt ? EntityCategory.HuntMark : EntityCategory.Monster, monsterNames.GetRowOrDefault(spawn.NameId)?.Singular.ExtractText(),
                spawn.NameId, spawn.World(map.SizeFactor, map.OffsetX, map.OffsetY, heightOffset), spawn.Fate && !hunt, spawn.Level,
                rank switch { 1 => "B", 2 => "A", 3 => "S", _ => string.Empty });
        }

        // A monster recorded nowhere else is still listed, marked as doubtful.
        var placed = result.Where(e => e.Category == EntityCategory.Monster).Select(e => e.Name).ToHashSet();
        foreach (var (name, id, world) in piled.Where(p => p.Name.Length > 0 && !placed.Contains(p.Name)).DistinctBy(p => p.Id))
            result.Add(new MapEntity { Category = EntityCategory.Monster, Name = name, DataId = id, World = world, Doubtful = true });

        AddGatheringNodes(result, territoryId, data);
        AddAetherCurrents(result, territoryId, data, log);
        AddCrystals(result, territoryId, data, log);
        AddFates(result, data.GetExcelSheet<TerritoryType>().GetRow(territoryId), data);

        // Fishing spots: names and positions from WahTools' survey data (see FishingSpots).
        foreach (var (id, name, position) in FishingSpots.In(territoryId))
            AddNamed(result, EntityCategory.Fishing, name, id, position,
                level: data.GetExcelSheet<FishingSpot>().GetRowOrDefault(id)?.GatheringLevel ?? 0);

        cache[territoryId] = result;
        log.Information("Static map data for territory {0} (map {1}): {2} entries.", territoryId, map.RowId, result.Count);
        return result;
    }

    /// <summary>
    /// The zone's aether currents, attuned or not: the field ones from where the zone's layout places them, and the
    /// quest ones at their quest giver.
    /// </summary>
    // The zone's aetherytes and aethernet shards, from where its layout puts them.
    private static void AddCrystals(List<MapEntity> result, uint territoryId, IDataManager data, IPluginLog log)
    {
        var count = 0;
        try
        {
            var bg = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territoryId)?.Bg.ExtractText();
            if (string.IsNullOrEmpty(bg) || !bg.Contains('/'))
                return;

            var file = data.GetFile<LgbFile>($"bg/{bg[..bg.LastIndexOf('/')]}/planmap.lgb");
            if (file == null)
                return;

            var sheet = data.GetExcelSheet<Aetheryte>();
            foreach (var placed in file.Layers.SelectMany(l => l.InstanceObjects))
            {
                if (placed.AssetType != LayerEntryType.Aetheryte || placed.Object is not LayerCommon.AetheryteInstanceObject crystal)
                    continue;

                var id = crystal.ParentData.BaseId;
                if (sheet.GetRowOrDefault(id) is not { } row || row.Territory.RowId != territoryId)
                    continue;

                var name = (row.IsAetheryte ? row.PlaceName.ValueNullable?.Name.ExtractText() : row.AethernetName.ValueNullable?.Name.ExtractText()) ?? string.Empty;
                if (name.Length == 0 || result.Any(e => e.Crystal && e.DataId == id))
                    continue;

                var at = placed.Transform.Translation;
                result.Add(new MapEntity
                {
                    Category = EntityCategory.AetherCurrent, Name = $"{(row.IsAetheryte ? "Aetheryte" : "Aethernet")}: {name}", DataId = id,
                    World = new Vector3(at.X, at.Y, at.Z), Crystal = true, Great = row.IsAetheryte,
                });
                count++;
            }
        }
        catch (System.Exception ex)
        {
            log.Warning(ex, "[Aether] Couldn't read the zone's crystals.");
        }

        log.Information("[Aether] Zone {0} has {1} aetherytes and shards.", territoryId, count);
    }

    private static void AddAetherCurrents(List<MapEntity> result, uint territoryId, IDataManager data, IPluginLog log)
    {
        var currents = data.GetExcelSheet<AetherCurrentCompFlgSet>()
            .Where(s => s.Territory.RowId == territoryId)
            .SelectMany(s => s.AetherCurrents.Select(c => c.RowId).ToList())
            .Where(id => id != 0)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        if (currents.Count == 0)
            return;

        var sheet = data.GetExcelSheet<AetherCurrent>();
        var field = new Dictionary<uint, uint>();
        foreach (var obj in data.GetExcelSheet<EObj>())
        {
            var current = obj.Data.RowId;
            if (currents.Contains(current) && sheet.GetRowOrDefault(current) is { } row && row.Quest.RowId == 0)
                field[obj.RowId] = current;
        }

        var background = data.GetExcelSheet<TerritoryType>().GetRow(territoryId).Bg.ExtractText();
        var slash = background.LastIndexOf('/');
        var layout = slash < 0 ? null : data.GetFile<LgbFile>($"bg/{background[..(slash + 1)]}planevent.lgb");
        var number = 0;
        foreach (var item in layout?.Layers.SelectMany(l => l.InstanceObjects) ?? Enumerable.Empty<LayerCommon.InstanceObject>())
        {
            if (item.Object is LayerCommon.EventInstanceObject placed && field.TryGetValue(placed.ParentData.BaseId, out var current))
            {
                var at = item.Transform.Translation;
                AddNamed(result, EntityCategory.AetherCurrent, $"Aether current {++number}", current, new Vector3(at.X, at.Y, at.Z));
            }
        }

        foreach (var id in currents)
        {
            if (sheet.GetRowOrDefault(id) is not { } row || row.Quest.ValueNullable is not { } quest
                || quest.IssuerLocation.ValueNullable is not { } level || level.Territory.RowId != territoryId)
                continue;

            AddNamed(result, EntityCategory.AetherCurrent, $"Quest: {quest.Name.ExtractText()}", id, new Vector3(level.X, level.Y, level.Z));
        }

        log.Information("[Aether] Zone {0} has {1} aether currents; {2} placed in the field.", territoryId, currents.Count, number);
    }

    /// <summary>Every FATE of the zone: a FATE's Location is an object in the zone's planevent layout file.</summary>
    private static void AddFates(List<MapEntity> result, TerritoryType territory, IDataManager data)
    {
        var background = territory.Bg.ExtractText();
        var slash = background.LastIndexOf('/');
        if (slash < 0)
            return;

        var layout = data.GetFile<LgbFile>($"bg/{background[..(slash + 1)]}planevent.lgb");
        if (layout == null)
            return;

        var places = new Dictionary<uint, Vector3>();
        foreach (var item in layout.Layers.SelectMany(l => l.InstanceObjects))
        {
            var at = item.Transform.Translation;
            places[item.InstanceId] = new Vector3(at.X, at.Y, at.Z);
        }

        foreach (var fate in data.GetExcelSheet<Fate>())
        {
            if (places.TryGetValue(fate.Location, out var world))
                AddNamed(result, EntityCategory.Fate, fate.Name.ExtractText(), fate.RowId, world, level: fate.ClassJobLevel);
        }
    }

    /// <summary>One entry per node area: the territory's gathering points, placed by ExportedGatheringPoint.</summary>
    private static void AddGatheringNodes(List<MapEntity> result, uint territoryId, IDataManager data)
    {
        var bases = data.GetExcelSheet<GatheringPointBase>();
        var positions = data.GetExcelSheet<ExportedGatheringPoint>();
        var seen = new HashSet<uint>();

        foreach (var point in data.GetExcelSheet<GatheringPoint>())
        {
            var baseId = point.GatheringPointBase.RowId;
            if (point.TerritoryType.RowId != territoryId || !seen.Add(baseId))
                continue;

            if (bases.GetRowOrDefault(baseId) is not { } node || positions.GetRowOrDefault(baseId) is not { } position)
                continue;

            // Gathering types 0 and 1 are mining, 2 and 3 botany; higher ones are not listed here.
            if (node.GatheringType.RowId > 3 || (position.X == 0 && position.Y == 0))
                continue;

            var category = node.GatheringType.RowId <= 1 ? EntityCategory.Mining : EntityCategory.Botany;
            var place = point.PlaceName.ValueNullable?.Name.ExtractText();
            AddNamed(result, category, place, baseId,
                new Vector3(position.X, 0, position.Y), level: node.GatheringLevel, radius: position.Radius);
        }
    }

    // Every event NPC the zone's layout file puts down.
    private static IEnumerable<(uint Id, Vector3 At)> Placed(uint territoryId, IDataManager data, IPluginLog log)
    {
        var found = new List<(uint, Vector3)>();
        try
        {
            var bg = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territoryId)?.Bg.ExtractText();
            if (string.IsNullOrEmpty(bg) || bg.LastIndexOf('/') is var cut && cut < 0)
                return found;

            var file = data.GetFile<LgbFile>($"bg/{bg[..bg.LastIndexOf('/')]}/planevent.lgb");
            if (file == null)
                return found;

            foreach (var layer in file.Layers)
            {
                foreach (var placed in layer.InstanceObjects)
                {
                    if (placed.AssetType != LayerEntryType.EventNPC || placed.Object is not LayerCommon.ENPCInstanceObject npc)
                        continue;

                    var at = placed.Transform.Translation;
                    found.Add((npc.ParentData.ParentData.BaseId, new Vector3(at.X, at.Y, at.Z)));
                }
            }
        }
        catch (System.Exception ex)
        {
            log.Warning(ex, "[Lists] Couldn't read the zone's layout for its NPCs.");
        }

        return found;
    }

    private static void AddNamed(List<MapEntity> list, EntityCategory category, string? name, uint id, Vector3 world, bool unusual = false, int level = 0, string rank = "", float radius = 0)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        list.Add(new MapEntity
        {
            Category = category,
            Name = name,
            DataId = id,
            World = world,
            Unusual = unusual,
            Level = level,
            Rank = rank,
            Radius = radius,
        });
    }
}
