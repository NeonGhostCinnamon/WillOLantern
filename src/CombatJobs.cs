using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>The fighting classes there is a saved gearset for, to pick from for Farm.</summary>
public static class CombatJobs
{
    private static List<(uint Id, string Name)> cached = new();
    private static long cachedAt = long.MinValue / 2;

    public static unsafe List<(uint Id, string Name)> WithGearsets(IDataManager data)
    {
        // Asked for every frame while Settings is open; gearsets rarely change.
        if (System.Environment.TickCount64 - cachedAt < 1000)
            return cached;

        cachedAt = System.Environment.TickCount64;
        var jobs = new SortedDictionary<uint, string>();
        var gearsets = RaptureGearsetModule.Instance();
        var sheet = data.GetExcelSheet<ClassJob>();
        for (var i = 0; gearsets != null && i < 100; i++)
        {
            if (!gearsets->IsValidGearset(i) || gearsets->GetGearset(i) == null)
                continue;

            // Crafters and gatherers have no combat role.
            if (sheet.GetRowOrDefault(gearsets->GetGearset(i)->ClassJob) is { Role: > 0 } job)
                jobs[job.RowId] = job.NameEnglish.ExtractText();
        }

        var list = new List<(uint, string)>();
        foreach (var (id, name) in jobs)
            list.Add((id, name));
        return cached = list;
    }
}
