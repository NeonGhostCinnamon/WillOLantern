using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace MapSidebar;

/// <summary>
/// Turns a hand-off plugin on for its job and off again afterwards, with Dalamud's temporary enable and disable
/// commands. Only plugins turned on here are ever turned off, so one that was already on is left alone.
/// </summary>
public sealed class PluginSwitch
{
    private readonly Configuration config;
    private readonly Action save;
    private readonly ICommandManager commands;
    private readonly IPluginLog log;
    private DateTime? releaseAt;

    /// <summary>Where the chat messages go.</summary>
    public Action<string>? Say { get; set; }

    public PluginSwitch(Configuration config, Action save, ICommandManager commands, IPluginLog log)
    {
        this.config = config;
        this.save = save;
        this.commands = commands;
        this.log = log;

        // Temporary switches end with the game, so what an earlier run turned on is no longer ours to turn off.
        if (config.TurnedOnSession != Environment.ProcessId)
        {
            config.TurnedOn.Clear();
            config.TurnedOnSession = Environment.ProcessId;
        }
        else if (config.TurnedOn.Count > 0)
        {
            // Lantern was reloaded part way through a job: put those back.
            ReleaseSoon();
        }
    }

    private static List<IExposedPlugin> Copies(string internalName) =>
        Plugin.PluginInterface.InstalledPlugins.Where(p => p.InternalName == internalName).ToList();

    public static bool Installed(string internalName) => Copies(internalName).Count > 0;

    public static bool Loaded(string internalName) => Copies(internalName).Any(p => p.IsLoaded);

    public bool TurnedOn(string internalName) => config.TurnedOn.Contains(internalName);

    /// <summary>For when the earlier state isn't to be kept: turns this one off afterwards even though it was on.</summary>
    public void Claim(string internalName)
    {
        if (!config.TurnedOn.Add(internalName))
            return;

        save();
        log.Information("[Handoff] {0} was already on; it will be turned off after this job.", internalName);
    }

    public void TurnOn(string internalName)
    {
        if (Copies(internalName).FirstOrDefault() is not { } plugin)
            return;

        config.TurnedOn.Add(internalName);
        save();
        var sent = commands.ProcessCommand($"/xlenableplugintemp \"{plugin.Name}\"");
        if (config.ShowPluginMessages)
            Say?.Invoke($"Turning {plugin.Name} on for this job.");
        log.Information("[Handoff] Turning on {0} for this job ({1}).", plugin.Name, sent ? "asked Dalamud" : "Dalamud has no such command");
    }

    /// <summary>Turns off what was turned on here, shortly, so a stop command can get through first.</summary>
    public void ReleaseSoon() => releaseAt = DateTime.UtcNow.AddSeconds(2);

    /// <param name="inUse">The plugin now doing a job, which stays on.</param>
    public void Tick(string inUse)
    {
        if (releaseAt is not { } when || DateTime.UtcNow < when)
            return;

        releaseAt = null;
        foreach (var internalName in config.TurnedOn.Where(n => n != inUse).ToList())
        {
            if (Copies(internalName).FirstOrDefault(p => p.IsLoaded) is { } plugin)
            {
                commands.ProcessCommand($"/xldisableplugintemp \"{plugin.Name}\"");
                log.Information("[Handoff] Turning {0} off after its job.", plugin.Name);
                if (config.ShowPluginMessages)
                    Say?.Invoke($"Turning {plugin.Name} off.");
            }

            config.TurnedOn.Remove(internalName);
        }

        save();
    }
}
