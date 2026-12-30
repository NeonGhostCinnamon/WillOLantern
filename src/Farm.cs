using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace MapSidebar;

/// <summary>
/// Takes you from spawn to spawn of one monster, targets and attacks each living one, and turns on your
/// combat plugin with the command set in Settings.
/// </summary>
public sealed class Farm
{
    private const float ArrivedDistance = 12f;
    private const float AttackGap = 3f;
    private const float DismountGap = 8f;
    // Spots this close can be seen to be empty without walking to them.
    private const float EmptyWithin = 40f;
    // Spawn spots closer together than this are one camp, visited as one.
    private const float CampRadius = 35f;
    // Roughly how long before a cleared spot is worth another look.
    private static readonly TimeSpan Respawn = TimeSpan.FromSeconds(90);

    private readonly Navigation navigation;
    private readonly IObjectTable objectTable;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly ITargetManager targetManager;
    private readonly CombatBridge combat;
    private readonly Configuration config;
    private readonly Stopwatch lastPull = Stopwatch.StartNew();
    private ulong engaged;
    // The last monster logged as gone for.
    private ulong fighting;
    // Living monsters that couldn't be walked to.
    private readonly HashSet<ulong> unreachable = new();
    private readonly Stopwatch timer = Stopwatch.StartNew();
    // The camps in the order they are patrolled, and when each was last seen to be empty (or given up on).
    private List<List<MapEntity>> camps = new();
    private readonly Dictionary<int, DateTime> checkedAt = new();
    private int camp = -1;
    // Set on reaching a camp: how long to look around before moving on.
    private Stopwatch? looking;
    private TimeSpan lookFor;
    private readonly IPluginLog log;
    private List<MapEntity> points = new();
    private HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
    private MapEntity? target;
    private uint territory;
    private int attempts;

    public Farm(Navigation navigation, IObjectTable objectTable, IClientState clientState, ICondition condition,
        ITargetManager targetManager, CombatBridge combat, Configuration config, IPluginLog log)
    {
        this.log = log;
        this.navigation = navigation;
        this.objectTable = objectTable;
        this.clientState = clientState;
        this.condition = condition;
        this.targetManager = targetManager;
        this.combat = combat;
        this.config = config;
    }

    /// <summary>Which of these spots had their monster killed lately, and the wait left on each.</summary>
    public Func<IReadOnlyList<MapEntity>, Dictionary<MapEntity, (TimeSpan Left, TimeSpan Total)>>? Dead { get; set; }

    // When each dead spot seen so far is due back.
    private readonly Dictionary<MapEntity, DateTime> due = new();

    // Roughly how fast you get about, to weigh a walk against a wait.
    private const float YalmsASecond = 12f;

    /// <summary>Where a monster comes in your order; lower goes first.</summary>
    public Func<string, int> Rank { get; set; } = _ => 0;

    /// <summary>The monster being farmed, or null.</summary>
    public string? Name { get; private set; }

    /// <summary>Why the combat plugin could not be started, or empty.</summary>
    public string Problem { get; private set; } = string.Empty;

    /// <summary>Still farming this monster, but not moving or fighting until resumed.</summary>
    public bool Paused { get; private set; }

    public void Pause()
    {
        if (Name == null)
            return;

        Paused = true;
        engaged = 0;
        navigation.Stop();
        combat.Stop(config.CombatStopCommand);
    }

    public void Resume()
    {
        Paused = false;
        attempts = 0;
        looking = null;
    }

    // Farmed monsters gone for and not yet seen dead, so each kill is counted once.
    private readonly HashSet<ulong> fought = new();
    private bool resting;
    private string? finished;

    /// <summary>Farmed monsters killed since Farm started.</summary>
    public int Kills { get; private set; }

    /// <summary>Stop at this many; 0 is no limit.</summary>
    public int Goal { get; set; }

    /// <summary>Whether a number was set for any monster in this hunt.</summary>
    public bool HasLimits => limits.Count > 0;

    /// <summary>The item the goal counts in your bags; 0 counts kills.</summary>
    public uint GoalItem { get; set; }

    /// <summary>How far along the goal is: kills, or how many of the item you are carrying.</summary>
    public unsafe int Progress
    {
        get
        {
            if (GoalItem == 0)
                return Kills;

            var inventory = InventoryManager.Instance();
            return inventory == null ? 0 : inventory->GetInventoryItemCount(GoalItem);
        }
    }

    // How many of each monster were asked for, and how many have died. One with a drop counts that item instead.
    private readonly Dictionary<string, int> limits = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> killed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (uint Item, int Had)> drops = new(StringComparer.OrdinalIgnoreCase);
    private bool allDone;

    // Kills of this monster, or how many of its item you have gained.
    private int Have(string name) => drops.TryGetValue(name, out var drop)
        ? Math.Max(SessionStats.Carried(drop.Item) - drop.Had, 0)
        : killed.GetValueOrDefault(name);

    /// <summary>Each monster's count so far and the number asked for (0 is no limit). Item 0 counts kills.</summary>
    public IEnumerable<(string Name, int Have, int Limit, uint Item)> PerMonster => points.Select(p => p.Name)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(n => (n, Have(n), limits.GetValueOrDefault(n), drops.GetValueOrDefault(n).Item));

    /// <summary>What one monster is farmed for: so many kills, or so many of one of its drops; 0 is no limit.</summary>
    public void SetTarget(string name, uint item, int amount)
    {
        if (Name == null || (item == drops.GetValueOrDefault(name).Item && amount == limits.GetValueOrDefault(name)))
            return;

        // A newly picked item counts from what you carry now; changing only the number keeps the count.
        if (item == 0)
            drops.Remove(name);
        else if (item != drops.GetValueOrDefault(name).Item)
            drops[name] = (item, SessionStats.Carried(item));
        if (amount > 0)
            limits[name] = amount;
        else
            limits.Remove(name);
        log.Information("[Farm] {0}: stop at {1} (0 is no limit), counting item {2} (0 is kills).", name, amount, item);
        Refresh();
    }

    /// <summary>Takes one monster out of the running farm; the farm ends when that was the last.</summary>
    public void Drop(string name)
    {
        if (Name == null || !points.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return;

        log.Information("[Farm] {0} was unticked; no longer hunting it.", name);
        var rest = points.Where(p => !p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rest.Count == 0)
        {
            Stop();
            return;
        }

        points = rest;
        limits.Remove(name);
        killed.Remove(name);
        drops.Remove(name);
        names = rest.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Name = names.Count == 1 ? rest[0].Name : $"{names.Count} monsters";
        // The camps are worked out again, and whatever was being walked to is let go.
        camps = new();
        camp = -1;
        looking = null;
        target = null;
        engaged = 0;
        navigation.Stop();
        Refresh();
    }

    // Drops the monsters that have had their number from the hunt, and brings back any that are wanted again.
    private void Refresh()
    {
        var left = points.Select(p => p.Name).Where(n => !limits.TryGetValue(n, out var limit) || Have(n) < limit)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        allDone = left.Count == 0;
        if (allDone || left.SetEquals(names))
            return;

        log.Information("[Farm] Now hunting: {0}.", string.Join(", ", left));
        names = left;
        // Points stay, so their counts can still be shown; the camps are worked out again.
        camps = new();
        camp = -1;
        looking = null;
    }

    /// <summary>Waiting for your health to come back before pulling anything else.</summary>
    public bool Resting => resting;

    /// <summary>The farmed monsters' name ids.</summary>
    public IEnumerable<uint> NameIds => points.Select(p => p.DataId).Distinct();

    /// <summary>Kills and drops across every farm.</summary>
    public SessionStats Session { get; } = new();

    /// <summary>Why Farm ended by itself, given once.</summary>
    public string? TakeFinished()
    {
        var message = finished;
        finished = null;
        return message;
    }

    public string Start(IReadOnlyList<MapEntity> group)
    {
        // FATE spawns are left out: those monsters only belong to their FATE.
        due.Clear();
        points = group.Where(e => e.HasPosition && !e.Unusual).ToList();
        if (points.Count == 0)
            return group.Any(e => e.Unusual) ? "That one only appears in FATEs, so there is nothing to farm." : "No spawn positions to farm.";

        fighting = 0;
        fought.Clear();
        Kills = 0;
        limits.Clear();
        killed.Clear();
        drops.Clear();
        allDone = false;
        Goal = 0;
        GoalItem = 0;
        resting = false;
        finished = null;
        checkedAt.Clear();
        camps = new();
        camp = -1;
        looking = null;
        unreachable.Clear();
        navigation.ClearStuck();
        target = null;
        Paused = false;
        territory = clientState.TerritoryType;
        names = points.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Name = names.Count == 1 ? points[0].Name : $"{names.Count} monsters";
        Session.Watch(NameIds);
        log.Information("[Farm] Started: {0}, {1} spawn spots.", Name, points.Count);
        return $"Farming {Name}.";
    }

    public void Stop()
    {
        if (Name == null)
            return;

        log.Information("[Farm] Stopped: {0}.", Name);
        Name = null;
        Paused = false;
        engaged = 0;
        navigation.Stop();
        combat.Stop(config.CombatStopCommand);
    }

    /// <summary>Targets a living monster, gets to it, gets off the mount and starts the fight.</summary>
    private unsafe void Engage(IGameObject monster, Vector3 playerPosition, float playerRadius)
    {
        targetManager.Target = monster;
        var gap = Vector3.Distance(playerPosition, monster.Position) - playerRadius - monster.HitboxRadius;
        var mounted = condition[ConditionFlag.Mounted];
        var actions = ActionManager.Instance();

        if (gap > (mounted ? DismountGap : AttackGap))
        {
            // Turn off any route to a spawn point, and head for the monster itself.
            if (engaged != monster.GameObjectId || !navigation.Busy)
            {
                engaged = monster.GameObjectId;
                navigation.MoveNear(monster.Position);
            }

            return;
        }

        if (actions == null)
            return;

        if (mounted)
        {
            // General action 23 is Dismount. You keep moving; in the air the first press brings you down.
            if (condition[ConditionFlag.InFlight])
                navigation.Land(monster.Position);
            actions->UseAction(ActionType.GeneralAction, 23);
            return;
        }

        navigation.Stop();
        if (config.Combat != CombatPlugin.None)
        {
            var nameId = monster is IBattleNpc npc ? npc.NameId : 0;
            Problem = combat.Start(config.Combat, nameId, config.CombatStartCommand) ?? string.Empty;
        }

        // Action 7 is the basic attack, which pulls the monster. Not repeated once the fight is on.
        if (!condition[ConditionFlag.InCombat] && lastPull.ElapsedMilliseconds > 2000
            && actions->GetActionStatus(ActionType.Action, 7, monster.GameObjectId) == 0)
        {
            lastPull.Restart();
            actions->UseAction(ActionType.Action, 7, monster.GameObjectId);
        }
    }

    private static unsafe bool InFate(IGameObject monster) =>
        ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)monster.Address)->FateId != 0;

    private int classTries;

    /// <summary>False while changing to the class picked for fighting. Never changes in the middle of a fight.</summary>
    private unsafe bool OnFarmClass(uint current)
    {
        if (config.FarmJob == 0 || current == config.FarmJob || condition[ConditionFlag.InCombat])
        {
            classTries = 0;
            return true;
        }

        if (condition[ConditionFlag.Mounted])
        {
            var actions = ActionManager.Instance();
            if (condition[ConditionFlag.InFlight] && objectTable.LocalPlayer is { } flyer)
                navigation.Land(flyer.Position);
            if (actions != null)
                actions->UseAction(ActionType.GeneralAction, 23);
            return false;
        }

        navigation.Stop();
        // A change takes a moment to show, and can be refused for a moment, so it is asked for a few times.
        if (++classTries > 8 || (!Gather.Equip(config.FarmJob) && classTries > 4))
        {
            classTries = 0;
            finished = "Farm stopped: couldn't change to the class picked in Settings. Save a gearset for it.";
            log.Information("[Farm] Couldn't change to class {0}.", config.FarmJob);
            Stop();
        }
        else if (classTries == 1)
        {
            log.Information("[Farm] Changing to class {0}.", config.FarmJob);
        }

        return false;
    }

    public void Tick()
    {
        if (Name == null || timer.ElapsedMilliseconds < 500)
            return;

        timer.Restart();
        var player = objectTable.LocalPlayer;
        if (player == null || clientState.TerritoryType != territory || condition[ConditionFlag.Unconscious])
        {
            Stop();
            return;
        }

        foreach (var dead in objectTable.Where(o => o.IsDead && fought.Contains(o.GameObjectId)).ToList())
        {
            fought.Remove(dead.GameObjectId);
            Kills++;
            Session.Kill(dead.Name.TextValue);
            log.Information("[Farm] Kill {0}: {1}.", Kills, dead.Name.TextValue);
            killed[dead.Name.TextValue] = killed.GetValueOrDefault(dead.Name.TextValue) + 1;
        }

        // A reached goal ends Farm once you are out of the fight.
        // Drops land a moment after the kill, so this is checked every time.
        if (limits.Count > 0)
            Refresh();
        var reached = allDone || (Goal > 0 && Progress >= Goal);
        var full = config.StopWhenBagsFull && SessionStats.BagsFull();
        if (full && !condition[ConditionFlag.InCombat])
        {
            finished = "Farm stopped: your bags are full.";
            log.Information("[Farm] Bags are full.");
            Stop();
            return;
        }

        if (reached && !condition[ConditionFlag.InCombat])
        {
            finished = GoalItem == 0 || allDone ? $"Farm finished: {Kills} kills." : $"Farm finished: you have {Progress} of the item.";
            log.Information("[Farm] Goal of {0} reached (item {1}).", Goal, GoalItem);
            Stop();
            return;
        }

        if (Paused)
            return;

        if (!OnFarmClass(player.ClassJob.RowId))
            return;

        var health = player.MaxHp == 0 ? 100 : (int)(100L * player.CurrentHp / player.MaxHp);
        if (!resting && config.LowHealth > 0 && health < config.LowHealth)
        {
            resting = true;
            log.Information("[Farm] Health at {0}%; not pulling anything new until it recovers.", health);
        }
        else if (resting && (config.LowHealth == 0 || health >= Math.Min(95, config.LowHealth + 40)))
        {
            resting = false;
            attempts = 0;
            log.Information("[Farm] Health at {0}%; carrying on.", health);
        }

        var holding = resting || reached || full;

        if (navigation.Stuck && engaged != 0)
        {
            unreachable.Add(engaged);
            engaged = 0;
            navigation.ClearStuck();
        }

        bool Alive(IGameObject o) => o.ObjectKind == ObjectKind.BattleNpc && !o.IsDead && o.IsTargetable
            && !unreachable.Contains(o.GameObjectId) && Vector3.Distance(o.Position, player.Position) <= config.ChaseDistance;
        float Near(IGameObject o) => Vector3.Distance(o.Position, player.Position);

        // Whatever is attacking you (or your chocobo) is fought first, wanted or not. The fight already started is
        // finished before turning to another.
        IGameObject? living = null;
        if (condition[ConditionFlag.InCombat])
        {
            var mine = objectTable.Where(o => o.OwnerId == player.EntityId).Select(o => o.GameObjectId)
                .Append(player.GameObjectId).ToHashSet();
            living = objectTable
                .Where(o => Alive(o) && (mine.Contains(o.TargetObjectId)
                    || (o.GameObjectId == engaged && o.GameObjectId == targetManager.Target?.GameObjectId)))
                .OrderByDescending(o => o.GameObjectId == engaged)
                .ThenByDescending(o => names.Contains(o.Name.TextValue))
                .ThenBy(Near)
                .FirstOrDefault();
        }

        // Otherwise the farmed monster: stay on the one already targeted, or take the closest.
        if (!holding)
        {
            living ??= objectTable
                .Where(o => Alive(o) && names.Contains(o.Name.TextValue) && !InFate(o))
                .OrderByDescending(o => o.GameObjectId == targetManager.Target?.GameObjectId)
                .ThenBy(o => Rank(o.Name.TextValue))
                .ThenBy(Near)
                .FirstOrDefault();
        }
        if (living != null)
        {
            attempts = 0;
            looking = null;
            if (living.GameObjectId != fighting)
            {
                fighting = living.GameObjectId;
                log.Information("[Farm] Going for {0}{1}.", living.Name.TextValue,
                    names.Contains(living.Name.TextValue) ? string.Empty : " (it attacked you)");
            }

            if (names.Contains(living.Name.TextValue))
                fought.Add(living.GameObjectId);
            Engage(living, player.Position, player.HitboxRadius);
            return;
        }

        // Resting, or in combat with nothing that can be picked out: stay put.
        if (holding || condition[ConditionFlag.InCombat])
        {
            if (navigation.Busy)
                navigation.Stop();
            return;
        }

        var here = new Vector2(player.Position.X, player.Position.Z);
        float Away(MapEntity e) => Vector2.Distance(here, new Vector2(e.World.X, e.World.Z));

        Patrol(here, Away);
    }

    /// <summary>
    /// With nothing alive in sight: goes round the camps in one steady loop. A route is finished before the next is
    /// chosen, and there is a short look around at each camp.
    /// </summary>
    private void Patrol(Vector2 here, Func<MapEntity, float> away)
    {
        if (camps.Count == 0)
            camps = Camps(points.Where(p => names.Contains(p.Name)).ToList(), here);

        // Camps you pass close to are empty too, so they are skipped. The one being headed for is left alone.
        var now = DateTime.UtcNow;
        for (var i = 0; i < camps.Count; i++)
        {
            if (i != camp && camps[i].Any(p => away(p) <= EmptyWithin))
                checkedAt[i] = now;
        }

        if (target != null)
        {
            if (navigation.Busy)
                return;

            // The route ended short (a fight, a dismount): ask again, a few times at most.
            if (looking == null && away(target) > ArrivedDistance && attempts < 3 && !navigation.Stuck)
            {
                attempts++;
                navigation.MoveTo(new[] { target });
                return;
            }

            if (looking == null)
            {
                looking = Stopwatch.StartNew();
                // Somewhere between 40% of the longest and the longest, so it isn't the same each time.
                lookFor = TimeSpan.FromSeconds(config.LookSeconds * (0.4 + (Random.Shared.NextDouble() * 0.6)));
                log.Information("[Farm] Camp {0} of {1} is empty ({2:F0} yalms from the spot); looking around for {3:F1}s.",
                    camp + 1, camps.Count, away(target), lookFor.TotalSeconds);
            }

            if (looking.Elapsed < lookFor)
                return;

            checkedAt[camp] = now;
        }

        var next = NextCamp(now, away);
        // Not always the same spot of a camp.
        var spot = camps[next][Random.Shared.Next(camps[next].Count)];
        var waiting = next == camp && away(spot) <= CampRadius;
        camp = next;
        target = spot;
        looking = null;
        attempts = 0;
        navigation.ClearStuck();
        // Nowhere else to go: stay here until something respawns.
        if (waiting)
            return;

        log.Information("[Farm] Heading to camp {0} of {1}, {2:F0} yalms away.", camp + 1, camps.Count, away(spot));
        attempts++;
        navigation.MoveTo(new[] { spot });
    }

    // The camp where one is soonest to be had: the walk there, plus whatever wait is left when you arrive. A spot
    // whose monster you haven't killed and haven't looked at lately counts as up.
    private int NextCamp(DateTime now, Func<MapEntity, float> away)
    {
        var dead = new Dictionary<MapEntity, (TimeSpan Left, TimeSpan Total)>();
        if (Dead != null)
        {
            foreach (var kind in points.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            foreach (var (spot, wait) in Dead(kind.ToList()))
            {
                dead[spot] = wait;
                if (wait.Total > TimeSpan.Zero)
                    due[spot] = now + wait.Left;
            }
        }

        double Ready(int i) => camps[i].Where(p => names.Contains(p.Name)).Min(p =>
        {
            // Zero all round is a rank mark with its window still hours off.
            if (dead.TryGetValue(p, out var wait))
                return wait.Total > TimeSpan.Zero ? wait.Left.TotalSeconds : 3600d;
            // Back since it was last looked at, so it is there to find.
            if (!checkedAt.TryGetValue(i, out var looked) || (due.TryGetValue(p, out var back) && back > looked))
                return 0d;
            return Math.Max((Respawn - (now - looked)).TotalSeconds, 0d);
        });

        double Cost(int i) => Math.Max(camps[i].Min(away) / YalmsASecond, Ready(i));

        var round = Enumerable.Range(1, camps.Count).Select(step => (camp + step) % camps.Count).ToList();
        // Your order comes first: a later monster's camp only when none of an earlier one's is nearly ready.
        int First(int i) => camps[i].Min(p => Rank(p.Name));
        var soon = round.Where(i => Ready(i) <= 30d).ToList();
        if (soon.Count > 0)
        {
            var best = soon.Min(First);
            round = soon.Where(i => First(i) == best).ToList();
        }

        return round.MinBy(Cost);
    }

    // Groups the spawn spots into camps, ordered by walking from each to the closest one not yet listed.
    private static List<List<MapEntity>> Camps(List<MapEntity> spots, Vector2 from)
    {
        static Vector2 Flat(MapEntity e) => new(e.World.X, e.World.Z);

        var left = spots.ToList();
        var grouped = new List<List<MapEntity>>();
        while (left.Count > 0)
        {
            var seed = left[0];
            var members = left.Where(p => Vector2.Distance(Flat(p), Flat(seed)) <= CampRadius).ToList();
            left.RemoveAll(members.Contains);
            grouped.Add(members);
        }

        var ordered = new List<List<MapEntity>>();
        while (grouped.Count > 0)
        {
            var closest = grouped.MinBy(c => Vector2.Distance(from, Flat(c[0])))!;
            grouped.Remove(closest);
            ordered.Add(closest);
            from = Flat(closest[0]);
        }

        return ordered;
    }
}
