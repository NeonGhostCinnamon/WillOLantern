using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace MapSidebar;

/// <summary>
/// Hands a whole ticked list to GatherBuddy Reborn or Gather &amp; Chill through the calls they publish, and asks
/// how it's going. Names and types are copied from their source: GatherBuddy's Plugin/AutomationIpc.AutoGather.cs
/// (docs/AutomationIPC.md) and Gather &amp; Chill's IPC/GatherChillProvider.cs and Scheduler/GatherJobs.cs.
/// </summary>
public static class GatherIpc
{
    private const string Us = "Will-o-Lantern";
    private const string Buddy = "GatherBuddyReborn.AutoGather.";
    private const string Chill = "GatherChill.";

    // "Until you stop it", for an item with no amount set.
    private const int Unlimited = 999;

    private static (string Target, string RunId, Guid Job)? run;

    public static bool Running => run != null;

    /// <summary>
    /// Null when this plugin can't be given a list this way (an older version), so its chat command is used instead.
    /// Otherwise what happened; it starts with "Handed" when the run began.
    /// </summary>
    public static string? Start(HandoffTarget target, IReadOnlyList<(uint Item, int Amount)> wants,
        Func<uint, int> carried, Func<uint, string> nameOf, IPluginLog log)
    {
        if (wants.Count == 0 || target.Id is not ("gbr" or "chill"))
            return null;

        var api = global::MapSidebar.Plugin.PluginInterface;
        try
        {
            var can = api.GetIpcSubscriber<uint, bool>((target.Id == "gbr" ? Buddy : Chill) + "CanGather");
            var able = wants.Where(w => can.InvokeFunc(w.Item)).ToList();
            if (able.Count == 0)
                return $"{target.Label} can't gather {string.Join(", ", wants.Select(w => nameOf(w.Item)))}.";

            var list = string.Join(", ", able.Select(w => nameOf(w.Item)));
            var left = wants.Count - able.Count;
            var handed = $"Handed {list} to {target.Label}{(left > 0 ? $"; it can't gather {left} of your items" : string.Empty)}.";
            if (target.Id == "chill")
            {
                var (result, id, message) = api.GetIpcSubscriber<string, (uint, int)[], (int, Guid, string)>(Chill + "StartListJob")
                    .InvokeFunc(Us, able.Select(w => (w.Item, w.Amount > 0 ? w.Amount : Unlimited)).ToArray());
                log.Information("[Handoff] Gather & Chill was asked for {0}: {1} {2}", list, result, message);
                if (result != 0)
                    return $"{target.Label} didn't start: {message}";

                run = (target.Id, string.Empty, id);
                return handed;
            }

            // GatherBuddy stops at a total in your bags, so what you have now is added on.
            var request = JsonSerializer.Serialize(new
            {
                name = Us,
                items = able.Select(w => new { itemId = w.Item, quantity = carried(w.Item) + (w.Amount > 0 ? w.Amount : Unlimited) }),
            });
            using var reply = JsonDocument.Parse(api.GetIpcSubscriber<string, string>(Buddy + "StartList").InvokeFunc(request));
            log.Information("[Handoff] GatherBuddy Reborn was asked for {0}: {1}", list, reply.RootElement.GetRawText());
            if (!reply.RootElement.GetProperty("ok").GetBoolean())
                return $"{target.Label} didn't start: {Text(reply.RootElement, "error")}";

            run = (target.Id, Text(reply.RootElement, "runId"), Guid.Empty);
            return handed;
        }
        catch (Exception ex) when (ex is Dalamud.Plugin.Ipc.Exceptions.IpcError or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            log.Warning(ex, "[Handoff] {0} didn't take a list; using its chat command.", target.Label);
            return null;
        }
    }

    /// <summary>How the run is going, and whether it has ended.</summary>
    public static (bool Ended, string Status) Poll(IPluginLog log)
    {
        if (run is not { } now)
            return (true, string.Empty);

        var api = global::MapSidebar.Plugin.PluginInterface;
        try
        {
            if (now.Target == "chill")
            {
                var (state, gathered, wanted, message) = api.GetIpcSubscriber<Guid, (int, int, int, string)>(Chill + "GetJob").InvokeFunc(now.Job);
                // 1 running, 2 stopping, 3 succeeded, 4 failed, 5 cancelled.
                if (state is 1 or 2)
                    return (false, $"Gather & Chill: {gathered} of {wanted} gathered.");

                run = null;
                return (true, state == 3 ? $"Gather & Chill is done: {gathered} gathered."
                    : $"Gather & Chill stopped{(message.Length > 0 ? $": {message}" : ".")}");
            }

            using var status = JsonDocument.Parse(api.GetIpcSubscriber<string>(Buddy + "GetRunStatus").InvokeFunc());
            if (status.RootElement.TryGetProperty("active", out var active) && active.GetBoolean()
                && Text(status.RootElement, "runId") == now.RunId)
                return (false, $"GatherBuddy Reborn: {Text(status.RootElement, "statusText")}");

            run = null;
            using var result = JsonDocument.Parse(api.GetIpcSubscriber<string, string>(Buddy + "GetResult").InvokeFunc(now.RunId));
            var done = Text(result.RootElement, "state") == "completed";
            var reason = Text(result.RootElement, "reason");
            return (true, done ? "GatherBuddy Reborn is done." : $"GatherBuddy Reborn stopped{(reason.Length > 0 ? $": {reason}" : ".")}");
        }
        catch (Exception ex) when (ex is Dalamud.Plugin.Ipc.Exceptions.IpcError or JsonException or InvalidOperationException)
        {
            log.Warning(ex, "[Handoff] Couldn't ask how the gathering is going.");
            run = null;
            return (true, "The gathering plugin stopped answering.");
        }
    }

    /// <summary>Ends the run started from here. False when there is none for this plugin ("gbr", "chill" or any).</summary>
    public static bool Cancel(string? target, IPluginLog log)
    {
        if (run is not { } now || (target != null && target != now.Target))
            return false;

        run = null;
        var api = global::MapSidebar.Plugin.PluginInterface;
        try
        {
            var stopped = now.Target == "chill"
                ? api.GetIpcSubscriber<string, Guid, bool>(Chill + "CancelJob").InvokeFunc(Us, now.Job)
                : api.GetIpcSubscriber<bool>(Buddy + "Stop").InvokeFunc();
            log.Information("[Handoff] Asked for the {0} run to stop: {1}.", now.Target, stopped);
        }
        catch (Dalamud.Plugin.Ipc.Exceptions.IpcError ex)
        {
            log.Warning(ex, "[Handoff] Couldn't stop the gathering run.");
        }

        return true;
    }

    private static string Text(JsonElement from, string name) =>
        from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
}
