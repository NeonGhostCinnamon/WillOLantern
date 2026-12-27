using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;

namespace MapSidebar;

// A node area is wide, and the game only loads the nodes close enough to you. With one area ticked there is nowhere
// else to go, so instead of waiting in the middle it is walked round until a node turns up.
public sealed partial class Gather
{
    private MapEntity? leg;
    private int legs, legTries;

    // The recorded node being headed for, and those looked at with nothing up.
    private Vector3? spot;
    private readonly HashSet<Vector3> looked = new();
    private int spotTries;

    // Close enough that a node which is up would have shown.
    private const float SeenFrom = 40f;

    // False when no positions are recorded for these areas, which are then searched instead.
    private bool GoToKnownSpot(List<MapEntity> open, uint job, Func<Vector3, float> away)
    {
        var known = open.SelectMany(a => NodeSpots.Of(data, a.DataId, log).Select(at => (At: at, Area: a))).ToList();
        if (known.Count == 0)
            return false;

        // Loaded but not up: no need to fly all the way to it.
        var down = objectTable.Where(o => o.ObjectKind == ObjectKind.GatheringPoint && !o.IsTargetable)
            .Select(o => o.Position).ToList();
        foreach (var (at, a) in known)
        {
            // Only a node of the class you are on would show at all.
            if (jobByBase[a.DataId] == job && (away(at) <= SeenFrom
                || (away(at) <= 80f && down.Any(d => Vector3.Distance(d, at) < 3f))))
                looked.Add(at);
        }

        if (spot is { } going && (navigation.Stuck || spotTries >= 4))
            looked.Add(going);

        var left = known.Where(k => !looked.Contains(k.At)).ToList();
        if (left.Count == 0)
        {
            // All looked at: round again, as they come back up.
            looked.Clear();
            left = known.Where(k => away(k.At) > SeenFrom).ToList();
            if (left.Count == 0)
                return true;
        }

        var next = left.OrderBy(k => Rank(k.Area.DataId)).ThenBy(k => away(k.At)).First();
        area = next.Area;
        // Kept to until looked at, so two about as far as each other don't swap back and forth.
        if (spot is not { } current || looked.Contains(current) || !left.Any(k => k.At == current))
        {
            spot = next.At;
            spotTries = 0;
            navigation.Stop();
            navigation.ClearStuck();
        }

        if (!navigation.Busy)
        {
            spotTries++;
            navigation.MoveNear(spot.Value);
        }

        return true;
    }

    // True while walking round.
    private bool LookAround(MapEntity only, Func<Vector3, float> away)
    {
        if (leg == null && away(only.World) > AreaReached)
            return false;

        if (leg != null && leg.DataId == only.DataId && away(leg.World) > 12f && !navigation.Stuck && legTries < 4)
        {
            if (!navigation.Busy)
            {
                legTries++;
                navigation.MoveTo(new[] { leg });
            }

            return true;
        }

        if (leg == null)
        {
            var loaded = objectTable.Where(o => o.ObjectKind == ObjectKind.GatheringPoint).ToList();
            log.Information("[Gather] No node up in sight at {0} ({1} loaded, {2} that can be used); looking round.",
                only.Name, loaded.Count, loaded.Count(o => o.IsTargetable));
        }

        // Five spots round the area, one after the other.
        var angle = legs++ * MathF.Tau / 5f;
        var out2 = Math.Clamp(only.Radius * 0.7f, 40f, 120f);
        leg = new MapEntity
        {
            Category = only.Category,
            Name = only.Name,
            DataId = only.DataId,
            World = only.World + new Vector3(MathF.Cos(angle) * out2, 0f, MathF.Sin(angle) * out2),
        };
        legTries = 0;
        navigation.ClearStuck();
        navigation.MoveTo(new[] { leg });
        return true;
    }
}
