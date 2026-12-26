using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>
/// The S rank hunt marks that need FATEs before they will appear, from the Console Games Wiki's spawn conditions. Every
/// other S rank has a trigger that isn't a FATE.
/// </summary>
public static class MarkFates
{
    /// <summary>What to farm for one mark. An empty set of FATEs means every FATE in the zone.</summary>
    public sealed record Plan(string Title, string Condition, HashSet<ushort> Fates, int InARow, TimeSpan NoneFailedFor)
    {
        /// <summary>Completing one of these ends the plan.</summary>
        public HashSet<ushort> Finale { get; init; } = new();
        /// <summary>Where to wait while none of them is up.</summary>
        public System.Numerics.Vector3? WaitAt { get; init; }
    }

    private static readonly Dictionary<string, (string? Fate, int InARow, int Minutes, string Condition)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Nunyunuwi"] = (null, 0, 60, "No FATE in this zone may fail for 1 hour"),
        ["Senmurv"] = ("Cerf's Up", 5, 0, "Complete {0} 5 times in a row"),
        ["Orghana"] = ("Not Just a Tribute", 1, 0, "Complete {0}, then fly over its spawn points"),
        ["Sansheya"] = ("You Are What You Drink", 3, 0, "Complete {0} 3 times in a row"),
    };

    private static readonly Dictionary<uint, Plan?> found = new();

    /// <summary>The plan for a mark by its name id, or null when it needs no FATEs.</summary>
    public static Plan? For(uint nameId, IDataManager data)
    {
        if (found.TryGetValue(nameId, out var plan))
            return plan;

        // The wiki's names are English, whatever language the game is in.
        var english = data.GetExcelSheet<BNpcName>(ClientLanguage.English).GetRowOrDefault(nameId)?.Singular.ExtractText() ?? string.Empty;
        if (!Known.TryGetValue(english, out var known))
            return found[nameId] = null;

        var ids = new HashSet<ushort>();
        var shown = known.Fate ?? string.Empty;
        if (known.Fate != null)
        {
            ids = data.GetExcelSheet<Fate>(ClientLanguage.English)
                .Where(f => string.Equals(f.Name.ExtractText(), known.Fate, StringComparison.OrdinalIgnoreCase))
                .Select(f => (ushort)f.RowId).ToHashSet();
            // Without the FATE's id there is nothing to farm.
            if (ids.Count == 0)
                return found[nameId] = null;

            shown = data.GetExcelSheet<Fate>().GetRowOrDefault(ids.First())?.Name.ExtractText() ?? known.Fate;
        }

        var name = data.GetExcelSheet<BNpcName>().GetRowOrDefault(nameId)?.Singular.ExtractText() ?? english;
        return found[nameId] = new Plan($"FATEs for {name}", string.Format(known.Condition, shown), ids, known.InARow,
            TimeSpan.FromMinutes(known.Minutes));
    }
}
