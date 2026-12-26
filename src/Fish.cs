using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace MapSidebar;

/// <summary>
/// Goes to one fishing spot, puts on the bait a ticked fish takes, then casts and hooks until you have enough of each.
/// Which fish bites is up to the game. Without the bait it says so and doesn't fish.
/// </summary>
public sealed class Fish
{
    private const uint Fisher = 18, CastAction = 289, HookAction = 296, QuitAction = 299;

    private readonly Navigation navigation;
    private readonly IObjectTable objectTable;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly IPluginLog log;
    private readonly Stopwatch timer = Stopwatch.StartNew();
    private readonly Stopwatch lastAction = Stopwatch.StartNew();
    private MapEntity? spot;
    private uint territory;
    private List<(uint Item, int Had, int Amount)> targets = new();
    private int refused;
    private bool closing;
    private string? finished;

    public Fish(Navigation navigation, IObjectTable objectTable, IClientState clientState, ICondition condition, IPluginLog log)
    {
        this.navigation = navigation;
        this.objectTable = objectTable;
        this.clientState = clientState;
        this.condition = condition;
        this.log = log;
    }

    /// <summary>An item's name, for messages.</summary>
    public System.Func<uint, string> NameOf { get; set; } = id => $"item {id}";

    /// <summary>Says something in chat, as the map may be closed by then.</summary>
    public System.Action<string> Say { get; set; } = _ => { };

    public bool Active => spot != null;
    public bool Paused { get; private set; }
    public int Amount => targets.Where(t => !Done(t)).Select(t => t.Amount).FirstOrDefault();

    private bool Done((uint Item, int Had, int Amount) target) => SessionStats.Carried(target.Item) - target.Had >= target.Amount;

    /// <summary>Changes how many of a ticked item to get while running.</summary>
    public void SetAmount(uint item, int amount)
    {
        var at = targets.FindIndex(t => t.Item == item);
        if (at < 0 || targets[at].Amount == amount)
            return;

        targets[at] = (item, targets[at].Had, amount);
        log.Information("[Fish] Item {0}: now {1}.", item, amount);
    }

    /// <summary>The first ticked fish still short of the amount, or 0.</summary>
    public uint Wanted => targets.FirstOrDefault(t => !Done(t)).Item;

    public int Got => targets.Where(t => !Done(t)).Select(t => SessionStats.Carried(t.Item) - t.Had).FirstOrDefault();
    public string Problem { get; private set; } = string.Empty;

    public string? TakeFinished()
    {
        var message = finished;
        finished = null;
        return message;
    }

    public void Start(MapEntity where, IReadOnlyList<uint> items, System.Func<uint, int> amountOf)
    {
        spot = where;
        targets = items.Select(i => (i, SessionStats.Carried(i), amountOf(i))).ToList();
        refused = 0;
        closing = false;
        Paused = false;
        Problem = string.Empty;
        finished = null;
        territory = clientState.TerritoryType;
        log.Information("[Fish] Started at {0} for (item x amount) {1}.", where.Name,
            string.Join(", ", targets.Select(t => $"{t.Item} x{t.Amount}")));
        // Without the bait there is no point in going.
        if (targets.Count > 0 && Bait() == null)
            Refuse(Missing());
    }

    // The bait for the first fish still wanted that can be fished for; 0 when none is known, null when none can be.
    private uint? Bait()
    {
        var left = targets.Where(t => !Done(t)).ToList();
        foreach (var target in left)
        {
            var tip = FishTips.Of(target.Item);
            if (tip == null || (tip.Mooch == 0 && tip.Bait == 0))
                return 0;

            if (tip.Mooch == 0 && SessionStats.Carried(tip.Bait) > 0)
                return tip.Bait;
        }

        return left.Count == 0 ? 0 : null;
    }

    private string Missing() => string.Join(" ", targets.Where(t => !Done(t)).Select(t =>
        FishTips.Of(t.Item) is { Mooch: > 0 } mooched
            ? $"{NameOf(t.Item)} is caught by mooching {NameOf(mooched.Mooch)}, which Lantern can't do."
            : $"You don't have {NameOf(FishTips.Of(t.Item)!.Bait)}, the bait for {NameOf(t.Item)}."));

    private void Refuse(string message)
    {
        Say(message);
        Finish(message);
    }

    private static unsafe uint CurrentBait()
    {
        var state = PlayerState.Instance();
        return state == null ? 0 : state->FishingBait;
    }

    public void Stop()
    {
        if (spot == null)
            return;

        spot = null;
        Paused = false;
        navigation.Stop();
        Use(QuitAction);
        log.Information("[Fish] Stopped.");
    }

    public void Pause()
    {
        Paused = true;
        navigation.Stop();
        Use(QuitAction);
    }

    public void Resume()
    {
        Paused = false;
        refused = 0;
    }

    private void Finish(string message)
    {
        finished = message;
        log.Information("[Fish] {0}", message);
        Stop();
    }

    private static unsafe bool Use(uint action, ActionType type = ActionType.Action)
    {
        var actions = ActionManager.Instance();
        return actions != null && actions->GetActionStatus(type, action) == 0 && actions->UseAction(type, action);
    }

    public unsafe void Tick()
    {
        if (spot == null || Paused || timer.ElapsedMilliseconds < 250)
            return;

        timer.Restart();
        var player = objectTable.LocalPlayer;
        if (player == null || clientState.TerritoryType != territory || condition[ConditionFlag.Unconscious])
        {
            Stop();
            return;
        }

        var events = EventFramework.Instance();
        var handler = events == null ? null : events->EventHandlerModule.FishingEventHandler;
        var state = handler == null ? FishingState.None : handler->State;

        closing |= targets.All(Done);
        if (state == FishingState.Bite)
        {
            Use(HookAction);
            return;
        }

        // Wait out the cast, the reel-in and so on.
        if (state is not (FishingState.None or FishingState.PoleReady))
            return;

        if (closing)
        {
            Finish("Caught everything you ticked.");
            return;
        }

        if (SessionStats.BagsFull())
        {
            Finish("Fishing stopped: your bags are full.");
            return;
        }

        if (condition[ConditionFlag.InCombat] || condition[ConditionFlag.Casting] || condition[ConditionFlag.Mounting]
            || condition[ConditionFlag.Mounting71] || lastAction.ElapsedMilliseconds < 1500)
            return;

        var away = Vector2.Distance(new Vector2(player.Position.X, player.Position.Z), new Vector2(spot.World.X, spot.World.Z));
        if (state == FishingState.None && away > 1.5f)
        {
            if (!navigation.Busy)
            {
                lastAction.Restart();
                // Ride most of the way, then walk onto the exact spot.
                if (away > 15f)
                    navigation.MoveNear(spot.World);
                else
                    navigation.MoveExact(spot.World);
            }

            return;
        }

        if (navigation.Busy)
            return;

        lastAction.Restart();
        if (condition[ConditionFlag.Mounted])
        {
            Use(23, ActionType.GeneralAction);
            return;
        }

        if (player.ClassJob.RowId != Fisher)
        {
            if (!Gather.Equip(Fisher))
                Finish("No Fisher gearset.");
            return;
        }

        var bait = Bait();
        if (bait == null)
        {
            Refuse(Missing());
            return;
        }

        if (bait > 0 && CurrentBait() != bait)
        {
            if (++refused >= 6)
            {
                Refuse($"Couldn't put {NameOf(bait.Value)} on, so nothing was cast.");
                return;
            }

            // The game's own "change bait" command, as WahTools sends it. The cast waits for it to show.
            GameMain.ExecuteCommand(701, 4, (int)bait.Value, 0, 0);
            Problem = $"Putting on {NameOf(bait.Value)}...";
            log.Information("[Fish] {0}", Problem);
            return;
        }

        if (FishingSpots.Heading(spot.DataId) is { } heading)
            ((NativeObject*)player.Address)->SetRotation(heading);

        if (Use(CastAction))
        {
            refused = 0;
            Problem = string.Empty;
        }
        else if (++refused >= 6)
        {
            Finish("Can't cast here. Check your bait and level.");
        }
        else
        {
            Problem = "Waiting to cast...";
        }
    }
}
