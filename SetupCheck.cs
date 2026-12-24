using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace MapSidebar;

/// <summary>What Farm, Gather and Fish need, and which of it is missing.</summary>
public static class SetupCheck
{
    public readonly record struct Line(bool Ok, string Title, string Detail);

    public static List<Line> Run(Configuration config, Navigation navigation, Farm farm, Gather gather)
    {
        var lines = new List<Line>();
        var vnav = PluginSwitch.Loaded("vnavmesh");
        lines.Add(new(vnav, "vnavmesh", vnav ? "Loaded." : "Not loaded. Nothing can move you without it."));
        if (vnav)
        {
            var ready = navigation.Ready;
            lines.Add(new(ready, "Zone mesh", ready ? "Ready." : "Still being built for this zone."));
        }

        if (config.Combat is CombatPlugin.RotationSolver or CombatPlugin.BossMod or CombatPlugin.WrathCombo)
        {
            var combat = CombatBridge.IsLoaded(Plugin.PluginInterface, config.Combat);
            lines.Add(new(combat, "Combat plugin", combat ? $"{config.Combat} is loaded."
                : $"{config.Combat} isn't loaded, so Farm won't use your skills. Pick another under Farming."));
        }
        else
        {
            lines.Add(new(true, "Combat plugin", $"Set to {config.Combat}."));
        }

        foreach (var (job, name) in new[] { (16u, "Miner"), (17u, "Botanist"), (18u, "Fisher") })
        {
            var has = HasGearset(job);
            lines.Add(new(has, $"{name} gearset", has ? "Found." : $"None saved, so Lantern can't switch to {name}."));
        }

        var full = SessionStats.BagsFull();
        lines.Add(new(!full, "Bags", full ? "Full. Gather and Farm stop when this happens, if that's switched on." : "There's room."));

        foreach (var (label, targets, order) in new[]
        {
            ("Gathering hand-off", Handoff.Gathering, config.GatherOrder),
            ("Hunting hand-off", Handoff.Hunting, config.HuntOrder),
            ("Fishing hand-off", Handoff.Fishing, config.FishOrder),
        })
        {
            foreach (var target in order.Where(id => id.Length > 0).Select(id => Handoff.Find(targets, id)).Where(t => t.Plugin.Length > 0))
            {
                var loaded = PluginSwitch.Loaded(target.Plugin);
                var installed = PluginSwitch.Installed(target.Plugin);
                var ok = loaded || (installed && config.AutoTogglePlugins);
                lines.Add(new(ok, label, loaded ? $"{target.Label} is loaded." : !installed ? $"{target.Label} isn't installed."
                    : ok ? $"{target.Label} is off and will be turned on when needed." : $"{target.Label} is installed but off."));
            }
        }

        if (farm.Problem.Length > 0)
            lines.Add(new(false, "Farm", farm.Problem));
        if (gather.Problem.Length > 0)
            lines.Add(new(false, "Gather", gather.Problem));
        return lines;
    }

    private static unsafe bool HasGearset(uint job)
    {
        var gearsets = RaptureGearsetModule.Instance();
        if (gearsets == null)
            return false;

        for (var i = 0; i < 100; i++)
        {
            if (gearsets->IsValidGearset(i) && gearsets->GetGearset(i) is var set && set != null && set->ClassJob == job)
                return true;
        }

        return false;
    }
}
