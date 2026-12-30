using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace MapSidebar;

/// <summary>
/// The plugin that does the walking: vnavmesh, or MappingTheRealm when that is picked or is the only one loaded. MappingTheRealm's names
/// and types are read from its 2.0.0.4 registration; it has no "stop this far short" and no list of waypoints, and a
/// route it can't find is given to vnavmesh when that is loaded too.
/// </summary>
public sealed class Mover
{
    public const string Realm = "MappingTheRealm";

    private readonly IDalamudPluginInterface api;
    private readonly IPluginLog log;
    private readonly ICallGateSubscriber<bool> vReady, vPathfinding, vRunning, rReady, rPathfinding, rMoving;
    private readonly ICallGateSubscriber<Vector3, bool, float, bool> vMove;
    private readonly ICallGateSubscriber<object> vStop, rStop;
    private readonly ICallGateSubscriber<List<Vector3>> vWaypoints;
    private readonly ICallGateSubscriber<Vector3, bool, float, Vector3?> vFloor, rFloor;
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> vNearest, rNearest;
    private readonly ICallGateSubscriber<Vector3, bool, Task> rMove;
    // The route MappingTheRealm is on (it takes one at a time, and finishes the request on arrival), and the one to
    // ask for once that has ended.
    private Task? asked;
    private DateTime askedAt;
    private (Vector3 To, bool Fly, float Range)? next, wanted;
    private bool vnavLoaded;
    private bool chosen;
    private DateTime chosenAt;

    private readonly Func<bool> preferRealm;

    public Mover(IDalamudPluginInterface api, IPluginLog log, Func<bool> preferRealm)
    {
        this.preferRealm = preferRealm;
        this.api = api;
        this.log = log;
        vReady = api.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
        vMove = api.GetIpcSubscriber<Vector3, bool, float, bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo");
        vStop = api.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
        vFloor = api.GetIpcSubscriber<Vector3, bool, float, Vector3?>("vnavmesh.Query.Mesh.PointOnFloor");
        vNearest = api.GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint");
        vPathfinding = api.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        vRunning = api.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
        vWaypoints = api.GetIpcSubscriber<List<Vector3>>("vnavmesh.Path.ListWaypoints");
        rReady = api.GetIpcSubscriber<bool>("MappingTheRealm.IsReady");
        rMove = api.GetIpcSubscriber<Vector3, bool, Task>("MappingTheRealm.MoveTo");
        rStop = api.GetIpcSubscriber<object>("MappingTheRealm.Stop");
        rFloor = api.GetIpcSubscriber<Vector3, bool, float, Vector3?>("MappingTheRealm.GetFloor");
        rNearest = api.GetIpcSubscriber<Vector3, float, float, Vector3?>("MappingTheRealm.GetNearestPointOnMesh");
        rPathfinding = api.GetIpcSubscriber<bool>("MappingTheRealm.IsPathfinding");
        rMoving = api.GetIpcSubscriber<bool>("MappingTheRealm.IsMoving");
    }

    private bool UseRealm
    {
        get
        {
            // Asked many times a frame, so the plugin list is only read once a second.
            if (DateTime.UtcNow - chosenAt < TimeSpan.FromSeconds(1))
                return chosen;

            chosenAt = DateTime.UtcNow;
            var loaded = api.InstalledPlugins.Any(p => p.InternalName == Realm && p.IsLoaded);
            vnavLoaded = api.InstalledPlugins.Any(p => p.InternalName == "vnavmesh" && p.IsLoaded);
            var use = loaded && (preferRealm() || !vnavLoaded);
            if (use != chosen)
            {
                // Whatever the old one was doing ends with the change.
                next = null;
                wanted = null;
                if (chosen && loaded)
                    rStop.InvokeAction();
                if (vnavLoaded)
                    vStop.InvokeAction();
                log.Information("[Move] Walking with {0}.", use ? Realm : "vnavmesh");
            }

            return chosen = use;
        }
    }

    public string Name => UseRealm ? Realm : "vnavmesh";

    public bool IsReady() => UseRealm ? rReady.InvokeFunc() : vReady.InvokeFunc();

    public bool Move(Vector3 destination, bool fly, float range)
    {
        if (!UseRealm)
            return vMove.InvokeFunc(destination, fly, range);

        // A route vnavmesh took over ends here.
        if (vnavLoaded)
            vStop.InvokeAction();
        if (Under)
        {
            // Unlike vnavmesh it won't swap routes, so the old one is stopped and this follows it.
            next = (destination, fly, range);
            wanted = null;
            rStop.InvokeAction();
            return true;
        }

        Ask(destination, fly, range);
        return true;
    }

    // Still on a route. Only trusted for so long, in case a request is never finished.
    private bool Under => asked is { IsCompleted: false } && DateTime.UtcNow - askedAt < TimeSpan.FromMinutes(3);

    private void Ask(Vector3 destination, bool fly, float range)
    {
        wanted = (destination, fly, range);
        // Ore and trees sit just off the walkable ground, and it wants a point that is on it.
        asked = rMove.InvokeFunc(rNearest.InvokeFunc(destination, 3f, 5f) ?? destination, fly);
        askedAt = DateTime.UtcNow;
        asked.ContinueWith(
            t => log.Warning("[Move] MappingTheRealm couldn't finish the route: {0}", t.Exception!.InnerException?.Message ?? "unknown"),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    // What waits on the last request: a route queued behind it, or vnavmesh for one it couldn't do.
    private void Follow()
    {
        if (next is { } waiting && !Under)
        {
            next = null;
            Ask(waiting.To, waiting.Fly, waiting.Range);
            return;
        }

        if (asked is not { IsFaulted: true } || wanted is not { } failed)
            return;

        wanted = null;
        if (vnavLoaded && vReady.InvokeFunc())
        {
            log.Information("[Move] Trying that route with vnavmesh instead.");
            vMove.InvokeFunc(failed.To, failed.Fly, failed.Range);
        }
    }

    public void Stop()
    {
        next = null;
        wanted = null;
        if (!UseRealm)
        {
            vStop.InvokeAction();
            return;
        }

        rStop.InvokeAction();
        if (vnavLoaded)
            vStop.InvokeAction();
    }

    public bool Pathfinding()
    {
        if (!UseRealm)
            return vPathfinding.InvokeFunc();

        // Asked about every frame while moving, which is when a waiting route gets its turn.
        Follow();
        return next != null || Under || rPathfinding.InvokeFunc() || (vnavLoaded && vPathfinding.InvokeFunc());
    }

    public bool Running() => UseRealm
        ? rMoving.InvokeFunc() || (vnavLoaded && vRunning.InvokeFunc())
        : vRunning.InvokeFunc();

    /// <summary>Null when the plugin can't say.</summary>
    public List<Vector3>? Waypoints() =>
        !UseRealm || (vnavLoaded && vRunning.InvokeFunc()) ? vWaypoints.InvokeFunc() : null;

    public Vector3? Floor(Vector3 point, bool unlandable, float reach) =>
        UseRealm ? rFloor.InvokeFunc(point, unlandable, reach) : vFloor.InvokeFunc(point, unlandable, reach);

    public Vector3? Nearest(Vector3 point, float across, float up) =>
        UseRealm ? rNearest.InvokeFunc(point, across, up) : vNearest.InvokeFunc(point, across, up);
}
