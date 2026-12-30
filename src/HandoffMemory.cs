using System;
using System.Diagnostics;

namespace MapSidebar;

// A job handed to another plugin goes on when Lantern is reloaded or updated, so it is noted down and picked up
// again: otherwise there would be no Stop for it and nothing showing it.
public sealed partial class MapSidebarWindow
{
    private static readonly long GameStarted = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
    private bool handoffChecked;
    private DateTime handoffGiveUp;

    private void RememberHandoff()
    {
        if (!handoffChecked)
        {
            PickUpHandoff();
            return;
        }

        // WahTools' jobs and gather lists are ended as Lantern unloads, so there is nothing to pick up.
        var keep = loading == null && !GatherIpc.Running && handedStop != Handoff.WahCatch;
        var (plugin, stop) = keep ? (handedPlugin, handedStop) : (string.Empty, string.Empty);
        var what = plugin == "Henchman" ? henchmanJob : string.Empty;
        if (plugin == config.HandedPlugin && stop == config.HandedStop && what == config.HandedJob)
            return;

        (config.HandedPlugin, config.HandedStop, config.HandedJob, config.HandedGame) = (plugin, stop, what, GameStarted);
        saveConfig();
    }

    private void PickUpHandoff()
    {
        var (plugin, stop, what) = (config.HandedPlugin, config.HandedStop, config.HandedJob);
        // Something handed over since loading takes the note's place.
        if (!config.PickUpHandoff || plugin.Length == 0 && stop.Length == 0 || Handing)
        {
            handoffChecked = true;
            return;
        }

        if (objectTable.LocalPlayer is not { } player)
            return;

        var label = what.Length > 0 ? what : "a job";
        if (config.HandedGame != GameStarted)
        {
            handoffChecked = true;
            log.Information("[Handoff] {0} had {1} when the game closed.", plugin, label);
            navStatus = $"{plugin} had {label} when the game closed. Start it again to carry on.";
            return;
        }

        var now = DateTime.UtcNow;
        if (handoffGiveUp == default)
            handoffGiveUp = now.AddSeconds(30);

        // The other plugin may still be loading, and Henchman says whether it is still at it.
        var there = plugin.Length == 0 || PluginSwitch.Loaded(plugin);
        var busy = there;
        if (there && plugin == Satisfy)
            busy = DeliveryBusy();

        if (there && plugin == "Henchman")
        {
            try
            {
                busy = Plugin.PluginInterface.GetIpcSubscriber<bool>("Henchman.IsBusy").InvokeFunc();
            }
            catch (Exception)
            {
                there = busy = false;
            }
        }

        if (!there && now < handoffGiveUp)
            return;

        handoffChecked = true;
        if (!busy)
        {
            log.Information("[Handoff] {0} is no longer doing {1}.", plugin, label);
            navStatus = $"{plugin} is no longer doing {label}.";
            switcher.ReleaseSoon();
            return;
        }

        (handedPlugin, handedStop, henchmanJob) = (plugin, stop, what);
        henchmanWorked = plugin == "Henchman";
        handedTerritory = clientState.TerritoryType;
        (stuckReason, stirred, lastBusy, lastSpot) = (string.Empty, now, now, player.Position);
        navStatus = $"Still handed to {plugin}.";
        log.Information("[Handoff] Picked up again: {0} has {1}.", plugin, label);
    }
}
