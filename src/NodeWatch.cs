using System;
using System.Diagnostics;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace MapSidebar;

/// <summary>
/// Leaves a gathering node the way the game's own window does, and notices being left on one with no window, which
/// nothing on screen gets you out of. Everything it sees is logged under [NodeStuck].
/// </summary>
public sealed class NodeWatch
{
    // Longer than the moment between walking up to a node and its window opening.
    private const int StuckAfter = 6000;
    private const int SayAgain = 30000;

    private static readonly string[] Gatherers =
        { "GatherBuddyReborn", "GatherChill", "PandorasBox", "SimpleTweaksPlugin", "TextAdvance", "YesAlready", "Artisan" };

    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IObjectTable objectTable;
    private readonly ITargetManager targets;
    private readonly IPluginLog log;

    private readonly Stopwatch clock = Stopwatch.StartNew();
    private string shown = string.Empty;
    private long gone = -1;
    private string wentWith = "never seen";
    private long noWindowSince = -1;
    private long saidAt;
    private (string Why, long At)? asked;
    private long leaveUntil;
    private long fired;

    public NodeWatch(IGameGui gameGui, ICondition condition, IClientState clientState, IObjectTable objectTable,
        ITargetManager targets, IPluginLog log)
    {
        this.gameGui = gameGui;
        this.condition = condition;
        this.clientState = clientState;
        this.objectTable = objectTable;
        this.targets = targets;
        this.log = log;
    }

    /// <summary>What Gather is after, for the stuck report; set up by Gather.</summary>
    public Func<string> Seeking { get; set; } = () => string.Empty;

    /// <summary>Asks to leave the node; done once no swing is under way.</summary>
    public void Leave(string why)
    {
        asked = (why, clock.ElapsedMilliseconds);
        leaveUntil = clock.ElapsedMilliseconds + 6000;
        log.Information("[NodeStuck] Lantern wants to leave the node: {0}.", why);
    }

    private unsafe AtkUnitBase* Window(string name)
    {
        var pointer = gameGui.GetAddonByName(name);
        return pointer.IsNull ? null : (AtkUnitBase*)pointer.Address;
    }

    private unsafe string State(string name)
    {
        var addon = Window(name);
        return addon == null ? "not there" : $"there, visible {addon->IsVisible}, ready {addon->IsReady}";
    }

    public unsafe void Tick(string doing)
    {
        var now = clock.ElapsedMilliseconds;
        var main = Window("Gathering");
        var collect = Window("GatheringMasterpiece");
        var open = main != null && main->IsVisible ? "Gathering" : collect != null && collect->IsVisible ? "GatheringMasterpiece" : string.Empty;
        var at = condition[ConditionFlag.Gathering];

        if (now < leaveUntil)
        {
            if (main == null || !main->IsVisible)
                leaveUntil = 0;
            else if (main->IsReady && !condition[ConditionFlag.ExecutingGatheringAction] && now - fired >= 500)
            {
                // What the window itself sends when you close it, so the server hears of it too.
                fired = now;
                var value = new AtkValue { Type = AtkValueType.Int, Int = -1 };
                main->FireCallback(1, &value, true);
                log.Information("[NodeStuck] Told the game we're leaving the node.");
            }
        }

        if (open != shown)
        {
            if (open.Length == 0)
            {
                gone = now;
                wentWith = $"{shown} went, gathering flag {at}, swing under way {condition[ConditionFlag.ExecutingGatheringAction]}, "
                    + $"Lantern last asked to leave {(asked is { } a ? $"{(now - a.At) / 1000.0:0.0} s before ({a.Why})" : "never")}; {doing}";
                log.Information("[NodeStuck] Window closed: {0}.", wentWith);
            }

            shown = open;
        }

        // Fishing sets the gathering flag too, with windows of its own.
        var stranded = at && open.Length == 0 && !condition[ConditionFlag.Fishing]
            && !condition[ConditionFlag.ExecutingGatheringAction] && !condition[ConditionFlag.BetweenAreas];
        if (!stranded)
        {
            if (saidAt != 0)
                log.Information("[NodeStuck] Cleared after {0:0} s: flag {1}, window '{2}'.", (now - noWindowSince) / 1000.0, at, open);
            (noWindowSince, saidAt) = (-1, 0);
            return;
        }

        if (noWindowSince < 0)
            noWindowSince = now;
        if (now - noWindowSince < StuckAfter || (saidAt != 0 && now - saidAt < SayAgain))
            return;

        saidAt = now;
        var player = objectTable.LocalPlayer;
        var node = targets.Target ?? (player == null ? null : objectTable.Where(o => o.ObjectKind == ObjectKind.GatheringPoint)
            .OrderBy(o => System.Numerics.Vector3.Distance(o.Position, player.Position)).FirstOrDefault());
        log.Warning("[NodeStuck] Stuck: on a node with no window for {0:0} s. Zone {1}, job {2}, at {3}. Node {4} ({5}), your level {6}.",
            (now - noWindowSince) / 1000.0, clientState.TerritoryType, player?.ClassJob.RowId ?? 0, player?.Position ?? default,
            node?.Name.TextValue ?? "none", node?.BaseId ?? 0, player?.Level ?? 0);
        log.Warning("[NodeStuck] After: {0}.", Seeking());
        log.Warning("[NodeStuck] Gathering: {0}. GatheringMasterpiece: {1}. SelectYesno: {2}.", State("Gathering"),
            State("GatheringMasterpiece"), State("SelectYesno"));
        log.Warning("[NodeStuck] Flags: {0}.", string.Join(", ", Enum.GetValues<ConditionFlag>().Where(f => condition[f]).Distinct()));
        log.Warning("[NodeStuck] Last window: {0}{1}.", wentWith, gone >= 0 ? $" ({(now - gone) / 1000.0:0} s ago)" : string.Empty);
        log.Warning("[NodeStuck] Now: {0}. Loaded: {1}.", doing,
            string.Join(", ", Gatherers.Where(PluginSwitch.Loaded)));
    }
}
