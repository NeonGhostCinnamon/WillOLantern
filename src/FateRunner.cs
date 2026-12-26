using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace MapSidebar;

/// <summary>
/// Does a FATE: goes there, level syncs, fights its monsters with your combat plugin, talks to whoever starts it, picks
/// up and hands in what it asks for, and stays with anyone being escorted. TextAdvance does the talking and hand-ins.
/// </summary>
public sealed class FateRunner
{
    private const float AttackGap = 3f;
    private const float DismountGap = 8f;
    private const float TalkWithin = 4f;
    // Handed in once this many are carried, without waiting for there to be nothing left to fight.
    private const int HandInAt = 6;
    private readonly Dictionary<ulong, int> tries = new();
    private readonly System.Diagnostics.Stopwatch lastNote = System.Diagnostics.Stopwatch.StartNew();

    private readonly Navigation navigation;
    private readonly IObjectTable objectTable;
    private readonly IFateTable fateTable;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly ITargetManager targetManager;
    private readonly IGameGui gameGui;
    private readonly CombatBridge combat;
    private readonly Configuration config;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IPluginLog log;

    private readonly Stopwatch timer = Stopwatch.StartNew();
    private readonly Stopwatch lastPull = Stopwatch.StartNew();
    private readonly Stopwatch lastTalk = Stopwatch.StartNew();
    private readonly Stopwatch askedToStart = new();
    private readonly HashSet<ulong> fought = new();
    private readonly HashSet<ulong> unreachable = new();
    private readonly HashSet<ushort> done = new();
    private ushort fateId;
    private uint territory;
    private ulong engaged;
    private bool resting;
    private bool controlling;
    private string? finished;

    public FateRunner(Navigation navigation, IObjectTable objectTable, IFateTable fateTable, IClientState clientState,
        ICondition condition, ITargetManager targetManager, IGameGui gameGui, CombatBridge combat, Configuration config,
        IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        this.navigation = navigation;
        this.objectTable = objectTable;
        this.fateTable = fateTable;
        this.clientState = clientState;
        this.condition = condition;
        this.targetManager = targetManager;
        this.gameGui = gameGui;
        this.combat = combat;
        this.config = config;
        this.pluginInterface = pluginInterface;
        this.log = log;
    }

    // The same field names as TextAdvance's own, which is how the two understand each other.
    private sealed class TextAdvanceControl
    {
        public bool? EnableQuestAccept = false;
        public bool? EnableQuestComplete = false;
        public bool? EnableRewardPick = false;
        public bool? EnableRequestHandin = true;
        public bool? EnableTalkSkip = true;
        public bool? EnableRequestFill = true;
        public bool? EnableAutoInteract = false;
    }

    public bool Active { get; private set; }
    public bool Paused { get; private set; }
    public string Name { get; private set; } = string.Empty;
    /// <summary>What it is doing right now.</summary>
    public string Status { get; private set; } = string.Empty;
    public string Problem { get; private set; } = string.Empty;
    /// <summary>How far the current FATE is, 0 to 100.</summary>
    public int Progress { get; private set; }
    public TimeSpan TimeLeft { get; private set; }
    /// <summary>Monsters killed and FATEs finished since it was started.</summary>
    public int Kills { get; private set; }
    public int Finished { get; private set; }

    /// <summary>Set while farming the FATEs a hunt mark needs.</summary>
    public MarkFates.Plan? Plan { get; private set; }
    /// <summary>The plan's FATE completed this many times running.</summary>
    public int InARow { get; private set; }
    /// <summary>How long no FATE in the zone has been seen to fail.</summary>
    public TimeSpan Unfailed => unfailed.Elapsed;
    private readonly Stopwatch unfailed = new();
    private readonly HashSet<ushort> failed = new();
    private bool lost;

    public string? TakeFinished()
    {
        var message = finished;
        finished = null;
        return message;
    }

    /// <summary>Farms what a mark needs, waiting for the FATE when it isn't up.</summary>
    public void Start(MarkFates.Plan plan)
    {
        Start(0, plan.Title);
        Plan = plan;
        InARow = 0;
        failed.Clear();
        unfailed.Restart();
        Status = "Waiting for the FATE";
        log.Information("[Fate] {0}: {1}.", plan.Title, plan.Condition);
    }

    public void Start(ushort id, string name)
    {
        Plan = null;
        Kills = 0;
        Finished = 0;
        done.Clear();
        since = DateTime.UtcNow;
        home = objectTable.LocalPlayer?.Position;
        gemsAtStart = Gems();
        Active = true;
        territory = clientState.TerritoryType;
        Paused = false;
        finished = null;
        Take(id, name);
        TakeTextAdvance();
    }

    private void Take(ushort id, string name)
    {
        fateId = id;
        Name = name;
        lost = false;
        Progress = 0;
        TimeLeft = TimeSpan.Zero;
        Problem = string.Empty;
        Status = "Going there";
        fought.Clear();
        unreachable.Clear();
        tries.Clear();
        engaged = 0;
        askedToStart.Reset();
        navigation.ClearStuck();
        log.Information("[Fate] Doing {0} ({1}).", name, id);
    }

    public void Pause()
    {
        if (!Active)
            return;

        Paused = true;
        engaged = 0;
        navigation.Stop();
        combat.Stop(config.CombatStopCommand);
    }

    public void Resume() => Paused = false;

    public void Stop()
    {
        if (!Active)
            return;

        log.Information("[Fate] Stopped: {0} FATEs finished, {1} kills.", Finished, Kills);
        Active = false;
        Paused = false;
        engaged = 0;
        navigation.Stop();
        combat.Stop(config.CombatStopCommand);
        ReleaseTextAdvance();
    }

    private void End(string message)
    {
        finished = message;
        log.Information("[Fate] {0}", message);
        Stop();
    }

    private void TakeTextAdvance()
    {
        try
        {
            controlling = pluginInterface.GetIpcSubscriber<string, TextAdvanceControl, bool>("TextAdvance.EnableExternalControl")
                .InvokeFunc(pluginInterface.InternalName, new TextAdvanceControl());
            log.Information("[Fate] TextAdvance {0}.", controlling ? "will skip talk and hand items in" : "is in use by another plugin");
        }
        catch (Exception ex)
        {
            controlling = false;
            log.Information("[Fate] TextAdvance isn't running: {0}", ex.Message);
        }
    }

    private void ReleaseTextAdvance()
    {
        if (!controlling)
            return;

        controlling = false;
        try
        {
            pluginInterface.GetIpcSubscriber<string, bool>("TextAdvance.DisableExternalControl").InvokeFunc(pluginInterface.InternalName);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Could not give TextAdvance back.");
        }
    }

    public unsafe void Tick()
    {
        if (!Active || timer.ElapsedMilliseconds < 500)
            return;

        timer.Restart();
        var player = objectTable.LocalPlayer;
        if (player == null || clientState.TerritoryType != territory || condition[ConditionFlag.Unconscious])
        {
            End("FATEs stopped: you were knocked out or left the zone.");
            return;
        }

        foreach (var dead in objectTable.Where(o => o.IsDead && fought.Contains(o.GameObjectId)).ToList())
        {
            fought.Remove(dead.GameObjectId);
            Kills++;
        }

        if (Plan != null)
            WatchPlan();
        else if (Limit(player) is { } reached)
        {
            End(reached);
            return;
        }
        if (!Active || Paused)
            return;

        var fate = fateTable.FirstOrDefault(f => f.FateId == fateId);
        var manager = FateManager.Instance();
        var context = manager == null ? null : manager->GetFateById(fateId);
        if (fate == null || context == null || (int)fate.State >= (int)Dalamud.Game.ClientState.Fates.FateState.Ended)
        {
            lost |= fate?.State == Dalamud.Game.ClientState.Fates.FateState.Failed;
            FateOver(player.Position);
            return;
        }

        Progress = fate.Progress;
        lost |= fate.State == Dalamud.Game.ClientState.Fates.FateState.Failed;
        TimeLeft = TimeSpan.FromSeconds(Math.Max(fate.TimeRemaining, 0));

        if (!OnFightClass(player.ClassJob.RowId))
            return;

        var centre = fate.Position;
        var radius = Math.Max(fate.Radius, 20f);
        var inside = Vector2.Distance(Flat(player.Position), Flat(centre)) <= radius;

        if (fate.State == Dalamud.Game.ClientState.Fates.FateState.Preparing)
        {
            StartByTalking(player.Position, centre, radius, context->MotivationNpc);
            return;
        }

        if (manager->CurrentFate != null && manager->CurrentFate->FateId == fateId && !PlayerState.Instance()->IsLevelSynced
            && player.Level > manager->CurrentFate->MaxLevel)
        {
            manager->LevelSync();
            log.Information("[Fate] Level synced to {0}.", manager->CurrentFate->MaxLevel);
        }

        var health = player.MaxHp == 0 ? 100 : (int)(100L * player.CurrentHp / player.MaxHp);
        if (!resting && config.LowHealth > 0 && health < config.LowHealth)
            resting = true;
        else if (resting && (config.LowHealth == 0 || health >= Math.Min(95, config.LowHealth + 40)))
            resting = false;

        if (navigation.Stuck && engaged != 0)
        {
            unreachable.Add(engaged);
            engaged = 0;
            navigation.ClearStuck();
        }

        var enemies = objectTable.OfType<IBattleNpc>()
            .Where(o => !o.IsDead && o.IsTargetable && !unreachable.Contains(o.GameObjectId) && InThisFate(o) && Hostile(o))
            .ToList();
        var attacker = objectTable.OfType<IBattleNpc>()
            .FirstOrDefault(o => !o.IsDead && o.IsTargetable && o.TargetObjectId == player.GameObjectId && Hostile(o));
        var item = context->TurnInEventItem != 0 ? context->TurnInEventItem : context->EventItem;
        var inventory = InventoryManager.Instance();
        var carried = item == 0 || inventory == null ? 0 : inventory->GetInventoryItemCount(item);
        var pickups = item == 0 ? new List<IGameObject>() : objectTable
            .Where(o => o.ObjectKind == ObjectKind.EventObj && o.IsTargetable && !unreachable.Contains(o.GameObjectId) && InThisFate(o)).ToList();
        // Some FATEs don't mark their items as their own: then anything that can be picked up inside the circle.
        if (item != 0 && pickups.Count == 0)
            pickups = objectTable.Where(o => o.ObjectKind == ObjectKind.EventObj && o.IsTargetable
                && !unreachable.Contains(o.GameObjectId) && Vector2.Distance(Flat(o.Position), Flat(centre)) <= radius).ToList();
        // Say what a collect FATE looks like when there is nothing to pick up.
        if (context->MapIconId == 60503 && pickups.Count == 0 && carried == 0 && inside && lastNote.ElapsedMilliseconds > 15000)
        {
            lastNote.Restart();
            var around = objectTable.Where(o => o.ObjectKind == ObjectKind.EventObj && Vector3.Distance(o.Position, centre) < radius + 15f)
                .Select(o => $"{o.Name.TextValue} id {o.EntityId} fate {((NativeObject*)o.Address)->FateId} targetable {o.IsTargetable}");
            log.Information("[Fate] Nothing to pick up in {0} (item {1}). Objects: {2}", Name, item, string.Join("; ", around));
        }

        // Whatever is hitting you comes first.
        if (attacker != null && condition[ConditionFlag.InCombat])
        {
            Status = "Fighting";
            Engage(attacker, player.Position, player.HitboxRadius);
            return;
        }

        if (carried > 0 && (carried >= HandInAt || Progress >= 90 || (enemies.Count == 0 && pickups.Count == 0)))
        {
            Status = $"Handing in {carried}";
            if (!controlling)
                Problem = "Turn on TextAdvance so items can be handed in.";
            if (FateNpc(centre, radius) is { } npc)
                TalkTo(npc, player.Position);
            else
                Head(centre, player.Position, 3f);
            return;
        }

        // Items come before picking new fights; anything already hitting you was dealt with above.
        if (inside && pickups.OrderBy(o => Vector3.Distance(o.Position, player.Position)).FirstOrDefault() is { } pickup)
        {
            Status = "Picking up";
            // Something that is still there after several goes is not a thing to pick up.
            if (TalkTo(pickup, player.Position))
            {
                tries[pickup.GameObjectId] = tries.GetValueOrDefault(pickup.GameObjectId) + 1;
                if (tries[pickup.GameObjectId] >= 4)
                    unreachable.Add(pickup.GameObjectId);
            }

            return;
        }

        var next = resting ? null : enemies.OrderBy(o => Vector3.Distance(o.Position, player.Position)).FirstOrDefault();
        if (next != null && inside)
        {
            Status = "Fighting";
            Engage(next, player.Position, player.HitboxRadius);
            return;
        }

        // Nothing to hit: stay with whoever is being escorted or guarded, or wait in the middle.
        engaged = 0;
        var guarded = objectTable.FirstOrDefault(o => o.ObjectKind is ObjectKind.BattleNpc or ObjectKind.EventNpc && !o.IsDead
            && InThisFate(o) && !(o is IBattleNpc battle && Hostile(battle)));
        Status = resting ? "Resting" : !inside ? "Going there" : guarded != null ? $"Staying with {guarded.Name.TextValue}" : "Waiting";
        if (!inside)
            Head(centre, player.Position, radius * 0.5f);
        else if (guarded != null)
            Head(guarded.Position, player.Position, 6f);
    }

    // A FATE that waits for someone to be spoken to.
    private unsafe void StartByTalking(Vector3 here, Vector3 centre, float radius, uint starter)
    {
        Status = "Talking to start it";
        if (!controlling)
            Problem = "Turn on TextAdvance so the talking can be skipped.";

        // The "start this FATE?" box, only just after we spoke to someone.
        var addon = (AtkUnitBase*)gameGui.GetAddonByName("SelectYesno").Address;
        if (askedToStart.IsRunning && askedToStart.ElapsedMilliseconds < 8000 && addon != null && addon->IsVisible)
        {
            addon->FireCallbackInt(0);
            askedToStart.Reset();
            log.Information("[Fate] Said yes to starting {0}.", Name);
            return;
        }

        // The game names who starts it; failing that, whoever belongs to it.
        var named = starter == 0 ? null : objectTable.FirstOrDefault(o => o.IsTargetable
            && (o.EntityId == starter || ((NativeObject*)o.Address)->LayoutId == starter));
        if ((named ?? FateNpc(centre, radius)) is { } npc)
        {
            if (TalkTo(npc, here))
            {
                askedToStart.Restart();
                log.Information("[Fate] Spoke to {0} to start {1}.", npc.Name.TextValue, Name);
            }
        }
        else
        {
            Head(centre, here, 4f);
            if (Vector3.Distance(here, centre) <= 8f && lastTalk.ElapsedMilliseconds > 10000)
            {
                // Say what is standing around, so the one to talk to can be told apart.
                lastTalk.Restart();
                var around = objectTable.Where(o => o.ObjectKind is ObjectKind.EventNpc or ObjectKind.BattleNpc or ObjectKind.EventObj
                        && Vector3.Distance(o.Position, centre) < radius + 15f)
                    .Select(o => $"{o.ObjectKind} {o.Name.TextValue} id {o.EntityId} layout {((NativeObject*)o.Address)->LayoutId} fate {((NativeObject*)o.Address)->FateId} targetable {o.IsTargetable}");
                log.Information("[Fate] Nobody found to start {0} (starter {1}). Nearby: {2}", Name, starter, string.Join("; ", around));
            }
        }
    }

    // Walks up to something and interacts with it. True on the tick it interacts.
    private unsafe bool TalkTo(IGameObject target, Vector3 here)
    {
        if (Vector3.Distance(here, target.Position) > TalkWithin)
        {
            Head(target.Position, here, TalkWithin);
            return false;
        }

        if (condition[ConditionFlag.Mounted])
        {
            Dismount(target.Position);
            return false;
        }

        if (lastTalk.ElapsedMilliseconds < 3000 || condition[ConditionFlag.OccupiedInQuestEvent] || condition[ConditionFlag.Casting])
            return false;

        lastTalk.Restart();
        navigation.Stop();
        targetManager.Target = target;
        TargetSystem.Instance()->InteractWithObject((NativeObject*)target.Address, true);
        return true;
    }

    private void Head(Vector3 to, Vector3 here, float within)
    {
        if (Vector3.Distance(here, to) <= within)
            return;

        if (!navigation.Busy || Vector3.Distance(navigation.Destination ?? here, to) > within)
            navigation.MoveNear(to);
    }

    private unsafe void Dismount(Vector3 toward)
    {
        var actions = ActionManager.Instance();
        if (condition[ConditionFlag.InFlight])
            navigation.Land(toward);
        if (actions != null)
            actions->UseAction(ActionType.GeneralAction, 23);
    }

    private unsafe void Engage(IBattleNpc monster, Vector3 here, float playerRadius)
    {
        fought.Add(monster.GameObjectId);
        targetManager.Target = monster;
        var gap = Vector3.Distance(here, monster.Position) - playerRadius - monster.HitboxRadius;
        var mounted = condition[ConditionFlag.Mounted];
        if (gap > (mounted ? DismountGap : AttackGap))
        {
            if (engaged != monster.GameObjectId || !navigation.Busy)
            {
                engaged = monster.GameObjectId;
                navigation.MoveNear(monster.Position);
            }

            return;
        }

        if (mounted)
        {
            Dismount(monster.Position);
            return;
        }

        navigation.Stop();
        if (config.Combat != CombatPlugin.None)
            Problem = combat.Start(config.Combat, monster.NameId, config.CombatStartCommand) ?? string.Empty;

        var actions = ActionManager.Instance();
        if (actions != null && !condition[ConditionFlag.InCombat] && lastPull.ElapsedMilliseconds > 2000
            && actions->GetActionStatus(ActionType.Action, 7, monster.GameObjectId) == 0)
        {
            lastPull.Restart();
            actions->UseAction(ActionType.Action, 7, monster.GameObjectId);
        }
    }

    // False while changing to the class picked for fighting.
    private unsafe bool OnFightClass(uint current)
    {
        if (config.FarmJob == 0 || current == config.FarmJob || condition[ConditionFlag.InCombat])
            return true;

        if (condition[ConditionFlag.Mounted])
        {
            if (objectTable.LocalPlayer is { } rider)
                Dismount(rider.Position);
            return false;
        }

        navigation.Stop();
        if (Gather.Equip(config.FarmJob))
            return false;

        End("FATEs stopped: save a gearset for the class picked in Settings.");
        return false;
    }

    // Finished, failed or gone: on to the next one, if asked.
    private void FateOver(Vector3 here)
    {
        if (fateId != 0)
        {
            // It can vanish between two looks just short of full.
            var won = !lost && Progress >= 90;
            done.Add(fateId);
            if (won)
                Finished++;
            if (won && Plan != null && Plan.Finale.Contains(fateId))
            {
                End($"{Name} done.");
                return;
            }
            log.Information("[Fate] {0} is over at {1}% ({2}).", Name, Progress, won ? "completed" : "not completed");
            fateId = 0;
            Progress = 0;
            TimeLeft = TimeSpan.Zero;
            if (Plan is { InARow: > 0 } wanted)
            {
                InARow = won ? InARow + 1 : 0;
                if (InARow >= wanted.InARow)
                {
                    End($"{wanted.Title} done: {wanted.Condition}.");
                    return;
                }
            }
        }

        engaged = 0;
        if (combat.Running)
            combat.Stop(config.CombatStopCommand);
        if (Plan == null && !config.ChainFates)
        {
            End($"FATE over: {Name}.");
            return;
        }

        var level = objectTable.LocalPlayer?.Level ?? 0;
        var next = fateTable
            // A mark's FATE comes round again, so having done it doesn't rule it out.
            .Where(f => (Plan == null ? !done.Contains(f.FateId) && f.Level <= level + 2
                    : Plan.Fates.Count == 0 || Plan.Fates.Contains(f.FateId))
                // What you've told it to leave alone.
                && (Plan != null || (!config.SkipFateKinds.Contains(f.MapIconId) && !config.SkipFateNames.Contains(f.Name.TextValue)))
                && (f.State == Dalamud.Game.ClientState.Fates.FateState.Preparing
                    || (f.State == Dalamud.Game.ClientState.Fates.FateState.Running && f.Progress < 100 && f.TimeRemaining > 90)))
            // The FATE the others lead to comes first once it is up.
            .OrderBy(f => Plan != null && Plan.Finale.Contains(f.FateId) ? 0 : 1)
            .ThenBy(f => config.PreferBonusFates && f.HasBonus ? 0 : 1)
            .ThenBy(f => Vector3.Distance(f.Position, here))
            .FirstOrDefault();
        if (next == null)
        {
            if (Status != "Waiting for the next FATE")
                navigation.Stop();
            Status = "Waiting for the next FATE";
            if (Plan != null)
                Name = Plan.Title;
            if (Plan?.WaitAt is { } spot)
                Head(spot, here, 30f);
            else if (Plan == null && config.ReturnWhenWaiting && home is { } back)
                Head(back, here, 15f);
            return;
        }

        // Say why anything closer was passed over.
        var reach = Vector3.Distance(next.Position, here);
        foreach (var f in fateTable.Where(f => f.FateId != next.FateId && Vector3.Distance(f.Position, here) < reach))
        {
            var why = Plan != null && Plan.Fates.Count > 0 && !Plan.Fates.Contains(f.FateId) ? "not one this is after"
                : done.Contains(f.FateId) ? "already done"
                : Plan == null && f.Level > level + 2 ? $"level {f.Level}, too high for {level}"
                : f.Progress >= 100 ? "finished"
                : $"{f.State}, {f.TimeRemaining}s left";
            log.Information("[Fate] Passed over the closer {0} ({1}): {2}.", f.Name.TextValue, f.FateId, why);
        }

        Take(next.FateId, next.Name.TextValue);
    }

    private DateTime since;
    private Vector3? home;
    private int gemsAtStart;

    // 26807 is the Bicolor Gemstone.
    private static unsafe int Gems()
    {
        var inventory = InventoryManager.Instance();
        return inventory == null ? 0 : inventory->GetInventoryItemCount(26807);
    }

    /// <summary>Gemstones picked up since it was started.</summary>
    public int GemsGained => Math.Max(Gems() - gemsAtStart, 0);

    public int GemsHeld => Gems();

    // The reason to stop, once one of your limits is reached.
    private string? Limit(Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter player)
    {
        if (config.StopAtLevel > 0 && player.Level >= config.StopAtLevel)
            return $"FATEs stopped: you reached level {player.Level}.";
        if (config.StopAfterFates > 0 && Finished >= config.StopAfterFates)
            return $"FATEs stopped: {Finished} done.";
        if (config.StopAfterMinutes > 0 && (DateTime.UtcNow - since).TotalMinutes >= config.StopAfterMinutes)
            return $"FATEs stopped: {config.StopAfterMinutes} minutes are up.";
        if (config.StopAtGems > 0 && Gems() >= config.StopAtGems)
            return $"FATEs stopped: you have {Gems()} Bicolor Gemstones.";
        return null;
    }

    /// <summary>Starts on whichever running FATE is closest. False when there is none to start.</summary>
    public bool StartNearest()
    {
        if (objectTable.LocalPlayer is not { } player)
            return false;

        var near = fateTable.Where(f => f.Progress < 100 && f.Level <= player.Level + 2 && !config.SkipFateKinds.Contains(f.MapIconId)
                && !config.SkipFateNames.Contains(f.Name.TextValue)
                && f.State is Dalamud.Game.ClientState.Fates.FateState.Running or Dalamud.Game.ClientState.Fates.FateState.Preparing)
            .OrderBy(f => Vector3.Distance(f.Position, player.Position)).FirstOrDefault();
        if (near == null)
            return false;

        Start(near.FateId, near.Name.TextValue);
        return true;
    }

    // Any failure in the zone restarts the hour; reaching it finishes the plan.
    private void WatchPlan()
    {
        foreach (var f in fateTable)
        {
            if (f.State == Dalamud.Game.ClientState.Fates.FateState.Failed)
            {
                if (failed.Add(f.FateId))
                {
                    unfailed.Restart();
                    log.Information("[Fate] {0} failed; the count starts again.", f.Name.TextValue);
                }
            }
            else
            {
                failed.Remove(f.FateId);
            }
        }

        if (Plan is { NoneFailedFor.Ticks: > 0 } plan && unfailed.Elapsed >= plan.NoneFailedFor)
            End($"{plan.Title} done: {plan.Condition}.");
    }

    private unsafe bool InThisFate(IGameObject o) => ((NativeObject*)o.Address)->FateId == fateId;

    private static unsafe bool Hostile(IGameObject o) => ActionManager.CanUseActionOnTarget(7, (NativeObject*)o.Address);

    private IGameObject? FateNpc(Vector3 centre, float radius) =>
        objectTable.Where(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable && InThisFate(o))
            .OrderBy(o => Vector3.Distance(o.Position, centre)).FirstOrDefault()
        ?? objectTable.Where(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable
                && Vector2.Distance(Flat(o.Position), Flat(centre)) <= radius)
            .OrderBy(o => Vector3.Distance(o.Position, centre)).FirstOrDefault();

    private static Vector2 Flat(Vector3 at) => new(at.X, at.Z);
}
