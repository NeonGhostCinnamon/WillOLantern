using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;

namespace MapSidebar;

/// <summary>Another plugin that can take over a job, and the chat commands it takes.</summary>
public sealed record HandoffTarget(string Id, string Label, string Plugin, string Start, string Stop, string Note)
{
    /// <summary>Whether your character should visibly start on it; if not, the next choice can be tried.</summary>
    public bool Acts => Id is "gbr" or "chill" or "henchman" or "autohook" || (Id == "wah" && Start.Contains("hunter"));
}

/// <summary>
/// Passes Farm, Gather or Fish on to another plugin by sending its chat command. "{monster}" and "{item}" in a command
/// are filled in with what was picked. The commands are the ones those plugins list themselves.
/// </summary>
public static class Handoff
{
    private const string Own = "";

    /// <summary>Stands in for a stop command where WahTools is asked directly; its chat command only opens a page.</summary>
    public const string WahCatch = "ipc:wah.catch";

    /// <summary>Stands in for a stop command where vsatisfy is asked directly.</summary>
    public const string DeliveryStop = "ipc:vsatisfy.stop";

    // The name WahTools knows the job by.
    private const string Us = "Will-o-Lantern";

    /// <summary>Asks WahTools to catch these; the message says what happened.</summary>
    public static string Catch(HandoffTarget target, IReadOnlyList<(uint Fish, int Amount)> wants,
        Func<uint, string> nameOf, IPluginLog log)
    {
        if (!Loaded(target))
            return $"{target.Label} isn't loaded.";
        if (wants.Count == 0)
            return "Tick the fish you want first.";

        try
        {
            var api = global::MapSidebar.Plugin.PluginInterface;
            var can = api.GetIpcSubscriber<uint, bool>("WahTools.Feesh.CanCatch");
            var able = wants.Where(w => can.InvokeFunc(w.Fish)).ToList();
            var unable = string.Join(", ", wants.Except(able).Select(w => nameOf(w.Fish)));
            var list = string.Join(", ", able.Select(w => $"{nameOf(w.Fish)} x{w.Amount}"));
            if (able.Count == 0)
            {
                log.Information("[Handoff] WahTools says it can't catch {0} right now.", unable);
                return $"{target.Label} can't catch {unable} right now.";
            }

            var taken = api.GetIpcSubscriber<string, uint[], int[], bool, bool>("WahTools.Feesh.CatchList")
                .InvokeFunc(Us, able.Select(w => w.Fish).ToArray(), able.Select(w => w.Amount).ToArray(), false);
            log.Information("[Handoff] Asked WahTools to catch {0}: {1}.", list, taken ? "started" : "refused");
            if (!taken)
                return $"{target.Label} wouldn't start; its log says why.";

            return unable.Length > 0 ? $"Handed to {target.Label}; it can't catch {unable}." : $"Handed to {target.Label}.";
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Handoff] Could not ask WahTools to fish.");
            return $"{target.Label} couldn't be reached.";
        }
    }

    /// <summary>What WahTools says of the catch; empty when it can't be asked.</summary>
    public static string WahStatus(IPluginLog log)
    {
        try
        {
            return global::MapSidebar.Plugin.PluginInterface.GetIpcSubscriber<string>("WahTools.Feesh.CatchStatus").InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[Handoff] WahTools didn't say how the catch is going.");
            return string.Empty;
        }
    }

    /// <summary>Ends a job, by chat command or by asking WahTools.</summary>
    public static void Stop(string stop, ICommandManager commands, IPluginLog log)
    {
        // A list handed over through a plugin's own calls is stopped the same way.
        if (GatherIpc.Cancel(stop == "/gatherchill stop" ? "chill" : stop == "/gatherbuddy auto off" ? "gbr" : string.Empty, log))
            return;

        if (stop == DeliveryStop)
        {
            try
            {
                global::MapSidebar.Plugin.PluginInterface.GetIpcSubscriber<object>("vsatisfy.Stop").InvokeAction();
                log.Information("[Handoff] Asked vsatisfy to stop.");
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[Handoff] Could not ask vsatisfy to stop.");
            }

            return;
        }

        if (stop != WahCatch)
        {
            commands.ProcessCommand(stop);
            log.Information("[Handoff] Sent '{0}'.", stop);
            return;
        }

        try
        {
            var cancelled = global::MapSidebar.Plugin.PluginInterface
                .GetIpcSubscriber<string, bool>("WahTools.Feesh.CancelCatch").InvokeFunc(Us);
            log.Information("[Handoff] Asked WahTools to stop fishing: {0}.", cancelled ? "stopping" : "nothing of ours was running");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Handoff] Could not ask WahTools to stop.");
        }
    }

    public static readonly HandoffTarget[] Gathering =
    {
        new(Own, "Will-o-Lantern", "", "", "", "Lantern does it itself."),
        new("gbr", "GatherBuddy Reborn", "GatherBuddyReborn", "/gather {item}", "/gatherbuddy auto off",
            "Marks the nearest node for the first item, teleports there and swaps gear."),
        new("chill", "Gather & Chill", "GatherChill", "/gatherchill start", "/gatherchill stop",
            "Starts its own list; it can't be told what you ticked."),
        new("custom", "Custom command", "", "", "", "{item} becomes the first item's name."),
    };

    public static readonly HandoffTarget[] Hunting =
    {
        new(Own, "Will-o-Lantern", "", "", "", "Lantern does it itself."),
        new("wah", "WahTools Hunter", "WahTools", "/wah hunter {monster}", "/wah hunter stop",
            "Hunts the first monster, to WahTools' own kill count."),
        new("henchman", "Henchman: On Your Mark", "Henchman", "/henchman OnYourMark", "/henchman Stop",
            "Runs the hunt bills selected in Henchman, not what you ticked."),
        new("huntbuddy", "Hunt Buddy: next mark", "HuntBuddy", "/phb next", "",
            "Points you to the next hunt bill mark. It doesn't fight."),
        new("hunty", "Hunty", "Hunty", "/hunty", "", "Opens or closes its hunting log window. It doesn't fight."),
        new("custom", "Custom command", "", "", "", "{monster} becomes the first monster's name."),
    };

    public static readonly HandoffTarget[] Fishing =
    {
        new(Own, "Will-o-Lantern", "", "", "", "Lantern does it itself."),
        new("wah", "WahTools Fishing", "WahTools", "", WahCatch,
            "Catches the fish you ticked, in the amounts set."),
        new("gbr", "GatherBuddy Reborn", "GatherBuddyReborn", "/gatherfish {item}", "",
            "Marks the nearest spot for the first fish, teleports there and swaps gear."),
        new("autohook", "AutoHook", "AutoHook", "/ahstart", "/ahoff", "Casts where you're standing."),
        new("custom", "Custom command", "", "", "", "{item} becomes the first fish's name."),
    };

    public static HandoffTarget Find(HandoffTarget[] targets, string id) =>
        targets.FirstOrDefault(t => t.Id == id) ?? targets[0];

    /// <summary>Your fishing choices; with none made, WahTools takes it where it is installed, as it also buys the
    /// bait. Picking Will-o-Lantern in the list keeps it here.</summary>
    public static List<string> FishingOrder(List<string> chosen) =>
        chosen.Count == 0 && PluginSwitch.Installed("WahTools") ? new List<string> { "wah" } : chosen;

    public static bool Loaded(HandoffTarget target) =>
        target.Plugin.Length == 0
        || global::MapSidebar.Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == target.Plugin && p.IsLoaded);

    /// <summary>Sends the command; the message says what happened.</summary>
    public static string Send(HandoffTarget target, string custom, string placeholder, string value,
        ICommandManager commands, IPluginLog log)
    {
        if (!Loaded(target))
            return $"{target.Label} isn't loaded.";

        var command = (target.Id == "custom" ? custom : target.Start).Replace(placeholder, value).Trim();
        if (!command.StartsWith('/'))
            return "Set the command in Settings under Automation.";

        var sent = commands.ProcessCommand(command);
        log.Information("[Handoff] Sent '{0}' to {1}: {2}.", command, target.Label, sent ? "taken" : "no such command");
        return sent ? $"Handed to {target.Label}." : $"{target.Label} didn't take the command.";
    }
}
