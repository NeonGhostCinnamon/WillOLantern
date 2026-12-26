using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Lumina.Data.Files;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>
/// The big boss FATEs, listed even while they aren't up: where they appear, from the game's own files, and which FATEs
/// lead to them.
/// </summary>
public static class SpecialFates
{
    public sealed record Special(string Name, int Level, List<(ushort Id, Vector3 At)> Spots, MarkFates.Plan Plan)
    {
        /// <summary>What the wiki says about when it comes back, kept for its tooltip.</summary>
        public string Respawn { get; init; } = string.Empty;
    }

    private static readonly Dictionary<string, string> Timers = new()
    {
        ["Steel Reign"] = "Comes once every few days",
        ["He Taketh It with His Eyes"] = "36 h at least after it's done",
        ["A Horse Outside"] = "36-72 h after the last one",
        ["Foxy Lady"] = "24-48 h after the last one",
        ["A Finale Most Formidable"] = "About 28-48 h after the last one (unconfirmed)",
        ["Devout Pilgrims vs. Daivadipa"] = "No respawn time published",
        ["Omicron Recall: Killing Order"] = "36-72 h after the last one",
        ["The Serpentlord Seethes"] = "36-72 h after the last one",
        ["Mascot Murder"] = "36-72 h after the last one",
    };

    // The wiki's names for the FATEs that lead to each, matched against the game's English sheet.
    private static readonly (string Name, string[] Leads, string Condition)[] Known =
    {
        ("Steel Reign", Array.Empty<string>(), "No FATE leads to it: it comes with the weather, so this waits for it"),
        ("He Taketh It with His Eyes", new[] { "Behold Now Behemoth" }, "Do Behold Now Behemoth first"),
        ("A Horse Outside", Array.Empty<string>(), "No leading FATE found: it comes on its own timer, so this waits for it"),
        ("Foxy Lady", new[] { "More to Offer", "Freedom Flies", "Outfoxed" }, "Do More to Offer, Freedom Flies, then Outfoxed"),
        ("A Finale Most Formidable", new[] { "Foes Most Formidable", "A Family Most Formidable" },
            "Do Foes Most Formidable, then A Family Most Formidable"),
        ("Devout Pilgrims vs. Daivadipa", new[] { "Devout Pilgrims vs. the Jungle Lizards", "Devout Pilgrims vs. the Apalala" },
            "Do both other Devout Pilgrims FATEs"),
        ("Omicron Recall: Killing Order", new[] { "Omicron Recall: Comms Expansion", "Omicron Recall: Secure Connection" },
            "Do Comms Expansion, then Secure Connection"),
        ("The Serpentlord Seethes", new[] { "The Serpentlord Stirs", "The Serpentlord Speaks", "The Serpentlord Sires", "The Serpentlord Suffers" },
            "Do the four Serpentlord FATEs before it"),
        ("Mascot Murder", new[] { "Mascot March", "Mascot Mayhem" }, "Do Mascot March, then Mascot Mayhem"),
    };

    private static uint loaded = uint.MaxValue;
    private static List<Special> here = new();

    /// <summary>The boss FATEs that appear in this zone.</summary>
    public static List<Special> In(uint territory, IDataManager data, IPluginLog log)
    {
        if (territory == loaded)
            return here;

        loaded = territory;
        here = new List<Special>();
        try
        {
            var bg = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory)?.Bg.ExtractText() ?? string.Empty;
            var cut = bg.IndexOf("/level/", StringComparison.Ordinal);
            var lgb = cut < 0 ? null : data.GetFile<LgbFile>($"bg/{bg[..cut]}/level/planevent.lgb");
            if (lgb == null)
                return here;

            var places = new Dictionary<uint, Vector3>();
            foreach (var spot in lgb.Layers.SelectMany(l => l.InstanceObjects))
            {
                var at = spot.Transform.Translation;
                places.TryAdd(spot.InstanceId, new Vector3(at.X, at.Y, at.Z));
            }

            var english = data.GetExcelSheet<Fate>(ClientLanguage.English);
            var shown = data.GetExcelSheet<Fate>();
            foreach (var known in Known)
            {
                var rows = english.Where(f => string.Equals(f.Name.ExtractText(), known.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                var spots = rows.Where(f => places.ContainsKey((uint)f.Location))
                    .Select(f => ((ushort)f.RowId, places[(uint)f.Location])).ToList();
                if (spots.Count == 0)
                    continue;

                var name = shown.GetRowOrDefault(rows[0].RowId)?.Name.ExtractText() ?? known.Name;
                var finale = rows.Select(f => (ushort)f.RowId).ToHashSet();
                var wanted = english.Where(f => known.Leads.Contains(f.Name.ExtractText(), StringComparer.OrdinalIgnoreCase))
                    .Select(f => (ushort)f.RowId).Concat(finale).ToHashSet();
                var plan = new MarkFates.Plan(name, known.Condition, wanted, 0, TimeSpan.Zero) { Finale = finale, WaitAt = spots[0].Item2 };
                var timer = Timers.GetValueOrDefault(known.Name);
                here.Add(new Special(name, (int)rows[0].ClassJobLevel, spots, plan) { Respawn = timer ?? string.Empty });
                log.Information("[Fate] Boss FATE here: {0}, {1} spots.", name, spots.Count);
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not work out this zone's boss FATEs.");
        }

        return here;
    }

    /// <summary>The boss FATE of this name in the zone last asked about, or null.</summary>
    public static Special? Named(string name) => here.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
}
