using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// The shopping list and the shortest-route order.
public sealed partial class MapSidebarWindow
{
    private string shopSearch = string.Empty;
    private Dictionary<uint, string>? obtainable;
    private readonly Dictionary<uint, string> elsewhere = new();

    // A timed item being ticked or unticked, kept for the alerts.
    private void Watch(List<MapEntity> group, string key, uint item, bool ticked)
    {
        var territory = (uint)clientState.TerritoryType;
        var fishing = group[0].Category == EntityCategory.Fishing;
        config.Watched.RemoveAll(w => w.Item == item && w.Key == key && w.Territory == territory);
        if (ticked)
        {
            var nodes = fishing ? new List<uint>() : group.Select(e => e.DataId).Distinct()
                .Where(id => timedWindows.Windows(id).Count > 0 && NodeItems(id).Contains(item)).ToList();
            if (fishing ? TimedAlert.TimedFish(item) : nodes.Count > 0)
            {
                config.Watched.Add(new WatchedItem { Item = item, Territory = territory, Key = key, Nodes = nodes });
                log.Information("[Alerts] Watching {0} (timed).", ItemName(item));
            }
        }

        saveConfig();
    }

    private IEnumerable<uint> NodeItems(uint nodeBase)
    {
        if (dataManager.GetExcelSheet<GatheringPointBase>().GetRowOrDefault(nodeBase) is not { } node)
            return Enumerable.Empty<uint>();

        var gathering = dataManager.GetExcelSheet<GatheringItem>();
        return node.Item.Select(i => gathering.GetRowOrDefault(i.RowId)?.Item.RowId ?? 0).Where(i => i > 0).ToList();
    }

    // Everything the lists can lead you to: monster drops, gathering items and fish.
    private Dictionary<uint, string> Obtainable()
    {
        if (obtainable != null)
            return obtainable;

        var ids = new HashSet<uint>(MonsterDrops.Items());
        ids.UnionWith(dataManager.GetExcelSheet<GatheringItem>().Select(g => g.Item.RowId));
        ids.UnionWith(dataManager.GetExcelSheet<FishingSpot>().SelectMany(f => f.Item.Select(i => i.RowId).ToList()));
        var items = dataManager.GetExcelSheet<Item>();
        return obtainable = ids.Select(id => (id, Name: items.GetRowOrDefault(id)?.Name.ExtractText() ?? string.Empty))
            .Where(i => i.id > 0 && i.Name.Length > 0).ToDictionary(i => i.id, i => i.Name);
    }

    // The entries in this zone that give an item.
    private readonly Dictionary<uint, (long At, List<(string Key, List<MapEntity> Group)> Found)> sources = new();

    private List<(string Key, List<MapEntity> Group)> SourcesHere(uint item)
    {
        // Looked through once a second; the lists themselves change no faster.
        if (sources.TryGetValue(item, out var known) && Environment.TickCount64 - known.At < 1000)
            return known.Found;

        var found = groupedEntities
        .Where(g => g.Value[0].Category switch
        {
            EntityCategory.Monster or EntityCategory.HuntMark => g.Value.Any(e => MonsterDrops.Of(e.DataId).Contains(item)),
            EntityCategory.Mining or EntityCategory.Botany or EntityCategory.Fishing => ItemsAt(g.Value).Contains(item),
            _ => false,
        })
        .Select(g => (g.Key, g.Value))
        .ToList();
        sources[item] = (Environment.TickCount64, found);
        return found;
    }

    // Zones that give it, looked up once.
    private string Elsewhere(uint item)
    {
        if (elsewhere.TryGetValue(item, out var known))
            return known;

        var territories = dataManager.GetExcelSheet<TerritoryType>();
        var zones = new List<string>();
        var maps = dataManager.GetExcelSheet<Map>();
        foreach (var mapId in MonsterSpawns.MapsOf(MonsterDrops.Droppers(item).ToHashSet()))
            zones.Add(maps.GetRowOrDefault(mapId)?.PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty);

        var gathered = dataManager.GetExcelSheet<GatheringItem>().Where(g => g.Item.RowId == item).Select(g => g.RowId).ToHashSet();
        if (gathered.Count > 0)
        {
            var bases = dataManager.GetExcelSheet<GatheringPointBase>()
                .Where(b => b.Item.Any(i => gathered.Contains(i.RowId))).Select(b => b.RowId).ToHashSet();
            zones.AddRange(dataManager.GetExcelSheet<GatheringPoint>().Where(p => bases.Contains(p.GatheringPointBase.RowId))
                .Select(p => p.TerritoryType.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty));
        }

        zones.AddRange(dataManager.GetExcelSheet<FishingSpot>().Where(f => f.Item.Any(i => i.RowId == item))
            .Select(f => territories.GetRowOrDefault(f.TerritoryType.RowId)?.PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty));

        var names = zones.Where(z => z.Length > 0).Distinct().ToList();
        return elsewhere[item] = names.Count == 0 ? "No known source."
            : $"Found in: {string.Join(", ", names.Take(4))}{(names.Count > 4 ? $" +{names.Count - 4}" : string.Empty)}";
    }

    private void DrawShopping()
    {
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##shopsearch", "Add an item...", ref shopSearch, 60);
        Theme.ClearBox(ref shopSearch);
        var typed = shopSearch.Trim();
        if (typed.Length >= 3)
        {
            var found = Obtainable().Where(i => i.Value.Contains(typed, StringComparison.OrdinalIgnoreCase))
                .OrderBy(i => i.Value.Length).Take(8).ToList();
            if (found.Count == 0)
                Theme.Wrapped("Nothing droppable, gatherable or catchable by that name.", Theme.Muted);

            foreach (var (id, name) in found)
            {
                if (!ImGui.Selectable($"{name}##shop{id}"))
                    continue;

                if (config.Shopping.All(s => s.Item != id))
                    config.Shopping.Add(new ShoppingItem { Item = id });
                shopSearch = string.Empty;
                saveConfig();
                log.Information("[Lists] {0} added to the shopping list.", name);
            }
        }

        if (config.Shopping.Count == 0)
        {
            Theme.Wrapped("Type an item's name, pick it and set how many you want.", Theme.Muted);
            return;
        }

        ImGui.Separator();
        foreach (var entry in config.Shopping.ToList())
        {
            if (Theme.IconCircle($"##dropshop{entry.Item}", FontAwesomeIcon.Times, Theme.Text, ImGui.GetFrameHeight()))
            {
                config.Shopping.Remove(entry);
                saveConfig();
                continue;
            }

            ImGui.SameLine();
            var amount = entry.Amount;
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 3.5f);
            if (ImGui.InputInt($"##shopamount{entry.Item}", ref amount, 0))
            {
                entry.Amount = Math.Clamp(amount, 1, 9999);
                saveConfig();
            }

            var have = SessionStats.Carried(entry.Item);
            ImGui.SameLine();
            Theme.Wrapped($"{ItemName(entry.Item)} ({have}/{entry.Amount})", have >= entry.Amount ? Theme.Muted : Theme.Text);
            var here = SourcesHere(entry.Item);
            Theme.Wrapped(here.Count > 0 ? $"Here: {string.Join(", ", here.Select(s => s.Group[0].Name).Distinct())}" : Elsewhere(entry.Item),
                Theme.Muted);
        }

        if (Theme.Button("Tick what's here"))
            TickShopping();
    }

    private void TickShopping()
    {
        var ticked = 0;
        foreach (var entry in config.Shopping)
        {
            var need = entry.Amount - SessionStats.Carried(entry.Item);
            if (need <= 0)
                continue;

            foreach (var (key, group) in SourcesHere(entry.Item))
            {
                selectedGroups.Add(key);
                ticked++;
                if (group[0].Category is EntityCategory.Monster or EntityCategory.HuntMark)
                    continue;

                if (!wants.TryGetValue(key, out var want))
                    want = (new HashSet<uint>(), config.GatherAmount);
                want.Items.Add(entry.Item);
                wants[key] = want;
                itemAmounts[entry.Item] = need;
                Watch(group, key, entry.Item, true);
            }
        }

        navStatus = ticked > 0 ? $"Ticked {ticked} for your shopping list." : "Nothing on your list is in this zone.";
        log.Information("[Lists] {0}", navStatus);
    }

    // The farm's stop-at number, taken from the shopping list when the farmed monsters drop something on it.
    private void GoalFromShopping()
    {
        var drops = farm.NameIds.SelectMany(MonsterDrops.Of).ToHashSet();
        var entry = config.Shopping.FirstOrDefault(s => drops.Contains(s.Item) && SessionStats.Carried(s.Item) < s.Amount);
        if (entry == null)
            return;

        farm.GoalItem = entry.Item;
        farm.Goal = entry.Amount;
        log.Information("[Farm] Stopping at {0} of {1}, from the shopping list.", entry.Amount, ItemName(entry.Item));
    }

    // Puts the ticked entries in nearest-next order, starting from where you stand.
    private void ShortRoute()
    {
        if (objectTable.LocalPlayer is not { } player)
            return;

        var left = InOrder().ToList();
        var order = new List<string>();
        var at = new Vector2(player.Position.X, player.Position.Z);
        while (left.Count > 0)
        {
            var best = left
                .Select(key => (Key: key, Spot: groupedEntities.TryGetValue(key, out var group)
                    ? group.Where(e => e.HasPosition)
                        .Select(e => (Vector2?)new Vector2(e.World.X, e.World.Z))
                        .OrderBy(p => Vector2.Distance(at, p!.Value))
                        .FirstOrDefault()
                    : null))
                // Anything with no place goes last.
                .OrderBy(c => c.Spot is { } spot ? Vector2.Distance(at, spot) : float.MaxValue)
                .First();
            order.Add(best.Key);
            left.Remove(best.Key);
            at = best.Spot ?? at;
        }

        tickOrder.Clear();
        tickOrder.AddRange(order);
        log.Information("[Lists] Route order: {0}.", string.Join(", ", order));
    }
}
