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

    // How long a killed monster's spot stays off the map when it hasn't been timed yet.
    private TimeSpan Down => TimeSpan.FromSeconds(config.RespawnSeconds);
    // A B rank hunt mark's respawn time.
    private static readonly TimeSpan MarkDown = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestTimed = TimeSpan.FromMinutes(15);
    // Further than this from where a monster lived, you might not see it come back.
    private const float Watching = 60f;
    private readonly Dictionary<ulong, Vector3> homes = new();
    private readonly List<Timed> timing = new();
    private readonly Memory memory = new();
    private readonly string memoryPath;
    private Dictionary<uint, byte>? markRanks;

    private sealed record Timed(ulong Id, uint NameId, Vector3 Home, DateTime When);

    // What is kept between sessions: measured respawn times, and when A and S ranks were seen dead.
    private sealed class Memory
    {
        public Dictionary<string, List<int>> Times { get; set; } = new();
        public Dictionary<string, DateTime> Marks { get; set; } = new();
    }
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
        memoryPath = Path.Combine(folder, "respawn_times.json");
        try
        {
            if (File.Exists(memoryPath))
                memory = JsonSerializer.Deserialize<Memory>(File.ReadAllText(memoryPath)) ?? new();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not read the respawn times.");
        }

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

    private unsafe void NoteDeaths(uint territory)
    {
        if (territory != deathsTerritory)
        {
            deaths.Clear();
            homes.Clear();
            timing.Clear();
            deathsTerritory = territory;
        }

        var now = DateTime.UtcNow;
        var player = objectTable.LocalPlayer;
        // A respawn is only timed if you stayed close enough to have seen it happen.
        timing.RemoveAll(t => player == null || now - t.When > LongestTimed
            || !Near(player.Position.X, player.Position.Z, t.Home, Watching));
        alive.Clear();
        foreach (var obj in objectTable)
        {
            if (obj is not IBattleNpc { BattleNpcKind: BattleNpcSubKind.Combatant } npc || npc.NameId == 0)
                continue;

            var id = npc.GameObjectId;
            if (npc.IsDead)
            {
                if (!deaths.TryAdd(id, (npc.NameId, npc.Position, now)))
                    continue;

                log.Information("[Dead] {0} died at {1}; taking its spot off the map.", npc.Name.TextValue, npc.Position);
                var rank = MarkRank(npc.NameId);
                if (rank >= 2)
                {
                    memory.Marks[Key(territory, npc.NameId)] = now;
                    SaveMemory();
                    log.Information("[Dead] Hunt mark {0}: remembered for its respawn window.", npc.Name.TextValue);
                }
                else if (rank == 0 && ((NativeObject*)npc.Address)->FateId == 0 && homes.TryGetValue(id, out var home))
                {
                    timing.Add(new Timed(id, npc.NameId, home, now));
                }
            }
            else if (npc.IsTargetable)
            {
                alive.Add(npc.NameId);
                // The same one getting up again, or a new one where it lived.
                var back = timing.FindIndex(t => t.NameId == npc.NameId
                    && (t.Id == id || (!homes.ContainsKey(id) && Near(npc.Position.X, npc.Position.Z, t.Home))));
                if (back >= 0)
                {
                    Learn(territory, npc.Name.TextValue, timing[back], now);
                    deaths.Remove(timing[back].Id);
                    timing.RemoveAt(back);
                }

                homes.TryAdd(id, npc.Position);
                if (deaths.Remove(id))
                    log.Information("[Dead] {0} is back.", npc.Name.TextValue);
                if (memory.Marks.Remove(Key(territory, npc.NameId)))
                    SaveMemory();
            }
        }

        foreach (var (id, death) in deaths.ToList())
        {
            if (now - death.When >= LongestTimed)
                deaths.Remove(id);
        }
    }

    private static string Key(uint territory, uint nameId) => $"{territory}:{nameId}";

    // 1 is a B rank, 2 an A rank, 3 an S rank; 0 is an ordinary monster.
    private byte MarkRank(uint nameId)
    {
        markRanks ??= dataManager.GetExcelSheet<NotoriousMonster>().Where(n => n.BNpcName.RowId != 0 && n.Rank is 1 or 2 or 3)
            .GroupBy(n => n.BNpcName.RowId).ToDictionary(g => g.Key, g => g.First().Rank);
        return markRanks.GetValueOrDefault(nameId);
    }

    private void Learn(uint territory, string name, Timed timed, DateTime now)
    {
        var seconds = (int)Math.Round((now - timed.When).TotalSeconds);
        // Quicker than this is another of its kind standing where it lived, not the same one back.
        if (seconds < Soonest)
            return;

        var key = Key(territory, timed.NameId);
        if (!memory.Times.TryGetValue(key, out var samples))
            memory.Times[key] = samples = new List<int>();
        samples.Add(seconds);
        // The last few, so one odd measurement doesn't decide it.
        if (samples.Count > 5)
            samples.RemoveAt(0);
        SaveMemory();
        log.Information("[Dead] Timed {0}: back after {1} s; now using {2} s.", name, seconds, (int)Learned(territory, timed.NameId)!.Value.TotalSeconds);
    }

    private const int Soonest = 15;

    // The lowest level this monster has been seen at here, or 0.
    private int LevelOf(uint nameId) => sightings.Concat(Bundled.Value)
        .Where(s => s.Territory == deathsTerritory && s.NameId == nameId && s.Level > 0).Select(s => s.Level).DefaultIfEmpty(0).Min();

    // For one not timed yet. The lowest levels come back quickly; otherwise the timed monster here nearest its level
    // is the best guess, then the middle of what has been timed in this zone.
    private TimeSpan Estimate(uint nameId)
    {
        var level = LevelOf(nameId);
        if (level is > 0 and <= 5)
            return TimeSpan.FromSeconds(26);
        var zone = $"{deathsTerritory}:";
        var timed = memory.Times.Where(t => t.Key.StartsWith(zone, StringComparison.Ordinal))
            .SelectMany(t => t.Value).Where(s => s >= Soonest).Order().ToList();
        if (level > 0)
        {
            var near = memory.Times.Where(t => t.Key.StartsWith(zone, StringComparison.Ordinal) && t.Value.Any(s => s >= Soonest))
                .Select(t => (Id: uint.Parse(t.Key[zone.Length..]), Seconds: t.Value.Where(s => s >= Soonest).Order().ElementAt((t.Value.Count(s => s >= Soonest) - 1) / 2)))
                .Select(t => (t.Seconds, Level: LevelOf(t.Id))).Where(t => t.Level > 0)
                .OrderBy(t => Math.Abs(t.Level - level)).ToList();
            if (near.Count > 0)
                return TimeSpan.FromSeconds(near[0].Seconds);
        }

        return timed.Count > 0 ? TimeSpan.FromSeconds(timed[timed.Count / 2]) : Down;
    }

    // The middle one of the measured times, or null when this monster hasn't been timed.
    private TimeSpan? Learned(uint territory, uint nameId) => memory.Times.TryGetValue(Key(territory, nameId), out var samples) && samples.Any(s => s >= Soonest)
        ? TimeSpan.FromSeconds(samples.Where(s => s >= Soonest).Order().ElementAt((samples.Count(s => s >= Soonest) - 1) / 2))
        : null;

    private void SaveMemory()
    {
        try
        {
            File.WriteAllText(memoryPath, JsonSerializer.Serialize(memory));
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not save the respawn times.");
        }
    }

    // How long this one's spot stays off the map, and whether that is a known time or a guess.
    private (TimeSpan Down, bool Known) Away(uint nameId) => MarkRank(nameId) == 1
        ? (MarkDown, true)
        : Learned(deathsTerritory, nameId) is { } learned ? (learned, true) : (Estimate(nameId), false);

    // The earliest and latest an A or S rank can be back after dying.
    private (TimeSpan From, TimeSpan To) Window(byte rank, uint nameId)
    {
        // Each S rank has its own published window.
        if (rank == 3 && SpecialMarks.For(nameId, dataManager) is { } mark)
            return (TimeSpan.FromHours(mark.From), TimeSpan.FromHours(mark.To));

        var first = dataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(clientState.TerritoryType)?.ExVersion.RowId == 0;
        if (rank == 2)
            return first ? (TimeSpan.FromMinutes(200), TimeSpan.FromHours(5)) : (TimeSpan.FromHours(4), TimeSpan.FromHours(6));

        return first ? (TimeSpan.FromHours(42), TimeSpan.FromHours(84)) : (TimeSpan.FromHours(84), TimeSpan.FromHours(132));
    }

    /// <summary>For an A or S rank you saw die: when it can be back. Empty otherwise.</summary>
    public string MarkNote(IReadOnlyList<MapEntity> group)
    {
        if (group.Count == 0 || group[0].Category != EntityCategory.HuntMark)
            return string.Empty;

        var rank = MarkRank(group[0].DataId);
        if (rank < 2 || !memory.Marks.TryGetValue(Key(clientState.TerritoryType, group[0].DataId), out var when))
            return string.Empty;

        var (from, to) = Window(rank, group[0].DataId);
        var since = DateTime.UtcNow - when;
        if (since >= to)
            return string.Empty;

        return since < from ? $"back in {Long(from - since)} to {Long(to - since)}" : $"may be back (window ends in {Long(to - since)})";

        static string Long(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00}" : $"{Math.Max(t.Minutes, 1)} min";
    }

    /// <summary>
    /// The spots among these whose monster was killed lately, with the wait left and the whole wait. Both are zero when
    /// there is no known time to count down.
    /// </summary>
    public Dictionary<MapEntity, (TimeSpan Left, TimeSpan Total)> DeadSpots(IReadOnlyList<MapEntity> group)
    {
        var dead = new Dictionary<MapEntity, (TimeSpan Left, TimeSpan Total)>();
        if (group.Count == 0 || group[0].Category is not (EntityCategory.Monster or EntityCategory.HuntMark))
            return dead;

        var now = DateTime.UtcNow;
        var hunt = group[0].Category == EntityCategory.HuntMark;
        // An A or S rank stays off until its window opens.
        if (hunt && MarkRank(group[0].DataId) is var rank and >= 2)
        {
            if (memory.Marks.TryGetValue(Key(clientState.TerritoryType, group[0].DataId), out var when) && now - when < Window(rank, group[0].DataId).From)
            {
                foreach (var entity in group)
                    dead[entity] = (TimeSpan.Zero, TimeSpan.Zero);
            }

            return dead;
        }

        foreach (var death in deaths.Values)
        {
            if (!group.Any(e => e.DataId == death.NameId))
                continue;

            var (down, _) = Away(death.NameId);
            if (now - death.When >= down)
                continue;

            // One not timed yet counts down from the usual wait, so there's still a ring to watch.
            var wait = (down - (now - death.When), down);
            // There is only one of a hunt mark, so all its possible spots go, until it is seen again.
            if (hunt)
            {
                if (!alive.Contains(death.NameId))
                {
                    foreach (var entity in group)
                        dead[entity] = wait;
                }

                continue;
            }

            var spot = group.Where(e => e.DataId == death.NameId && !dead.ContainsKey(e) && Near(e.World.X, e.World.Z, death.At, Pulled))
                .MinBy(e => Vector2.DistanceSquared(new Vector2(e.World.X, e.World.Z), new Vector2(death.At.X, death.At.Z)));
            if (spot != null)
                dead[spot] = wait;
        }

        return dead;
    }

    /// <summary>The wait left for each of this entry's monsters with a known time, soonest first.</summary>
    public List<TimeSpan> Waits(IReadOnlyList<MapEntity> group)
    {
        if (group.Count == 0 || group[0].Category is not (EntityCategory.Monster or EntityCategory.HuntMark))
            return new List<TimeSpan>();

        var now = DateTime.UtcNow;
        return deaths.Values.Where(d => group.Any(e => e.DataId == d.NameId) && MarkRank(d.NameId) < 2)
            .Select(d => (Away: Away(d.NameId), d.When))
            .Where(d => d.Away.Known)
            .Select(d => d.Away.Down - (now - d.When)).Where(t => t > TimeSpan.Zero).OrderBy(t => t).ToList();
    }

    /// <summary>Time until the first of this entry's dead spots is back, or zero when there is no known time.</summary>
    public TimeSpan RespawnsIn(IReadOnlyList<MapEntity> group) => Waits(group).FirstOrDefault();

    /// <summary>Whether this entry's monster was killed lately and none of it is alive around you.</summary>
    public bool IsDown(IReadOnlyList<MapEntity> group) =>
        DeadSpots(group).Count > 0 && !group.Any(e => alive.Contains(e.DataId));

    /// <summary>Seen spawn points that the known list doesn't already have.</summary>
    public List<MapEntity> Extra(uint territory, IReadOnlyList<MapEntity> known)
    {
        var names = dataManager.GetExcelSheet<BNpcName>();
        var monsters = known.Where(e => e.Category is EntityCategory.Monster or EntityCategory.HuntMark).ToLookup(e => e.DataId);
        var extra = new List<MapEntity>();
        // Yours first, then the ones that came with Lantern for instances.
        foreach (var s in sightings.Concat(Bundled.Value).Where(s => s.Territory == territory))
        {
            var same = monsters[s.NameId].ToList();
            var at = new Vector3(s.X, s.Y, s.Z);
            var name = names.GetRowOrDefault(s.NameId)?.Singular.ExtractText();
            if (string.IsNullOrWhiteSpace(name) || same.Any(e => Near(e.World.X, e.World.Z, at))
                || extra.Any(e => e.DataId == s.NameId && Near(e.World.X, e.World.Z, at)))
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

    // Gathered inside instances and merged in with tools/merge_sightings.py.
    private static readonly Lazy<List<Sighting>> Bundled = new(() =>
    {
        using var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("instance_sightings.json");
        return stream == null ? new() : JsonSerializer.Deserialize<List<Sighting>>(stream) ?? new();
    });

    // Not towns, the Gold Saucer and its square, open field zones, inns or housing.
    private bool InInstance(uint territory) =>
        dataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory) is { } zone
        && zone.TerritoryIntendedUse.RowId is not (0 or 1 or 2 or 13 or 14 or 20 or 23);

    private List<Sighting> OwnInstances => sightings.Where(s => InInstance(s.Territory)).ToList();

    /// <summary>How many spots you've seen inside instances, and in how many of them.</summary>
    public (int Spots, int Zones) InstanceCount()
    {
        var mine = OwnInstances;
        return (mine.Count, mine.Select(s => s.Territory).Distinct().Count());
    }

    /// <summary>
    /// Writes your instance sightings to a file you can send in: zone, monster, position and level, nothing about
    /// you. Returns how many were written.
    /// </summary>
    public int Export(string file)
    {
        var mine = OwnInstances;
        File.WriteAllText(file, JsonSerializer.Serialize(mine));
        log.Information("[Lists] Saved {0} instance sightings to a file.", mine.Count);
        return mine.Count;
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
