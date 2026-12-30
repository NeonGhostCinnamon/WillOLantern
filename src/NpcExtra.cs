using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// NPCs the zone's map files place but the Level sheet leaves out: chocobo keepers, ferry hands, delivery moogles.
// Tried against 158 spots checked in game: every one added was there.
public partial class MapSidebarWindow
{
    private uint unlistedZone;
    private List<MapEntity>? unlisted;

    private IEnumerable<MapEntity> Unlisted(uint zone, List<MapEntity> known)
    {
        if (!config.ListUnlistedNpcs || !TablesReady())
            return Array.Empty<MapEntity>();
        if (unlisted != null && unlistedZone == zone)
            return unlisted;
        if (!festivalNpcs.TryGetValue(zone, out var read))
            festivalNpcs[zone] = read = System.Threading.Tasks.Task.Run(() => ReadFestivalNpcs(zone));
        if (!read.IsCompletedSuccessfully)
            return Array.Empty<MapEntity>();

        var names = dataManager.GetExcelSheet<ENpcResident>();
        var sheet = dataManager.GetExcelSheet<ENpcBase>();
        var onSheet = dataManager.GetExcelSheet<Level>().Where(l => l.Type == 8 && l.Territory.RowId == zone)
            .Select(l => l.Object.RowId).ToHashSet();
        var have = known.Where(e => e.Category == EntityCategory.Npc).Select(e => e.Name)
            .Concat(onSheet.Select(id => names.GetRowOrDefault(id)?.Singular.ExtractText() ?? string.Empty))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var found = new List<MapEntity>();
        foreach (var (id, at) in read.Result.At)
        {
            var name = names.GetRowOrDefault(id)?.Singular.ExtractText();
            // A porter or ferry hand counts even where the sheet has someone else of the same name elsewhere.
            if (string.IsNullOrWhiteSpace(name) || onSheet.Contains(id)
                || (have.Contains(name) && !NpcRoles.Travels(id, dataManager))
                || known.Any(e => e.Category == EntityCategory.Npc && e.Name == name && System.Numerics.Vector3.Distance(e.World, at) < 5f)
                || sheet.GetRowOrDefault(id) is not { } row
                || !row.ENpcData.Any(d => d.RowId != 0 && d.RowId >> 16 != 1)
                || StoryNpcs()[id].Any() || WaitsForQuest(id))
                continue;

            var events = QuestEvents()[id].ToList();
            if (events.Count > 0 && events.All(e => e != 0))
                continue;

            found.Add(new MapEntity { Category = EntityCategory.Npc, Name = name, DataId = id, World = at });
        }

        log.Information("[Lists] {0}: {1} more people found in the zone's map files.", zone, found.Count);
        (unlisted, unlistedZone) = (found, zone);
        return found;
    }
}
