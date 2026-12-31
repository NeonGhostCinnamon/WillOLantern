using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace MapSidebar;

/// <summary>Walks or flies to a map entry through MappingTheRealm or vnavmesh.</summary>
public sealed class Navigation
{
    private readonly Mover mover;
    private readonly IObjectTable objectTable;
    private readonly ICondition condition;
    private readonly IPluginLog log;

    private readonly IClientState clientState;
    private readonly IDataManager data;
    // Set while jumping into the air; the route is asked for once airborne.
    private System.Diagnostics.Stopwatch? takingOff;
    // Set while the mount is being summoned for a "Move to".
    private System.Diagnostics.Stopwatch? mountingUp;
    private bool retriedMount;
    // Where the ground route used for dismounting goes.
    private Vector3? landing;
    private readonly System.Diagnostics.Stopwatch sinceTravelCheck = System.Diagnostics.Stopwatch.StartNew();
    private readonly System.Diagnostics.Stopwatch sinceTakeoff = System.Diagnostics.Stopwatch.StartNew();
    private readonly Configuration config;
    private readonly System.Diagnostics.Stopwatch sinceJump = System.Diagnostics.Stopwatch.StartNew();

    public Navigation(IDalamudPluginInterface pluginInterface, IObjectTable objectTable, ICondition condition,
        IClientState clientState, IDataManager data, Configuration config, IPluginLog log)
    {
        this.config = config;
        this.clientState = clientState;
        this.data = data;
        mover = new Mover(pluginInterface, log, () => config.WalkWithRealm);
        this.objectTable = objectTable;
        this.condition = condition;
        this.log = log;
    }

    private readonly System.Diagnostics.Stopwatch still = System.Diagnostics.Stopwatch.StartNew();
    private Vector3 lastSpot;
    private int unstickTries;
    // Set while rising above something flown into.
    private System.Diagnostics.Stopwatch? climbing;
    private float climbTo;

    /// <summary>Where the current route is going, with the ground height actually used.</summary>
    public Vector3? Destination
    {
        get => destination;
        private set
        {
            destination = value;
            ended = false;
            idle.Reset();
        }
    }

    private Vector3? destination;
    // Set once the route has run out: you're there, and there is nothing left to carry on with.
    private bool ended;
    private readonly System.Diagnostics.Stopwatch idle = new();

    /// <summary>True while there is still a trip to finish; a finished one is never walked again.</summary>
    public bool Travelling => Destination != null && !ended;

    /// <summary>The route was given up because you stopped getting anywhere.</summary>
    public bool Stuck { get; private set; }

    private bool held;

    /// <summary>Stands still but remembers where it was going, while you're in control.</summary>
    public void Hold()
    {
        held = true;
        takingOff = null;
        mountingUp = null;
        climbing = null;
        landing = null;
        try { mover.Stop(); }
        catch (Exception ex) { log.Warning(ex, "Holding the route failed."); }
    }

    public void Release()
    {
        held = false;
        if (Travelling && Destination is { } to)
            MoveNear(to);
    }

    public void ClearStuck() => Stuck = false;

    private bool Go(Vector3 destination)
    {
        if (Destination is not { } old || Vector3.Distance(old, destination) > 2f)
            unstickTries = 0;

        Destination = destination;
        Stuck = false;
        landing = null;
        if (held)
            return true;

        log.Information("Route to {0}: mounted={1} flying={2} flightUnlocked={3}.", destination,
            condition[ConditionFlag.Mounted], condition[ConditionFlag.InFlight], CanFly());

        // Take off first: asked from the ground, vnavmesh starts along the floor and the mount just rides.
        if (condition[ConditionFlag.Mounted] && !condition[ConditionFlag.InFlight] && CanFly())
        {
            // Keep riding while jumping; the flying route replaces the ground one once airborne.
            takingOff = System.Diagnostics.Stopwatch.StartNew();
            sinceTakeoff.Restart();
            Jump();
            return true;
        }

        takingOff = null;
        return mover.Move(destination, ShouldFly(), 3f);
    }

    /// <summary>
    /// For dismounting in the air without halting: swaps the flying route for one along the ground, so the steering
    /// doesn't pull you back up while you come down.
    /// </summary>
    public void Land(Vector3 destination)
    {
        if (held || (landing is { } already && Vector3.Distance(already, destination) <= 3f))
            return;

        try
        {
            takingOff = null;
            mountingUp = null;
            climbing = null;
            if (!mover.Move(destination, false, 3f))
                return;

            landing = Destination = destination;
            log.Information("[Move] Dismounting on the way to {0}.", destination);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Landing route failed.");
        }
    }

    // Mounted where flying is unlocked means a flying route, even from the ground: vnavmesh then takes off itself.
    private bool ShouldFly() => condition[ConditionFlag.InFlight] || (condition[ConditionFlag.Mounted] && CanFly());

    // Starts Mount Roulette if the trip is long enough for it. True when the route has to wait for the mount.
    private unsafe bool SummonMount(Vector3 destination)
    {
        var player = objectTable.LocalPlayer;
        if (held || !config.UseMount || player == null || condition[ConditionFlag.Mounted] || condition[ConditionFlag.InCombat]
            || Vector3.Distance(player.Position, destination) <= config.MountDistance)
            return false;

        var actions = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
        // General action 9 is Mount Roulette. It is refused where mounting isn't allowed.
        if (actions == null || actions->GetActionStatus(FFXIVClientStructs.FFXIV.Client.Game.ActionType.GeneralAction, 9) != 0)
            return false;

        // Set off on foot straight away and summon the mount on the move.
        if (!mover.Pathfinding() && !mover.Running())
            mover.Move(destination, false, 3f);
        Destination = destination;
        Stuck = false;
        unstickTries = 0;
        retriedMount = false;
        takingOff = null;
        mountingUp = System.Diagnostics.Stopwatch.StartNew();
        actions->UseAction(FFXIVClientStructs.FFXIV.Client.Game.ActionType.GeneralAction, 9);
        return true;
    }

    // Flying is unlocked here once every aether current of the zone is attuned.
    private unsafe bool CanFly()
    {
        var set = data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()
            .GetRowOrDefault(clientState.TerritoryType)?.AetherCurrentCompFlgSet.RowId ?? 0;
        var state = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        return set != 0 && state != null && state->IsAetherCurrentZoneComplete(set);
    }

    private unsafe void Jump()
    {
        sinceJump.Restart();
        var actions = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
        // General action 2 is Jump.
        if (actions != null)
            actions->UseAction(FFXIVClientStructs.FFXIV.Client.Game.ActionType.GeneralAction, 2);
    }

    /// <summary>
    /// While following a route: if you have barely moved for 3 seconds (against a wall, a ledge), jump and plan the
    /// route again from where you are. After three tries, give up.
    /// </summary>
    public unsafe void Tick()
    {
        var player = objectTable.LocalPlayer;
        if (Destination is not { } destination || player == null || held)
            return;

        try
        {
            if (climbing != null)
            {
                // High enough, or as high as it will go: carry on to where we were headed.
                if (player.Position.Y >= climbTo - 3f || climbing.ElapsedMilliseconds > 4000)
                {
                    climbing = null;
                    mover.Move(destination, ShouldFly(), 3f);
                }

                still.Restart();
                return;
            }

            if (mountingUp != null)
            {
                // Mounted, or the summon didn't happen: set off either way.
                var casting = condition[ConditionFlag.Casting] || condition[ConditionFlag.Mounting] || condition[ConditionFlag.Mounting71];
                if (condition[ConditionFlag.Mounted])
                {
                    mountingUp = null;
                    Go(destination);
                }
                else if (!casting && mountingUp.ElapsedMilliseconds > 2500)
                {
                    // The summon didn't take: try once more on the move, then carry on without it.
                    var summon = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
                    if (!retriedMount && summon != null)
                    {
                        retriedMount = true;
                        log.Information("[Move] Mount summon didn't take; trying again.");
                        mountingUp.Restart();
                        summon->UseAction(FFXIVClientStructs.FFXIV.Client.Game.ActionType.GeneralAction, 9);
                    }
                    else
                    {
                        mountingUp = null;
                        Go(destination);
                    }
                }

                still.Restart();
                return;
            }

            if (takingOff != null)
            {
                // Airborne, or it isn't going to happen: ask for the route either way.
                if (condition[ConditionFlag.InFlight] || takingOff.ElapsedMilliseconds > 2000)
                {
                    takingOff = null;
                    mover.Move(destination, ShouldFly(), 3f);
                }
                else if (sinceJump.ElapsedMilliseconds > 700)
                {
                    Jump();
                }

                still.Restart();
                return;
            }

            // Nothing being worked out or walked for a second: the trip is over.
            if (mover.Running() || mover.Pathfinding())
                idle.Reset();
            else if (!idle.IsRunning)
                idle.Start();
            else if (idle.ElapsedMilliseconds > 1000)
                ended = true;

            if (sinceTravelCheck.ElapsedMilliseconds > 2000 && mover.Running() && !condition[ConditionFlag.InCombat]
                && Vector3.Distance(player.Position, destination) > Math.Max(config.MountDistance, 15))
            {
                sinceTravelCheck.Restart();
                // Couldn't mount when the route started (just out of a fight, mid-animation): try again.
                if (SummonMount(destination))
                    return;

                // Riding along the ground where you could fly.
                if (condition[ConditionFlag.Mounted] && !condition[ConditionFlag.InFlight] && CanFly()
                    && sinceTakeoff.ElapsedMilliseconds > 6000)
                {
                    Go(destination);
                    return;
                }
            }

            if (!mover.Running() || Vector3.Distance(player.Position, lastSpot) > 1.5f)
            {
                lastSpot = player.Position;
                still.Restart();
                return;
            }

            if (still.ElapsedMilliseconds < 3000)
                return;

            still.Restart();
            mover.Stop();
            if (++unstickTries > 3)
            {
                log.Information("Stuck on the way to {0}; giving up.", destination);
                Destination = null;
                Stuck = true;
                return;
            }

            // General action 2 is Jump.
            var actions = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
            if (actions != null && !condition[ConditionFlag.InFlight])
                actions->UseAction(FFXIVClientStructs.FFXIV.Client.Game.ActionType.GeneralAction, 2);

            if (condition[ConditionFlag.InFlight])
            {
                // Higher each time it happens on the same trip.
                climbTo = player.Position.Y + (25f * unstickTries);
                climbing = System.Diagnostics.Stopwatch.StartNew();
                log.Information("[Move] Flew into something; climbing {0} yalms to get over it.", 25 * unstickTries);
                mover.Move(player.Position with { Y = climbTo }, true, 1f);
                return;
            }

            mover.Move(destination, ShouldFly(), 3f);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Stuck check failed.");
            Destination = null;
        }
    }

    /// <summary>Heads to the closest of an entry's positions. Returns what happened, to show in the sidebar.</summary>
    public string MoveTo(IReadOnlyList<MapEntity> group)
    {
        var player = objectTable.LocalPlayer;
        var places = group.Where(e => e.HasPosition).ToList();
        if (player == null || places.Count == 0)
            return "No position to move to.";

        var from = new Vector2(player.Position.X, player.Position.Z);
        var target = places.MinBy(e => Vector2.DistanceSquared(from, new Vector2(e.World.X, e.World.Z)))!;

        try
        {
            if (!mover.IsReady())
                return $"{mover.Name} is still building this zone's mesh.";

            var destination = target.World;

            // Monster heights are approximate and gathering nodes have none, so find the ground there.
            if (target.Category is EntityCategory.Monster or EntityCategory.HuntMark or EntityCategory.Mining or EntityCategory.Botany)
            {
                var ground = target.Category is EntityCategory.Monster or EntityCategory.HuntMark
                    ? mover.Nearest(destination, 10f, 40f)
                    : null;
                // Look at the recorded height first, so a cliff top or roof above the spot isn't picked.
                if (target.Category is EntityCategory.Monster or EntityCategory.HuntMark)
                    ground ??= mover.Floor(destination with { Y = destination.Y + 30f }, false, 6f);
                else
                    ground ??= mover.Nearest(destination with { Y = player.Position.Y }, 10f, 40f);
                ground ??= mover.Floor(destination with { Y = 1024f }, false, 6f);
                ground ??= mover.Nearest(destination with { Y = player.Position.Y }, 40f, 2048f);
                if (ground == null)
                    return $"No walkable ground found near {target.Name}.";

                destination = ground.Value;
            }

            var fly = condition[ConditionFlag.InFlight];
            var started = SummonMount(destination) || Go(destination);
            log.Information("Move to '{0}' at {1} (fly={2}): {3}.", target.Name, destination, fly, started);
            return started ? $"Moving to {target.Name}." : $"{mover.Name} could not start a route.";
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Move to '{0}' failed.", target.Name);
            return "Move to needs MappingTheRealm or vnavmesh.";
        }
    }

    /// <summary>The points still ahead on the current route; empty when not on one of ours.</summary>
    public IReadOnlyList<Vector3> Route()
    {
        if (Destination is not { } destination || !Busy)
            return Array.Empty<Vector3>();

        try
        {
            var ahead = mover.Waypoints();
            if (ahead is { Count: > 0 })
                return ahead;
        }
        catch (Exception)
        {
            // An older vnavmesh without the list: a straight line will do.
        }

        return new[] { destination };
    }

    /// <summary>False while vnavmesh is still building the zone's mesh, or isn't installed.</summary>
    public bool Ready
    {
        get
        {
            try { return mover.IsReady(); }
            catch (Exception) { return false; }
        }
    }

    /// <summary>True while vnavmesh is finding or following a route.</summary>
    public bool Busy
    {
        get
        {
            try { return (held && Travelling) || mountingUp != null || takingOff != null || mover.Pathfinding() || mover.Running(); }
            catch (Exception) { return false; }
        }
    }

    /// <summary>Walks right onto a spot, for places where a few yalms matter.</summary>
    public void MoveExact(Vector3 destination)
    {
        try
        {
            Destination = destination;
            if (!held)
                mover.Move(destination, false, 0.5f);
        }
        catch (Exception ex) { log.Warning(ex, "Move failed."); }
    }

    /// <summary>Heads to a spot whose height is known, such as a living monster.</summary>
    public void MoveNear(Vector3 destination)
    {
        try { Go(destination); }
        catch (Exception ex) { log.Warning(ex, "Move failed."); }
    }

    public string Stop()
    {
        try
        {
            Destination = null;
            held = false;
            landing = null;
            takingOff = null;
            mountingUp = null;
            climbing = null;
            mover.Stop();
            return "Stopped.";
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Stopping vnavmesh failed.");
            return "Move to needs MappingTheRealm or vnavmesh.";
        }
    }
}
