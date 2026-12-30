using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace MapSidebar;

/// <summary>What Farm, Gather and Fish need, and which of it is missing.</summary>
public static class SetupCheck
{
    /// <summary>Plugin is the internal name of the plugin a line is about, so it can be switched from the list.</summary>
    public readonly record struct Line(bool Ok, string Title, string Detail, string Plugin = "");

    public static List<Line> Run(Configuration config, Navigation navigation, Farm farm, Gather gather)
    {
        var lines = new List<Line>();
        // vnavmesh, unless MappingTheRealm is picked or is the only one there.
        var mover = PluginSwitch.Loaded(Mover.Realm) && (config.WalkWithRealm || !PluginSwitch.Loaded("vnavmesh"))
            ? Mover.Realm : "vnavmesh";
        var vnav = PluginSwitch.Loaded(mover);
        lines.Add(new(vnav, mover, vnav ? "Loaded." : "Neither it nor MappingTheRealm is loaded. Nothing can move you.", mover));
        if (vnav)
        {
            var ready = navigation.Ready;
            lines.Add(new(ready, "Zone mesh", ready ? "Ready." : "Still being built for this zone."));
        }

        if (config.Combat is CombatPlugin.RotationSolver or CombatPlugin.BossMod or CombatPlugin.WrathCombo)
        {
            var combat = CombatBridge.IsLoaded(Plugin.PluginInterface, config.Combat);
            lines.Add(new(combat, "Combat plugin", combat ? $"{config.Combat} is loaded."
                : $"{config.Combat} isn't loaded, so Farm won't use your skills. Pick another under Farming.",
                config.Combat switch { CombatPlugin.RotationSolver => "RotationSolver", CombatPlugin.BossMod => PluginSwitch.Installed("BossModReborn") ? "BossModReborn" : "BossMod", _ => "WrathCombo" }));
        }
        else
        {
            lines.Add(new(true, "Combat plugin", $"Set to {config.Combat}."));
        }

        var talker = PluginSwitch.Loaded("TextAdvance");
        lines.Add(new(talker, "TextAdvance", talker ? "Loaded."
            : "Not loaded. FATEs that need talking or hand-ins won't get them done.", "TextAdvance"));

        // Only needed for the hunt bill and hunting log buttons, which fall back to Lantern's own lists without it.
        var henchman = PluginSwitch.Loaded("Henchman");
        var hasHenchman = PluginSwitch.Installed("Henchman");
        lines.Add(new(henchman || !hasHenchman || config.AutoTogglePlugins, "Henchman (hunt bills and log)", henchman ? "Loaded."
            : !hasHenchman ? "Not installed; it's optional. Lantern lists the marks for you to farm."
            : config.AutoTogglePlugins ? "Off, and will be turned on when needed." : "Installed but off.", "Henchman"));

        var asker = PluginSwitch.Loaded("Questionable");
        lines.Add(new(true, "Questionable (quests)", asker ? "Loaded."
            : "Optional. Lantern only walks you to a quest without it.", "Questionable"));

        // Only for the delivery buttons in the Toolbox.
        var satisfy = PluginSwitch.Loaded("vsatisfy");
        var hasSatisfy = PluginSwitch.Installed("vsatisfy");
        lines.Add(new(satisfy || !hasSatisfy || config.AutoTogglePlugins, "Custom deliveries", satisfy ? "Loaded."
            : !hasSatisfy ? "Not installed; it's optional. Lantern lists your clients without it."
            : config.AutoTogglePlugins ? "Off, and will be turned on when needed." : "Installed but off.", "vsatisfy"));

        var muter = PluginSwitch.Loaded("WillOMuter") || PluginSwitch.Loaded("WillOMuterTest");
        lines.Add(new(true, "Will-o-Muter (muting)", muter ? "Loaded."
            : "Optional. Adds muting to the player menu.", "WillOMuter"));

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
            ("Fishing hand-off", Handoff.Fishing, Handoff.FishingOrder(config.FishOrder)),
        })
        {
            foreach (var target in order.Where(id => id.Length > 0).Select(id => Handoff.Find(targets, id)).Where(t => t.Plugin.Length > 0))
            {
                var loaded = PluginSwitch.Loaded(target.Plugin);
                var installed = PluginSwitch.Installed(target.Plugin);
                var ok = loaded || (installed && config.AutoTogglePlugins);
                lines.Add(new(ok, label, loaded ? $"{target.Label} is loaded." : !installed ? $"{target.Label} isn't installed."
                    : ok ? $"{target.Label} is off and will be turned on when needed." : $"{target.Label} is installed but off.", target.Plugin));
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
