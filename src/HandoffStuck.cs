using System;
using System.Linq;
using System.Numerics;

namespace MapSidebar;

// Says why a handed-over job isn't getting anywhere, and what to do about it.
public sealed partial class MapSidebarWindow
{
    // Long enough for a teleport or a pause between casts not to count as stuck.
    private const int StuckSeconds = 20;

    private string stuckReason = string.Empty;
    private DateTime stuckChecked, stirred;
    private Vector3 stuckSpot;

    private void WatchStuck()
    {
        var now = DateTime.UtcNow;
        if (now - stuckChecked < TimeSpan.FromSeconds(1))
            return;

        stuckChecked = now;
        if (!Handing || loading != null || objectTable.LocalPlayer is not { } player)
        {
            (stuckReason, stirred) = (string.Empty, now);
            return;
        }

        if (Working() || Vector3.Distance(player.Position, stuckSpot) > 1f)
            (stuckSpot, stirred) = (player.Position, now);

        var reason = now - stirred < TimeSpan.FromSeconds(StuckSeconds) ? string.Empty : WhyStuck();
        if (reason.Length > 0 && reason != stuckReason && !reason.StartsWith("Waiting for", StringComparison.Ordinal))
            log.Information("[Handoff] Stuck: {0}", reason);
        stuckReason = reason;
    }

    private string WhyStuck()
    {
        // A run that reports back says for itself what it's doing.
        if (GatherIpc.Running)
            return string.Empty;

        if (handedStop == Handoff.WahCatch)
            return WhyWahWaits();

        var doer = Handoff.Gathering.Concat(Handoff.Hunting).Concat(Handoff.Fishing)
            .FirstOrDefault(t => t.Plugin == handedPlugin && t.Stop == handedStop);
        // The others only open a window or mark the map, so standing still says nothing about them.
        return doer is not { Acts: true } ? string.Empty
            : doer.Id == "gbr" ? $"{doer.Label} has stopped. It only teleports and marks the spot, so the rest is up to you."
            : $"{doer.Label} isn't doing anything. Check its window or chat for the reason, then press Stop and try again.";
    }

    private string WhyWahWaits()
    {
        var status = Handoff.WahStatus(log);
        if (status.Length > 0 && !status.StartsWith("fishing", StringComparison.Ordinal)
            && !status.StartsWith("finishing", StringComparison.Ordinal))
            return $"WahTools is no longer on this job ({status}). Press Stop.";

        foreach (var (fish, _) in job.Fish)
        {
            if (FishTips.Of(fish) is not { Mooch: 0, Bait: > 0 } tip || SessionStats.Carried(tip.Bait) > 0)
                continue;

            return $"Stuck: you have no {ItemName(tip.Bait)}, the bait for {ItemName(fish)}. Buy it, "
                + "or turn on buying bait in WahTools' settings. If that is on, it can take 5 minutes between shopping trips.";
        }

        foreach (var (fish, _) in job.Fish)
        {
            var state = timedWindows.Of(new WatchedItem { Item = fish, Territory = handedTerritory });
            if (TimedAlert.TimedFish(fish) && !state.Up && state.Change is { } wait)
                return $"Waiting for {ItemName(fish)}'s time or weather, in about {Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes))} min.";
        }

        return "WahTools is waiting. Its Fish page shows why.";
    }
}
