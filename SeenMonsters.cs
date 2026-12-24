using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace MapSidebar;

/// <summary>
/// Remembers where monsters have been seen while you play, since the bundled spawn table misses many spawn points.
/// Saved in the plugin's config folder.
/// </summary>
public sealed class SeenMonsters
{
    // Sightings closer together than this count as the same spawn point (monsters wander).
    private const float SamePlace = 15f;

    public sealed record Sighting(uint Territory, uint NameId, float X, float Y, float Z, int Level = 0);

    private readonly IObjectTable objectTable;
    private readonly IClientState clientState;
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private readonly string path;
    private readonly List<Sighting> sightings = new();
    private readonly Stopwatch scanTimer = Stopwatch.StartNew();
    private readonly Stopwatch saveTimer = Stopwatch.StartNew();
    private bool unsaved;

    // How long a killed monster's spot stays off the map. Real respawn times differ; a hunt mark's is far longer.
    private TimeSpan Down => TimeSpan.FromSeconds(config.RespawnSeconds);
    private TimeSpan HuntDown => TimeSpan.FromMinutes(config.HuntRespawnMinutes);
    private readonly Configuration config;
    // A monster can be killed this far from its spawn spot and still count for it.
    private const float Pulled = 40f;
    private readonly Dictionary<ulong, (uint NameId, Vector3 At, DateTime When)> deaths = new();
    private readonly HashSet<uint> alive = new();
    private uint deathsTerritory;

    public SeenMonsters(string folder, IObjectTable objectTable, IClientState clientState, IDataManager dataManager, Configuration config, IPluginLog log)
    {
        this.config = config;
        this.objectTable = objectTable;
        this.clientState = clientState;
        this.dataManager = dataManager;
        this.log = log;
        path = Path.Combine(folder, "seen_monsters.json");

        try
        {
            if (File.Exists(path))
                sightings.AddRange(JsonSerializer.Deserialize<List<Sighting>>(File.ReadAllText(path)) ?? new());
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not read the seen-monster file.");
        }
    }

    /// <summary>Notes the monsters currently loaded around you. Call every frame.</summary>
    public unsafe void Tick()
    {
        if (scanTimer.ElapsedMilliseconds < 1000)
            return;

        scanTimer.Restart();
        var territory = clientState.TerritoryType;
        NoteDeaths(territory);
        foreach (var obj in objectTable)
        {
            if (obj is not IBattleNpc { BattleNpcKind: BattleNpcSubKind.Combatant } npc
                || npc.IsDead || !npc.IsTargetable || npc.NameId == 0)
                continue;

            // FATE enemies only exist during their FATE.
            if (((NativeObject*)npc.Address)->FateId != 0)
                continue;

            var at = npc.Position;
            if (sightings.Any(s => s.Territory == territory && s.NameId == npc.NameId && Near(s.X, s.Z, at)))
                continue;

            sightings.Add(new Sighting(territory, npc.NameId, at.X, at.Y, at.Z, npc.Level));
            unsaved = true;
        }

        if (unsaved && saveTimer.ElapsedMilliseconds > 10000)
            Save();
    }

    private void NoteDeaths(uint territory)
    {
        if (territory != deathsTerritory)
        {
            deaths.Clear();
            deathsTerritory = territory;
        }

        var now = DateTime.UtcNow;
        alive.Clear();
        foreach (var obj in objectTable)
        {
            if (obj is not IBattleNpc { BattleNpcKind: BattleNpcSubKind.Combatant } npc || npc.NameId == 0)
                continue;

            if (npc.IsDead)
            {
                if (deaths.TryAdd(npc.GameObjectId, (npc.NameId, npc.Position, now)))
                    log.Information("[Dead] {0} died at {1}; taking its spot off the map.", npc.Name.TextValue, npc.Position);
            }
            else if (npc.IsTargetable)
            {
                alive.Add(npc.NameId);
                if (deaths.Remove(npc.GameObjectId))
                    log.Information("[Dead] {0} is back.", npc.Name.TextValue);
            }
        }

        foreach (var (id, death) in deaths.ToList())
        {
            if (now - death.When >= (HuntDown > Down ? HuntDown : Down))
                deaths.Remove(id);
        }
    }

    /// <summary>The spots among these whose monster was killed lately, with the wait left and the whole wait.</summary>
    public Dictionary<MapEntity, (TimeSpan Left, TimeSpan Total)> DeadSpots(IReadOnlyList<MapEntity> group)
    {
        var dead = new Dictionary<MapEntity, (TimeSpan Left, TimeSpan Total)>();
        if (group.Count == 0 || group[0].Category is not (EntityCategory.Monster or EntityCategory.HuntMark))
            return dead;

        var now = DateTime.UtcNow;
        var hunt = group[0].Category == EntityCategory.HuntMark;
        foreach (var death in deaths.Values)
        {
            if (now - death.When >= (hunt ? HuntDown : Down) || !group.Any(e => e.DataId == death.NameId))
                continue;

            // There is only one of a hunt mark, so all its possible spots go, until it is seen again.
            if (hunt)
            {
                if (!alive.Contains(death.NameId))
                {
                    foreach (var entity in group)
                        dead[entity] = (HuntDown - (now - death.When), HuntDown);
                }

                continue;
            }

            var spot = group.Where(e => e.DataId == death.NameId && !dead.ContainsKey(e) && Near(e.World.X, e.World.Z, death.At, Pulled))
                .MinBy(e => Vector2.DistanceSquared(new Vector2(e.World.X, e.World.Z), new Vector2(death.At.X, death.At.Z)));
            if (spot != null)
                dead[spot] = (Down - (now - death.When), Down);
        }

        return dead;
    }

    /// <summary>The wait left for each of this entry's monsters killed lately, soonest first.</summary>
    public List<TimeSpan> Waits(IReadOnlyList<MapEntity> group)
    {
        if (group.Count == 0 || group[0].Category is not (EntityCategory.Monster or EntityCategory.HuntMark))
            return new List<TimeSpan>();

        var down = group[0].Category == EntityCategory.HuntMark ? HuntDown : Down;
        var now = DateTime.UtcNow;
        return deaths.Values.Where(d => group.Any(e => e.DataId == d.NameId))
            .Select(d => down - (now - d.When)).Where(t => t > TimeSpan.Zero).OrderBy(t => t).ToList();
    }

    /// <summary>Time until the first of this entry's dead spots is put back on the map.</summary>
    public TimeSpan RespawnsIn(IReadOnlyList<MapEntity> group)
    {
        var down = group[0].Category == EntityCategory.HuntMark ? HuntDown : Down;
        var now = DateTime.UtcNow;
        var left = deaths.Values.Where(d => group.Any(e => e.DataId == d.NameId))
            .Select(d => down - (now - d.When)).Where(t => t > TimeSpan.Zero);
        return left.DefaultIfEmpty(TimeSpan.Zero).Min();
    }

    /// <summary>Whether this entry's monster was killed lately and none of it is alive around you.</summary>
    public bool IsDown(IReadOnlyList<MapEntity> group) =>
        DeadSpots(group).Count > 0 && !group.Any(e => alive.Contains(e.DataId));

    /// <summary>Seen spawn points that the known list doesn't already have.</summary>
    public List<MapEntity> Extra(uint territory, IReadOnlyList<MapEntity> known)
    {
        var names = dataManager.GetExcelSheet<BNpcName>();
        var monsters = known.Where(e => e.Category is EntityCategory.Monster or EntityCategory.HuntMark).ToLookup(e => e.DataId);
        var extra = new List<MapEntity>();
        foreach (var s in sightings.Where(s => s.Territory == territory))
        {
            var same = monsters[s.NameId].ToList();
            var at = new Vector3(s.X, s.Y, s.Z);
            var name = names.GetRowOrDefault(s.NameId)?.Singular.ExtractText();
            if (string.IsNullOrWhiteSpace(name) || same.Any(e => Near(e.World.X, e.World.Z, at)))
                continue;

            extra.Add(new MapEntity
            {
                Category = same.Count > 0 ? same[0].Category : EntityCategory.Monster,
                Rank = same.Count > 0 ? same[0].Rank : string.Empty,
                Name = name,
                DataId = s.NameId,
                World = at,
                Level = s.Level,
                Unusual = same.Count > 0 && same[0].Unusual,
            });
        }

        return extra;
    }

    public void Save()
    {
        if (!unsaved)
            return;

        saveTimer.Restart();
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(sightings));
            unsaved = false;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not save the seen-monster file.");
        }
    }

    private static bool Near(float x, float z, Vector3 at, float within = SamePlace) =>
        Vector2.DistanceSquared(new Vector2(x, z), new Vector2(at.X, at.Z)) < within * within;
}
