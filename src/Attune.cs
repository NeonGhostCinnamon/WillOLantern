using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace MapSidebar;

/// <summary>
/// Goes round the zone's field aether currents you haven't attuned to, nearest first, and attunes to each.
/// Quest currents come from their quest, so they aren't visited.
/// </summary>
public sealed class Attune
{
    private const float Reach = 3.5f;

    private readonly Navigation navigation;
    private readonly IObjectTable objectTable;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly IPluginLog log;
    private readonly Stopwatch timer = Stopwatch.StartNew();
    private readonly List<MapEntity> left = new();
    private MapEntity? current;
    private uint territory;
    private int moves, tries, total, done;
    private string? finished;

    public Attune(Navigation navigation, IObjectTable objectTable, IClientState clientState, ICondition condition, IPluginLog log)
    {
        this.navigation = navigation;
        this.objectTable = objectTable;
        this.clientState = clientState;
        this.condition = condition;
        this.log = log;
    }

    public bool Active { get; private set; }
    public bool Paused { get; private set; }
    public string Status => $"{(Paused ? "Paused" : "Attuning")}  {done}/{total}";

    public static unsafe bool Has(MapEntity thing)
    {
        if (thing.Crystal)
        {
            var ui = UIState.Instance();
            return ui != null && ui->IsAetheryteUnlocked(thing.DataId);
        }

        var player = PlayerState.Instance();
        return player != null && player->IsAetherCurrentUnlocked(thing.DataId);
    }

    /// <summary>The ones that can be walked to and are still missing.</summary>
    public static List<MapEntity> Available(IEnumerable<MapEntity> currents) =>
        currents.Where(e => !e.Name.StartsWith("Quest", StringComparison.Ordinal) && !Has(e)).ToList();

    public string? TakeFinished()
    {
        var message = finished;
        finished = null;
        return message;
    }

    public void Start(IEnumerable<MapEntity> currents)
    {
        left.Clear();
        left.AddRange(Available(currents));
        if (left.Count == 0)
            return;

        total = left.Count;
        done = 0;
        current = null;
        finished = null;
        territory = clientState.TerritoryType;
        Active = true;
        Paused = false;
        navigation.ClearStuck();
        log.Information("[Attune] Going to {0} crystals and currents.", total);
    }

    public void Stop()
    {
        if (!Active)
            return;

        Active = false;
        Paused = false;
        navigation.Stop();
        log.Information("[Attune] Stopped with {0} of {1} done.", done, total);
    }

    public void Pause()
    {
        Paused = true;
        navigation.Stop();
    }

    public void Resume()
    {
        Paused = false;
        moves = tries = 0;
    }

    private void Finish()
    {
        finished = done == total ? $"Attuned to all {done}." : $"Attuned to {done} of {total}; the rest couldn't be reached.";
        log.Information("[Attune] {0}", finished);
        Active = false;
        navigation.Stop();
    }

    private void GiveUp(string why)
    {
        log.Information("[Attune] Skipping {0}: {1}.", current!.Name, why);
        left.Remove(current);
        current = null;
        navigation.Stop();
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

        if (current != null && Has(current))
        {
            log.Information("[Attune] Attuned to {0}.", current.Name);
            done++;
            left.Remove(current);
            current = null;
        }

        if (condition[ConditionFlag.InCombat])
        {
            navigation.Stop();
            return;
        }

        // Busy attuning, mounting and so on.
        if (condition[ConditionFlag.Casting] || condition[ConditionFlag.Mounting] || condition[ConditionFlag.Mounting71]
            || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.OccupiedInQuestEvent]
            || condition[ConditionFlag.OccupiedInEvent])
            return;

        if (current == null)
        {
            if (left.Count == 0)
            {
                Finish();
                return;
            }

            current = left.MinBy(e => Vector3.DistanceSquared(e.World, player.Position))!;
            moves = tries = 0;
            navigation.Stop();
            navigation.ClearStuck();
        }

        if (navigation.Stuck)
        {
            navigation.ClearStuck();
            GiveUp("couldn't get there");
            return;
        }

        var spot = current.World;
        var kind = current.Crystal ? ObjectKind.Aetheryte : ObjectKind.EventObj;
        var thing = objectTable.FirstOrDefault(o => o.ObjectKind == kind && o.IsTargetable
            && Vector3.Distance(o.Position, spot) < (current.Crystal ? 10f : 4f));
        var target = thing?.Position ?? spot;
        var distance = Vector3.Distance(player.Position, target);
        var actions = ActionManager.Instance();
        var mounted = condition[ConditionFlag.Mounted];

        if (distance > (current.Great ? 7f : Reach))
        {
            if (navigation.Busy)
                return;

            if (++moves > 6)
                GiveUp("no way there was found");
            else if (distance > 15f)
                navigation.MoveNear(target);
            else
                navigation.MoveExact(target);
            return;
        }

        navigation.Stop();
        if (mounted)
        {
            if (condition[ConditionFlag.InFlight])
                navigation.Land(target);
            if (actions != null)
                actions->UseAction(ActionType.GeneralAction, 23);
            return;
        }

        if (++tries > 12)
        {
            GiveUp(thing == null ? "nothing to attune to there" : "attuning didn't take");
            return;
        }

        var targets = TargetSystem.Instance();
        if (thing != null && targets != null)
            targets->InteractWithObject((NativeObject*)thing.Address, true);
    }
}
