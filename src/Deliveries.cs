using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// "Custom deliveries" in the Toolbox: what's left this week, who can take it, and vsatisfy to do the work.
public sealed partial class MapSidebarWindow
{
    private const string Satisfy = "vsatisfy";

    private sealed record DeliveryClient(uint Row, string Name, string Zone, int PerWeek, uint Quest);

    private List<DeliveryClient>? deliveryClients;

    // One waiting for vsatisfy to be turned on: who, and which of its three jobs.
    private (DeliveryClient Client, int Kind, DateTime Until, DateTime? Ready)? deliveryWait;
    private DateTime deliveryAsk;

    private List<DeliveryClient> DeliveryClients() => deliveryClients ??= dataManager.GetExcelSheet<SatisfactionNpc>()
        .Where(r => r.Npc.RowId != 0)
        .Select(r => new DeliveryClient(r.RowId, r.Npc.ValueNullable?.Singular.ExtractText() ?? $"Client {r.RowId}",
            r.Level.ValueNullable?.Territory.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty,
            r.DeliveriesPerWeek, r.QuestRequired.RowId))
        .ToList();

    // Each client you've unlocked that can still take some, with how many.
    private unsafe List<(DeliveryClient Client, int Left)> OpenDeliveries(out int total)
    {
        total = 0;
        var manager = SatisfactionSupplyManager.Instance();
        var open = new List<(DeliveryClient, int)>();
        if (manager == null || !clientState.IsLoggedIn)
            return open;

        total = (int)manager->GetRemainingAllowances();
        foreach (var client in DeliveryClients())
        {
            var index = (int)client.Row - 1;
            if (index < 0 || index >= manager->UsedAllowances.Length || !QuestManager.IsQuestComplete(client.Quest))
                continue;

            var left = Math.Min(client.PerWeek - manager->UsedAllowances[index], total);
            if (left > 0)
                open.Add((client, left));
        }

        return open;
    }

    private string deliverySaid = string.Empty;

    // What the row counts: none with nobody unlocked, however many allowances there are.
    private int DeliveriesLeft()
    {
        var open = OpenDeliveries(out var total).Count;
        // Said when it changes, so a count that looks wrong can be checked.
        var said = clientState.IsLoggedIn ? $"{total} allowances left, {open} clients who can take some" : string.Empty;
        if (said.Length > 0 && said != deliverySaid)
            log.Information("[Lists] Custom deliveries: {0}.", deliverySaid = said);
        return open > 0 ? total : 0;
    }

    private void DrawDeliveryRow(string section)
    {
        var left = DeliveriesLeft();
        headerMenu = DeliveryMenu;
        flashCount = left > 0 && config.FlashDeliveries;
        var open = Header($"Custom deliveries ({left})###deliveries", section);
        headerMenu = null;
        flashCount = false;
        if (open)
            DrawDeliverySection();
    }

    // In the row's right-click menu.
    private void DeliveryMenu()
    {
        MenuPart("Count");
        var on = config.FlashDeliveries;
        if (ImGui.Checkbox("Flash while there are deliveries left", ref on))
        {
            config.FlashDeliveries = on;
            saveConfig();
        }

        var timed = config.ListTimers.Contains("deliveries");
        if (ImGui.Checkbox("Weekly reset under Timers", ref timed))
        {
            if (timed)
                config.ListTimers.Add("deliveries");
            else
                config.ListTimers.Remove("deliveries");
            saveConfig();
        }
    }

    private void DrawDeliverySection()
    {
        var open = OpenDeliveries(out var total);
        var installed = !Manual && PluginSwitch.Installed(Satisfy);

        // What's left, with vsatisfy's cogwheel at the right end.
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.Muted, $"{total} left this week");
        if (installed)
        {
            var side = CogSide(ImGui.GetFrameHeight());
            ImGui.SameLine();
            ImGui.Dummy(new Vector2(Math.Max(ImGui.GetContentRegionAvail().X - side - ImGui.GetStyle().ItemSpacing.X, 1f), 1f));
            HandoffCog("deliveries", Satisfy, ImGui.GetFrameHeight());
        }

        if (handedStop == Handoff.DeliveryStop)
        {
            Theme.Wrapped(navStatus, Theme.Text);
            if (Theme.Button("Stop##deliveries", new Vector2(-1f, 0f), on: true))
            {
                ClearJobs();
                stoppedHere = true;
                StopAll();
            }

            return;
        }

        if (total == 0)
        {
            Theme.Wrapped("None left until the weekly reset.", Theme.Muted);
            return;
        }

        if (open.Count == 0)
        {
            Theme.Wrapped("Nobody unlocked has any to take.", Theme.Muted);
            return;
        }

        if (Manual)
        {
            foreach (var (client, left) in open)
                Theme.Wrapped($"{client.Name}: {left}, {client.Zone}", Theme.Text);
            return;
        }

        var usable = installed && (PluginSwitch.Loaded(Satisfy) || config.AutoTogglePlugins);
        if (!installed)
            Theme.Wrapped("Install vsatisfy to have these done for you.", Theme.Muted);
        else if (!usable)
            Theme.Wrapped("Turn vsatisfy on to have these done for you.", Theme.Muted);

        foreach (var (client, left) in open)
        {
            ImGui.Separator();
            ImGui.TextUnformatted(client.Name);
            Theme.Wrapped($"{left} of {client.PerWeek} \u00b7 {client.Zone}", Theme.Muted);
            ImGui.BeginDisabled(!usable);
            var kind = 0;
            foreach (var label in new[] { "Craft", "Gather", "Fish" })
            {
                if (kind > 0)
                    ImGui.SameLine();
                if (Theme.SmallButton($"{label}##delivery{client.Row}"))
                    StartDelivery(client, kind);
                kind++;
            }

            ImGui.EndDisabled();
        }
    }

    private static string DeliveryWork(int kind) => kind == 0 ? "crafting" : kind == 1 ? "gathering" : "fishing";

    private void StartDelivery(DeliveryClient client, int kind)
    {
        StopAll();
        handedPlugin = Satisfy;
        handedStop = Handoff.DeliveryStop;
        handedTerritory = clientState.TerritoryType;
        (stuckReason, stirred, lastBusy) = (string.Empty, DateTime.UtcNow, DateTime.UtcNow);
        deliveryWait = (client, kind, DateTime.UtcNow.AddSeconds(LoadSeconds), null);
        if (!PluginSwitch.Loaded(Satisfy))
        {
            switcher.TurnOn(Satisfy);
            navStatus = "Turning on vsatisfy...";
        }
        else
        {
            // Already there: no need to wait for it.
            deliveryWait = (client, kind, DateTime.UtcNow.AddSeconds(LoadSeconds), DateTime.UtcNow);
        }

        log.Information("[Handoff] Delivery picked: {0}, {1}.", client.Name, DeliveryWork(kind));
    }

    private void EndDelivery(string said)
    {
        deliveryWait = null;
        handedStop = handedPlugin = string.Empty;
        switcher.ReleaseSoon();
        navStatus = said;
        switcher.Say?.Invoke(said);
        log.Information("[Handoff] {0}", said);
    }

    // Starts the one waiting once vsatisfy is there, then watches for it to finish.
    private void DeliveryTick()
    {
        if (handedStop != Handoff.DeliveryStop)
        {
            deliveryWait = null;
            return;
        }

        var now = DateTime.UtcNow;
        if (deliveryWait is { } wait)
        {
            if (!PluginSwitch.Loaded(Satisfy))
            {
                if (now >= wait.Until)
                    EndDelivery("vsatisfy didn't load.");
                return;
            }

            // A moment more for it to register its calls.
            if (wait.Ready is not { } ready)
            {
                deliveryWait = (wait.Client, wait.Kind, wait.Until, now.AddSeconds(2));
                return;
            }

            if (now < ready)
                return;

            deliveryWait = null;
            try
            {
                var started = Plugin.PluginInterface.GetIpcSubscriber<uint, int, bool>("vsatisfy.Start")
                    .InvokeFunc(wait.Client.Row, wait.Kind);
                log.Information("[Handoff] Asked vsatisfy for {0}, {1}: {2}.", wait.Client.Name, DeliveryWork(wait.Kind), started ? "started" : "refused");
                if (!started)
                {
                    EndDelivery($"vsatisfy wouldn't start {wait.Client.Name}; it may be busy.");
                    return;
                }
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[Handoff] Could not ask vsatisfy to start.");
                EndDelivery("vsatisfy couldn't be reached.");
                return;
            }

            if (config.AutoTogglePlugins && !config.RememberPluginState)
                switcher.Claim(Satisfy);
            navStatus = $"vsatisfy is {DeliveryWork(wait.Kind)} for {wait.Client.Name}.";
            deliveryAsk = now.AddSeconds(5);
            return;
        }

        if (now < deliveryAsk)
            return;

        deliveryAsk = now.AddSeconds(2);
        if (!DeliveryBusy())
            EndDelivery("vsatisfy has stopped.");
    }

    private bool DeliveryBusy()
    {
        try
        {
            return Plugin.PluginInterface.GetIpcSubscriber<bool>("vsatisfy.IsBusy").InvokeFunc();
        }
        catch (Exception ex)
        {
            log.Debug(ex, "[Handoff] vsatisfy didn't say whether it's busy.");
            return false;
        }
    }
}
