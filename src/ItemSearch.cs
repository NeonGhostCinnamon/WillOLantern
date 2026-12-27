using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Every item that is mined, picked or fished, wherever it is, for the search boxes.
public sealed partial class MapSidebarWindow
{
    private sealed record Source(uint Zone, string How, int Level);

    private List<(string Name, List<Source> Places)>? gatherables;
    private string itemsElsewhereFor = string.Empty;
    private List<(string Name, List<Source> Places)> itemsElsewhere = new();

    private const int ItemsShown = 15, PlacesShown = 4;

    // Read from the game once, the first time something is searched for.
    private List<(string Name, List<Source> Places)> Gatherables()
    {
        if (gatherables != null)
            return gatherables;

        var found = new Dictionary<uint, HashSet<Source>>();
        var zones = dataManager.GetExcelSheet<TerritoryType>();
        void Add(uint item, uint zone, string how, int level)
        {
            if (item is 0 or >= 1_000_000 || zones.GetRowOrDefault(zone) is not { } place || place.PlaceName.RowId == 0 || zone <= 1)
                return;

            if (!found.TryGetValue(item, out var places))
                found[item] = places = new HashSet<Source>();
            places.Add(new Source(zone, how, level));
        }

        var gathering = dataManager.GetExcelSheet<GatheringItem>();
        var bases = dataManager.GetExcelSheet<GatheringPointBase>();
        foreach (var point in dataManager.GetExcelSheet<GatheringPoint>())
        {
            if (point.TerritoryType.RowId <= 1 || bases.GetRowOrDefault(point.GatheringPointBase.RowId) is not { } node
                || node.GatheringType.RowId > 3)
                continue;

            var how = node.GatheringType.RowId < 2 ? "Mining" : "Botany";
            // The hidden ones too.
            foreach (var row in NodeContents.Rows(dataManager, node.RowId))
                Add(gathering.GetRowOrDefault(row)?.Item.RowId ?? 0, point.TerritoryType.RowId, how, node.GatheringLevel);
        }

        // The rest (quest and mission items, mostly) have no spot in the game's data, but are still found by name.
        foreach (var entry in gathering)
        {
            if (entry.Item.RowId is > 0 and < 1_000_000 && !found.ContainsKey(entry.Item.RowId))
                found[entry.Item.RowId] = new HashSet<Source>();
        }

        foreach (var spot in dataManager.GetExcelSheet<FishingSpot>())
        {
            foreach (var fish in spot.Item)
                Add(fish.RowId, spot.TerritoryType.RowId, "Fishing", spot.GatheringLevel);
        }

        var items = dataManager.GetExcelSheet<Item>();
        gatherables = found
            .Select(f => (Name: items.GetRowOrDefault(f.Key)?.Name.ExtractText() ?? string.Empty,
                Places: f.Value.OrderBy(p => p.Level).ThenBy(p => p.Zone).ToList()))
            .Where(g => g.Name.Length > 0)
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        log.Information("[Lists] {0} gatherable items known for search.", gatherables.Count);
        return gatherables;
    }

    private bool CanTeleport(uint zone) =>
        dataManager.GetExcelSheet<Aetheryte>().Any(a => a.IsAetheryte && a.Territory.RowId == zone);

    // Under the search box's own suggestions: where else the item comes from.
    private void DrawElsewhere()
    {
        var text = searchText.Trim();
        if (text.Length < 3)
            return;

        if (itemsElsewhereFor != text)
        {
            itemsElsewhereFor = text;
            itemsElsewhere = Gatherables()
                .Where(g => g.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(g => g.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var here = clientState.TerritoryType;
        var shown = 0;
        var more = 0;
        foreach (var (name, places) in itemsElsewhere)
        {
            var away = places.Where(p => p.Zone != here).GroupBy(p => (p.Zone, p.How)).Select(g => g.First()).ToList();
            // Nothing to add for an item that only comes from this zone.
            if (away.Count == 0 && places.Count > 0)
                continue;

            if (shown == ItemsShown)
            {
                more++;
                continue;
            }

            if (shown++ == 0)
                ImGui.TextColored(Theme.AccentText, "In other zones");
            ImGui.TextUnformatted(name);
            ImGui.Indent();
            if (places.Count == 0)
                Theme.Wrapped("No fixed spot: a quest or mission item, most likely.", Theme.Muted);
            // All of them once the whole name is typed.
            var whole = name.Equals(text, StringComparison.OrdinalIgnoreCase);
            foreach (var place in whole ? away : away.Take(PlacesShown))
            {
                if (CanTeleport(place.Zone))
                {
                    if (Theme.SmallButton($"Teleport##else{name}{place.Zone}{place.How}"))
                        GoDo(place.Zone, () => Pick(name), evenManual: true);
                    ImGui.SameLine();
                }

                Theme.Wrapped($"{ZoneName(place.Zone)} \u00b7 {place.How} Lv {place.Level}", Theme.Muted);
            }

            if (!whole && away.Count > PlacesShown && ImGui.Selectable($"{away.Count - PlacesShown} more places##all{name}"))
                Pick(name);
            ImGui.Unindent();
        }

        if (more > 0)
            Theme.Wrapped($"{more} more items match; keep typing.", Theme.Muted);
        if (shown > 0)
            ImGui.Separator();
    }
}
