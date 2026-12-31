using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>
/// Gathers the selected mining and botany nodes: goes to the closest one that is up, switches to the right job,
/// gathers it until it is gone, then goes on to the next.
/// </summary>
public sealed partial class Gather
{
    private const float InteractDistance = 3.5f;
    private const float AreaReached = 30f;
    private const uint Miner = 16, Botanist = 17;

    private readonly Navigation navigation;
    private readonly IObjectTable objectTable;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly ITargetManager targetManager;
    private readonly IGameGui gameGui;
    private readonly IDataManager data;
    private readonly Configuration config;
    private readonly IPluginLog log;

    private readonly Stopwatch timer = Stopwatch.StartNew();
    private readonly Stopwatch lastClick = Stopwatch.StartNew();
    private readonly HashSet<MapEntity> visited = new();
    private readonly HashSet<ulong> skipped = new();
    // Nodes given up on for not opening; tried again after a while instead of being waited on for ever.
    private readonly HashSet<ulong> refused = new();
    private DateTime retryAt;
    private readonly HashSet<uint> noGearset = new();
    private Dictionary<uint, uint> jobByBase = new();
    private List<MapEntity> points = new();
    private MapEntity? area;
    private ulong heading;
    private uint territory;
    private int areaTries, nodeTries, openTries, clicks, classTries;

    // How close to the next area the gearset is changed, when it is for the other class.
    private const float ChangeWithin = 80f;

    public Gather(Navigation navigation, IObjectTable objectTable, IClientState clientState, ICondition condition,
        ITargetManager targetManager, IGameGui gameGui, IDataManager data, Configuration config, IPluginLog log)
    {
        this.log = log;
        this.config = config;
        this.navigation = navigation;
        this.objectTable = objectTable;
        this.clientState = clientState;
        this.condition = condition;
        this.targetManager = targetManager;
        this.gameGui = gameGui;
        this.data = data;
        Node = new NodeWatch(gameGui, condition, clientState, objectTable, targetManager, log) { Seeking = Seeking };
    }

    /// <summary>Leaving a node, and noticing being stranded on one.</summary>
    public NodeWatch Node { get; }

    public bool Active { get; private set; }
    public bool Paused { get; private set; }
    public string Problem { get; private set; } = string.Empty;

    private string? finished;

    /// <summary>Why Gather ended by itself, given once.</summary>
    public string? TakeFinished()
    {
        var message = finished;
        finished = null;
        return message;
    }

    // The ticked items, each gathered up to its own amount; none ticked takes whatever the node offers.
    private List<(uint Item, int Had, int Amount)> targets = new();
    private int misses;

    private bool Done((uint Item, int Had, int Amount) target) => SessionStats.Carried(target.Item) - target.Had >= target.Amount;

    /// <summary>The first ticked item still short of the amount, or 0.</summary>
    public uint Wanted => targets.FirstOrDefault(t => !Done(t)).Item;

    /// <summary>The ticked item after <see cref="Wanted"/>, or 0.</summary>
    public uint Next => targets.Where(t => !Done(t)).Skip(1).FirstOrDefault().Item;

    /// <summary>How many of <see cref="Wanted"/> have come in since Gather started.</summary>
    public int Got => targets.Where(t => !Done(t)).Select(t => SessionStats.Carried(t.Item) - t.Had).FirstOrDefault();

    /// <summary>The amount asked of <see cref="Wanted"/>.</summary>
    public int Amount => targets.Where(t => !Done(t)).Select(t => t.Amount).FirstOrDefault();

    // For a problem report: each ticked item with how far along it is.
    private string Seeking() => !Active ? "nothing; Lantern isn't gathering"
        : targets.Count == 0 ? "whatever the node offers"
        : string.Join(", ", targets.Select(t => $"{data.GetExcelSheet<Item>().GetRowOrDefault(t.Item)?.Name.ExtractText()} ({t.Item}) {SessionStats.Carried(t.Item) - t.Had} of {t.Amount}"));

    /// <summary>Changes how many of a ticked item to get while running.</summary>
    public void SetAmount(uint item, int amount)
    {
        var at = targets.FindIndex(t => t.Item == item);
        if (at < 0 || targets[at].Amount == amount)
            return;

        targets[at] = (item, targets[at].Had, amount);
        log.Information("[Gather] Item {0}: now {1}.", item, amount);
    }

    /// <summary>Where a node's spot comes in your order, by its base id; lower goes first.</summary>
    public System.Func<uint, int> Rank { get; set; } = _ => 0;

    public void Start(IReadOnlyList<MapEntity> nodes, IReadOnlyList<uint>? items = null, System.Func<uint, int>? amountOf = null)
    {
        targets = (items ?? Array.Empty<uint>()).Select(i => (i, SessionStats.Carried(i), amountOf?.Invoke(i) ?? 1)).ToList();
        misses = 0;
        points = nodes.Where(e => e.HasPosition && e.Category is EntityCategory.Mining or EntityCategory.Botany).ToList();
        if (points.Count == 0)
            return;

        jobByBase = points.GroupBy(p => p.DataId)
            .ToDictionary(g => g.Key, g => g.First().Category == EntityCategory.Mining ? Miner : Botanist);
        visited.Clear();
        leg = null;
        legs = 0;
        spot = null;
        looked.Clear();
        skipped.Clear();
        refused.Clear();
        noGearset.Clear();
        log.Information("[Gather] Started: {0} spots, {1} ticked items.", points.Count, targets.Count);
        area = null;
        heading = 0;
        navigation.ClearStuck();
        Problem = string.Empty;
        classTries = 0;
        finished = null;
        territory = clientState.TerritoryType;
        Active = true;
        Paused = false;
    }

    public void Stop()
    {
        if (!Active)
            return;

        Active = false;
        Paused = false;
        navigation.Stop();
    }

    public void Pause()
    {
        Paused = true;
        navigation.Stop();
    }

    public void Resume()
    {
        Paused = false;
        heading = 0;
        areaTries = 0;
    }

    public unsafe void Tick()
    {
        if (!Active || Paused || timer.ElapsedMilliseconds < 500)
            return;

        timer.Restart();
        var player = objectTable.LocalPlayer;
        if (player == null || clientState.TerritoryType != territory || condition[ConditionFlag.Unconscious])
        {
            Stop();
            return;
        }

        if (targets.Count > 0 && targets.All(Done))
        {
            finished = "Gathered everything you ticked.";
            CloseNode();
            Stop();
            return;
        }

        if (!condition[ConditionFlag.InCombat] && !condition[ConditionFlag.ExecutingGatheringAction]
            && !condition[ConditionFlag.BetweenAreas] && Drink())
            return;

        if (condition[ConditionFlag.Gathering])
        {
            if (navigation.Busy)
                navigation.Stop();
            UseNode();
            return;
        }

        clicks = 0;
        worked = 0;
        if (refused.Count > 0 && DateTime.UtcNow >= retryAt)
        {
            skipped.ExceptWith(refused);
            refused.Clear();
            heading = 0;
        }

        if (config.StopWhenBagsFull && SessionStats.BagsFull())
        {
            finished = "Gather stopped: your bags are full.";
            Stop();
            return;
        }

        if (condition[ConditionFlag.InCombat])
        {
            if (navigation.Busy)
                navigation.Stop();
            return;
        }

        if (condition[ConditionFlag.Mounting] || condition[ConditionFlag.Mounting71] || condition[ConditionFlag.Casting]
            || condition[ConditionFlag.BetweenAreas])
            return;

        var here = new Vector2(player.Position.X, player.Position.Z);
        float Flat(Vector3 p) => Vector2.Distance(here, new Vector2(p.X, p.Z));

        // Nodes only show themselves to their own class, so the switch comes before looking for any.
        if (!OnRightClass(player.ClassJob.RowId, Flat))
            return;

        var sheet = data.GetExcelSheet<GatheringPoint>();
        var node = objectTable
            .Where(o => o.ObjectKind == ObjectKind.GatheringPoint && o.IsTargetable && !skipped.Contains(o.GameObjectId))
            .Select(o => (Object: o, Point: sheet.GetRowOrDefault(o.BaseId)))
            .Select(n => (n.Object, Base: n.Point?.GatheringPointBase.RowId ?? 0, Bonus: HasBonus(n.Point)))
            .Where(n => jobByBase.TryGetValue(n.Base, out var job) && !noGearset.Contains(job))
            .OrderBy(n => Rank(n.Base))
            // With four or more nodes about, the plain ones wait while one with a bonus is up. They are still taken
            // when nothing else is, which is what brings the others back.
            .ThenBy(n => !n.Bonus && NodeSpots.Of(data, n.Base, log).Count >= 4 ? 1 : 0)
            .ThenBy(n => Flat(n.Object.Position))
            .FirstOrDefault();

        if (node.Object != null)
        {
            leg = null;
            spot = null;
            if (node.Bonus && heading != node.Object.GameObjectId)
                log.Information("[Gather] The next node has a bonus.");
            Approach(node.Object, jobByBase[node.Base], player.ClassJob.RowId, Flat(node.Object.Position), player.Position.Y);
            return;
        }

        // Nothing up nearby: go to the closest selected area that hasn't been checked.
        var spots = points.Where(p => !noGearset.Contains(jobByBase[p.DataId])).ToList();
        if (GoToKnownSpot(spots, player.ClassJob.RowId, Flat))
            return;

        if (spots.Count == 1 && LookAround(spots[0], Flat))
        {
            area = spots[0];
            return;
        }

        var level = navigation.Destination is not { } goal || Math.Abs(player.Position.Y - goal.Y) <= 10f;
        if (area == null || (Flat(area.World) <= AreaReached && level) || areaTries >= 3 || navigation.Stuck)
        {
            if (area != null)
                visited.Add(area);
            var open = points.Where(p => !noGearset.Contains(jobByBase[p.DataId])).ToList();
            if (open.Count == 0)
            {
                Stop();
                return;
            }

            if (open.All(visited.Contains))
            {
                visited.Clear();
                skipped.Clear();
            }

            area = open.Where(p => !visited.Contains(p)).OrderBy(p => Rank(p.DataId)).ThenBy(p => Flat(p.World)).First();
            areaTries = 0;
            navigation.Stop();
            navigation.ClearStuck();
        }

        // Already standing there: wait for a node to come up.
        if (navigation.Busy || (Flat(area.World) <= AreaReached && level))
            return;

        areaTries++;
        navigation.MoveTo(new[] { area });
    }

    private static bool HasBonus(GatheringPoint? point)
    {
        if (point is not { } node)
            return false;

        foreach (var bonus in node.GatheringPointBonus)
        {
            if (bonus.RowId != 0)
                return true;
        }

        return false;
    }

    /// <summary>False while a gearset is being changed for the area being started on or arrived at.</summary>
    private unsafe bool OnRightClass(uint current, Func<Vector3, float> away)
    {
        // Far from the next area there is no hurry; getting off the mount would only break the journey.
        if (area != null && away(spot ?? area.World) > ChangeWithin)
            return true;

        var next = area ?? points.Where(p => !noGearset.Contains(jobByBase[p.DataId]))
            .OrderBy(p => Rank(p.DataId)).ThenBy(p => away(p.World)).FirstOrDefault();
        if (next == null)
        {
            // Nothing left that there is a gearset for.
            finished = Problem.Length > 0 ? $"Gather stopped: {Problem}" : "Gather stopped: nothing left to gather.";
            Stop();
            return false;
        }

        var job = jobByBase[next.DataId];
        if (current == job)
        {
            classTries = 0;
            return true;
        }

        var name = job == Miner ? "Miner" : "Botanist";
        if (condition[ConditionFlag.Mounted])
        {
            if (condition[ConditionFlag.InFlight])
                navigation.Land(objectTable.LocalPlayer!.Position);
            var actions = ActionManager.Instance();
            if (actions != null)
                actions->UseAction(ActionType.GeneralAction, 23);
            return false;
        }

        navigation.Stop();
        // A change takes a moment to show, and can be refused for a moment, so it is asked for a few times.
        if (++classTries > 8 || (!Equip(job) && classTries > 4))
        {
            noGearset.Add(job);
            classTries = 0;
            area = null;
            Problem = $"No {name} gearset.";
            log.Information("[Gather] Couldn't change to {0}; save a gearset for it.", name);
        }
        else if (classTries == 1)
        {
            log.Information("[Gather] Changing to {0}.", name);
        }

        return false;
    }

    private unsafe void Approach(IGameObject node, uint job, uint currentJob, float distance, float playerHeight)
    {
        var actions = ActionManager.Instance();
        var mounted = condition[ConditionFlag.Mounted];

        if (heading != node.GameObjectId)
        {
            heading = node.GameObjectId;
            nodeTries = 0;
            openTries = 0;
            navigation.Stop();
            navigation.ClearStuck();
            log.Information("[Gather] Heading to a node {0:0.0} yalms away.", distance);
        }

        if (navigation.Stuck)
        {
            log.Information("[Gather] Couldn't walk to the node; leaving it.");
            skipped.Add(node.GameObjectId);
            navigation.ClearStuck();
            return;
        }

        // Start getting off the mount on the way in, without stopping.
        if (actions != null && mounted && distance <= 8f)
        {
            if (condition[ConditionFlag.InFlight])
                navigation.Land(node.Position);
            actions->UseAction(ActionType.GeneralAction, 23);
        }

        if (distance > InteractDistance || Math.Abs(node.Position.Y - playerHeight) > 4f)
        {
            if (navigation.Busy)
                return;

            // A node that can't be reached is given up on.
            if (++nodeTries > 4)
                GiveUp(node, distance);
            else
                navigation.MoveNear(node.Position);
            return;
        }

        if (actions == null)
            return;

        if (mounted)
        {
            actions->UseAction(ActionType.GeneralAction, 23);
            return;
        }

        // Still walking right up to it after being refused from further out.
        if (openTries >= 3 && navigation.Busy && distance > 1f)
            return;

        navigation.Stop();

        if (currentJob != job)
        {
            if (!Equip(job))
            {
                noGearset.Add(job);
                Problem = $"No {(job == Miner ? "Miner" : "Botanist")} gearset.";
            }

            return;
        }

        if (++openTries > 12)
        {
            GiveUp(node, distance);
            return;
        }

        // The game's reach can be shorter than it looks: if it hasn't opened, step right up to it.
        if (openTries == 3)
        {
            log.Information("[Gather] The node didn't open from {0:0.0} yalms; moving closer.", distance);
            navigation.MoveExact(node.Position);
            return;
        }

        targetManager.Target = node;
        var targets = TargetSystem.Instance();
        if (targets != null)
            targets->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)node.Address, true);
    }

    private void GiveUp(IGameObject node, float distance)
    {
        skipped.Add(node.GameObjectId);
        refused.Add(node.GameObjectId);
        retryAt = DateTime.UtcNow.AddSeconds(15);
        Problem = "A node wouldn't open; trying it again shortly.";
        log.Information("[Gather] Gave up on a node at {0:0.0} yalms for now.", distance);
    }

    // Takes one item from the open node: the first that isn't a shard, crystal or cluster, if there is one.
    private unsafe void UseNode()
    {
        if (Collectable())
            return;

        if (condition[ConditionFlag.ExecutingGatheringAction] || lastClick.ElapsedMilliseconds < 1500)
            return;

        var pointer = gameGui.GetAddonByName("Gathering");
        if (pointer.IsNull || !pointer.IsVisible)
            return;

        var addon = (AtkUnitBase*)pointer.Address;
        if (!addon->IsReady)
            return;

        NewNode();
        if (Reveal(addon))
            return;

        var slot = -1;
        for (var i = 0; i < 8; i++)
        {
            var at = 6 + (i * 11);
            if (at >= addon->AtkValuesCount)
                break;

            var item = addon->AtkValues[at].UInt;
            if (item == 0)
                continue;

            if (slot < 0)
                slot = i;
            if (item >= 20)
            {
                slot = i;
                break;
            }
        }

        // Ticked items only: take the first one this node has, and leave nodes with none of them.
        if (targets.Count > 0)
        {
            var found = -1;
            foreach (var target in targets.Where(t => !Done(t)))
            {
                for (var i = 0; i < 8 && found < 0 && 6 + (i * 11) < addon->AtkValuesCount; i++)
                {
                    if (addon->AtkValues[6 + (i * 11)].UInt % 1000000 == target.Item)
                        found = i;
                }

                if (found >= 0)
                    break;
            }

            // Meanwhile, what was picked for a node that should have it.
            var instead = false;
            foreach (var target in targets.Where(t => !Done(t)))
            {
                if (found >= 0)
                    break;
                if (!config.GatherFallback.TryGetValue(target.Item, out var other) || !NodeHolds(target.Item))
                    continue;

                for (var i = 0; i < 8 && found < 0 && 6 + (i * 11) < addon->AtkValuesCount; i++)
                {
                    if (addon->AtkValues[6 + (i * 11)].UInt % 1000000 == other)
                        (found, instead) = (i, true);
                }
            }

            // A treasure map is down to luck, and new nodes only come up once others are used up. So a node without
            // one is still worked to the end: its shards if it has any, or whatever it has.
            if (found < 0 && MapRun && config.MapShards)
            {
                for (var i = 0; i < 8 && 6 + (i * 11) < addon->AtkValuesCount; i++)
                {
                    var item = addon->AtkValues[6 + (i * 11)].UInt % 1000000;
                    if (item == 0 || (found >= 0 && item >= 20))
                        continue;

                    (found, instead) = (i, true);
                    // Shards, crystals and clusters are the item numbers under 20.
                    if (item < 20)
                        break;
                }
            }

            // Items that only turn up sometimes are given five times as long.
            if (found < 0 && ++misses >= config.GatherMisses * (MayBeMissing() ? 5 : 1))
            {
                finished = $"Gather stopped: nothing you ticked was in the last {misses} nodes.";
                Node.Leave("too many nodes without a ticked item");
                Stop();
                return;
            }

            if (found >= 0)
                misses = 0;
            slot = found;
            fallingBack = instead;
        }
        else
        {
            fallingBack = false;
        }

        // Nothing to take, or clicking isn't getting anywhere: leave this node.
        if (slot < 0 || ++clicks > 20)
        {
            if (targetManager.Target is { } stuck)
                skipped.Add(stuck.GameObjectId);
            lastClick.Restart();
            Node.Leave(slot < 0 ? "nothing here to take" : "clicking was not getting anywhere");
            return;
        }

        // No GP is spent on the stand-in: it is wanted for showing the hidden one.
        if (!fallingBack && Boost(addon, slot))
        {
            clicks--;
            return;
        }

        lastClick.Restart();
        Problem = string.Empty;
        var value = new AtkValue { Type = AtkValueType.Int, Int = slot };
        addon->FireCallback(1, &value, true);
    }

    private bool fallingBack;

    // Looking for a treasure map, which goes on until one turns up.
    private bool MapRun => targets.Any(t => TreasureMaps.All.Any(m => m.Map == t.Item));

    private void CloseNode()
    {
        var pointer = gameGui.GetAddonByName("Gathering");
        if (!pointer.IsNull && pointer.IsVisible)
            Node.Leave("got everything ticked");
    }

    internal static unsafe bool Equip(uint job)
    {
        var gearsets = RaptureGearsetModule.Instance();
        if (gearsets == null)
            return false;

        var best = -1;
        var bestLevel = -1;
        for (var i = 0; i < 100; i++)
        {
            if (!gearsets->IsValidGearset(i))
                continue;

            var set = gearsets->GetGearset(i);
            if (set != null && set->ClassJob == job && set->ItemLevel > bestLevel)
            {
                best = i;
                bestLevel = set->ItemLevel;
            }
        }

        return best >= 0 && gearsets->EquipGearset(best) == 0;
    }
}
