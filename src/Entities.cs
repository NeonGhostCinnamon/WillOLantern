using System.Numerics;
using Dalamud.Game.ClientState.Fates;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;

namespace MapSidebar;

public enum EntityCategory
{
    Npc,
    Monster,
    Fate,
    AetherCurrent,
    Mining,
    Botany,
    Fishing,
    HuntMark,
    Vendor,
    CardPlayer,
    Repair,
}

/// <summary>One entry that can be shown in the sidebar and marked on the map.</summary>
public sealed class MapEntity
{
    public required EntityCategory Category { get; init; }
    public required string Name { get; init; }
    public required uint DataId { get; init; }
    public required Vector3 World { get; init; }

    /// <summary>False for entries whose position is not known yet (listed, but no map marker).</summary>
    public bool HasPosition { get; init; } = true;

    /// <summary>A quest, FATE or hunt-mark monster, hidden unless the setting shows them.</summary>
    public bool Unusual { get; init; }

    /// <summary>A recorded spot that is probably inside a quest or duty, not out in the zone.</summary>
    public bool Doubtful { get; init; }

    /// <summary>A FATE that is running right now.</summary>
    public bool Active { get; init; }

    /// <summary>Level of the monster, FATE, node or fishing spot; 0 when there is none.</summary>
    public int Level { get; init; }

    /// <summary>Size of a gathering node's area in yalms; 0 for single points.</summary>
    public float Radius { get; init; }

    /// <summary>A hunt mark's rank (B, A or S); empty otherwise.</summary>
    public string Rank { get; init; } = string.Empty;

    /// <summary>An aetheryte or aethernet shard, listed with the aether currents.</summary>
    public bool Crystal { get; init; }

    /// <summary>A big aetheryte, which is touched from further off than a shard.</summary>
    public bool Great { get; init; }

    /// <summary>Stable key used for selection. Same name + category = same group.</summary>
    // Gathering nodes of different levels in one place stay separate entries.
    public string GroupKey => Category is EntityCategory.Mining or EntityCategory.Botany
        ? $"{Category}|{Name}|{Level}"
        : $"{Category}|{Name}";
}

/// <summary>
/// Collects entities that the client currently knows about: loaded game objects
/// (NPCs, monsters, aethercurrents) and the live FATE table.
/// </summary>
public static class EntityCollector
{

    /// <summary>Live FATEs from the FATE table. Used alongside the static map data.</summary>
    public static List<MapEntity> CollectFates(IFateTable fates, IPluginLog log)
    {
        var result = new List<MapEntity>();
        foreach (var fate in fates)
        {
            var fateName = fate.Name.TextValue;
            if (string.IsNullOrWhiteSpace(fateName))
                continue;

            result.Add(new MapEntity
            {
                Category = EntityCategory.Fate,
                Name = fateName,
                DataId = fate.FateId,
                World = fate.Position,
            });
        }

        return result;
    }

    public static List<MapEntity> Collect(IObjectTable objects, IFateTable fates, IPluginLog log)
    {
        var result = new List<MapEntity>();
        var unknownEventObjects = new HashSet<string>();

        foreach (var obj in objects)
        {
            if (obj is null || string.IsNullOrWhiteSpace(obj.Name.TextValue))
                continue;

            var name = obj.Name.TextValue;
            EntityCategory? category = obj.ObjectKind switch
            {
                ObjectKind.EventNpc => EntityCategory.Npc,
                // Monsters are battle NPCs of kind Combatant (same check the WillOWorker and WahTools plugins use).
                ObjectKind.BattleNpc when obj is IBattleNpc { BattleNpcKind: BattleNpcSubKind.Combatant }
                    => EntityCategory.Monster,
                ObjectKind.BattleNpc => EntityCategory.Npc,
                ObjectKind.EventObj when name.Contains("Current", StringComparison.OrdinalIgnoreCase)
                    => EntityCategory.AetherCurrent,
                _ => null,
            };

            // Log event objects we did not classify so the name filter can be tuned from the log.
            if (obj.ObjectKind == ObjectKind.EventObj && category is null && unknownEventObjects.Add(name))
                log.Debug("Unclassified EventObj: '{0}' (BaseId {1})", name, obj.BaseId);

            if (category is null)
                continue;

            result.Add(new MapEntity
            {
                Category = category.Value,
                Name = name,
                DataId = obj.BaseId,
                World = obj.Position,
            });
        }

        foreach (var fate in fates)
        {
            var fateName = fate.Name.TextValue;
            if (string.IsNullOrWhiteSpace(fateName))
                continue;

            result.Add(new MapEntity
            {
                Category = EntityCategory.Fate,
                Name = fateName,
                DataId = fate.FateId,
                World = fate.Position,
            });
        }

        return result;
    }
}

/// <summary>
/// Converts world coordinates to the map's 1-42 coordinate space (the "X: 22.4 Y: 26.0"
/// numbers shown on the in-game map). Formula follows the common community approach
/// and is NOT yet verified in-game; the plugin logs sample values so it can be checked.
/// </summary>
public static class MapProjection
{
    public static Vector2 WorldToMapCoords(Vector3 world, ushort sizeFactor, short offsetX, short offsetY)
    {
        var c = sizeFactor / 100f;
        return new Vector2(ToMapAxis(world.X, c, offsetX), ToMapAxis(world.Z, c, offsetY));
    }

    private static float ToMapAxis(float worldValue, float c, float offset)
    {
        var n = (worldValue + offset) * c;
        return (41f / c) * ((n + 1024f) / 2048f) + 1f;
    }
}
