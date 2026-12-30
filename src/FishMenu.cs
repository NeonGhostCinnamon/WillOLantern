using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel;
using Lumina.Excel.Sheets;

using FontAwesomeIcon = Dalamud.Interface.FontAwesomeIcon;

namespace MapSidebar;

// What right-clicking a fish offers: more about it, fishing for it, and getting its bait.
public sealed partial class MapSidebarWindow
{
    private sealed record Vendor(string Name, uint Territory, Vector3 Position);

    // The fish shown in its own window, the list entry it was picked in, and whether its bait is being bought.
    private (uint Item, string Key)? fishInfo;
    private bool fishBuying;
    private readonly Dictionary<uint, List<Vendor>> vendors = new();
    private readonly Dictionary<uint, List<string>> otherSources = new();

    private static uint BaitOf(uint fishItem) =>
        FishTips.Of(fishItem) is { } tip ? tip.Mooch > 0 ? tip.Mooch : tip.Bait : 0;

    private void DrawFishContext(List<MapEntity> group, string key, uint item)
    {
        MenuDock.Next();
        if (!ImGui.BeginPopupContextItem($"##fishmenu{key}{item}"))
            return;

        using var plain = Fonts.Plain();

        MenuTitle($"Fish: {ItemName(item)}");
        var bait = BaitOf(item);
        if (!Manual)
        {
            MenuPart("Do");
            if (MenuRow(FontAwesomeIcon.Fish, "Fish for this"))
                FishFor(group, key, item);
            if (bait > 0 && MenuRow(FontAwesomeIcon.ShoppingBag, $"{(SoldForGil(bait) ? "Buy" : "Get")} {ItemName(bait)}"))
            {
                (fishInfo, fishBuying) = ((item, key), true);
                GoToVendorHere(bait);
            }
        }

        MenuPart("Appearance");
        if (MenuRow(FontAwesomeIcon.InfoCircle, "More info"))
            (fishInfo, fishBuying) = ((item, key), false);

        plain?.Dispose();
        Hint.MenuRow();
        ImGui.EndPopup();
    }

    private void FishFor(List<MapEntity> group, string key, uint item)
    {
        var here = objectTable.LocalPlayer?.Position ?? default;
        var spot = group.Where(e => e.HasPosition).OrderBy(e => Vector3.DistanceSquared(e.World, here)).FirstOrDefault();
        if (spot == null)
        {
            navStatus = "That spot has no known position.";
            return;
        }

        StartFish(spot, new List<uint> { item }, wants.TryGetValue(key, out var want) ? want.Amount : config.GatherAmount);
    }

    private readonly Dictionary<uint, bool> forGil = new();

    // Quick enough to ask while the menu is open; finding where the sellers stand is left for when it's wanted.
    private bool SoldForGil(uint item)
    {
        if (!forGil.TryGetValue(item, out var sold))
        {
            forGil[item] = sold = dataManager.GetSubrowExcelSheet<GilShopItem>()
                .Any(shop => shop.Any(slot => slot.Item.RowId == item));
        }

        return sold;
    }

    private Dictionary<uint, (uint Territory, Vector3 At)>? npcSpots;
    private System.Threading.Tasks.Task<Dictionary<uint, (uint Territory, Vector3 At)>>? npcSpotsRead;

    // Where every NPC of the towns and field zones stands. Once it's read, vendors are looked up afresh.
    private void ReadNpcSpots()
    {
        if (npcSpots != null)
            return;

        if (npcSpotsRead == null)
        {
            var maps = dataManager.GetExcelSheet<TerritoryType>()
                .Where(t => t.TerritoryIntendedUse.RowId is 0 or 1)
                .Select(t => (Id: t.RowId, Bg: t.Bg.ExtractText()))
                .ToList();
            npcSpotsRead = System.Threading.Tasks.Task.Run(() =>
            {
                var spots = new Dictionary<uint, (uint, Vector3)>();
                foreach (var (territory, bg) in maps)
                {
                    var cut = bg.IndexOf("/level/", StringComparison.Ordinal);
                    if (cut < 0)
                        continue;

                    var file = dataManager.GetFile<LgbFile>($"bg/{bg[..cut]}/level/planevent.lgb");
                    if (file == null)
                        continue;

                    foreach (var o in file.Layers.SelectMany(l => l.InstanceObjects))
                    {
                        if (o.AssetType == LayerEntryType.EventNPC && o.Object is LayerCommon.ENPCInstanceObject npc)
                        {
                            var at = o.Transform.Translation;
                            spots.TryAdd(npc.ParentData.ParentData.BaseId, (territory, new Vector3(at.X, at.Y, at.Z)));
                        }
                    }
                }

                return spots;
            });
        }

        if (!npcSpotsRead.IsCompleted)
            return;

        npcSpots = npcSpotsRead.IsCompletedSuccessfully ? npcSpotsRead.Result : new();
        vendors.Clear();
        fashionSources.Clear();
        log.Information("[Lists] Read where {0} NPCs stand.", npcSpots.Count);
    }

    // Who sells something for gil, and where they stand; looked up once.
    private List<Vendor> VendorsOf(uint item)
    {
        ReadNpcSpots();
        if (vendors.TryGetValue(item, out var found))
            return found;

        var shops = new HashSet<uint>();
        foreach (var shop in dataManager.GetSubrowExcelSheet<GilShopItem>())
        {
            if (shop.Any(slot => slot.Item.RowId == item))
                shops.Add(shop.RowId);
        }

        found = new List<Vendor>();
        if (shops.Count > 0)
        {
            var bases = dataManager.GetExcelSheet<ENpcBase>();
            var names = dataManager.GetExcelSheet<ENpcResident>();
            var sells = new Dictionary<uint, bool>();

            // A shop is listed on the NPC, or sits behind a menu or a locked-until check.
            bool Leads(RowRef entry, int depth)
            {
                if (entry.RowId == 0 || depth > 3)
                    return false;
                if (entry.Is<GilShop>())
                    return shops.Contains(entry.RowId);
                if (entry.Is<TopicSelect>())
                {
                    return dataManager.GetExcelSheet<TopicSelect>().GetRowOrDefault(entry.RowId) is { } menu
                        && menu.Shop.Any(s => Leads(s, depth + 1));
                }

                return entry.Is<PreHandler>() && dataManager.GetExcelSheet<PreHandler>().GetRowOrDefault(entry.RowId) is { } gate
                    && Leads(gate.Target, depth + 1);
            }

            foreach (var level in dataManager.GetExcelSheet<Level>().Where(l => l.Type == 8 && l.Territory.RowId != 0))
            {
                var id = level.Object.RowId;
                if (!sells.TryGetValue(id, out var has))
                    sells[id] = has = bases.GetRowOrDefault(id) is { } npc && npc.ENpcData.Any(e => Leads(e, 0));
                var name = has ? names.GetRowOrDefault(id)?.Singular.ExtractText() : null;
                if (!string.IsNullOrWhiteSpace(name) && !found.Any(v => v.Name == name && v.Territory == level.Territory.RowId))
                    found.Add(new Vendor(name, level.Territory.RowId, new Vector3(level.X, level.Y, level.Z)));
            }

            foreach (var (id, spot) in npcSpots ?? new())
            {
                if (!sells.TryGetValue(id, out var has))
                    sells[id] = has = bases.GetRowOrDefault(id) is { } npc && npc.ENpcData.Any(e => Leads(e, 0));
                var name = has ? names.GetRowOrDefault(id)?.Singular.ExtractText() : null;
                if (!string.IsNullOrWhiteSpace(name) && !found.Any(v => v.Name == name && v.Territory == spot.Territory))
                    found.Add(new Vendor(name, spot.Territory, spot.At));
            }
        }

        log.Information("[Lists] {0}: {1} vendors placed.", ItemName(item), found.Count);
        return vendors[item] = found;
    }

    // Moves to the closest seller in this zone; false when there is none here.
    private bool GoToVendorHere(uint item)
    {
        var here = objectTable.LocalPlayer?.Position ?? default;
        var nearest = VendorsOf(item).Where(v => v.Territory == clientState.TerritoryType)
            .OrderBy(v => Vector3.DistanceSquared(v.Position, here)).FirstOrDefault();
        if (nearest == null)
            return false;

        GoTo(nearest);
        return true;
    }

    private void GoTo(Vendor vendor)
    {
        if (vendor.Territory != clientState.TerritoryType)
        {
            TravelTo($"{EntityCategory.Npc}|{vendor.Name}", vendor.Territory, TripAction.Move);
            return;
        }

        MoveTo(new List<MapEntity>
        {
            new() { Category = EntityCategory.Npc, Name = vendor.Name, DataId = 0, World = vendor.Position },
        });
    }

    // Ways to come by something besides a gil vendor; looked up once.
    private List<string> OtherSources(uint item)
    {
        if (otherSources.TryGetValue(item, out var found))
            return found;

        found = new List<string>();
        foreach (var recipe in dataManager.GetExcelSheet<Recipe>().Where(r => r.ItemResult.RowId == item))
        {
            found.Add($"Crafted by {recipe.CraftType.ValueNullable?.Name.ExtractText() ?? "a crafter"}, "
                + $"recipe level {recipe.RecipeLevelTable.ValueNullable?.ClassJobLevel ?? 0}.");
        }

        foreach (var shop in dataManager.GetExcelSheet<SpecialShop>())
        {
            foreach (var slot in shop.Item)
            {
                if (!slot.ReceiveItems.Any(r => r.Item.RowId == item))
                    continue;

                var cost = string.Join(" + ", slot.ItemCosts.Where(c => c.ItemCost.RowId != 0 && c.CurrencyCost > 0)
                    .Select(c => $"{c.CurrencyCost} {ItemName(c.ItemCost.RowId)}"));
                var named = shop.Name.ExtractText();
                found.Add($"Exchange{(named.Length > 0 ? $" ({named})" : string.Empty)}{(cost.Length > 0 ? $" for {cost}" : string.Empty)}.");
            }
        }

        var zones = Elsewhere(item);
        if (zones != "No known source.")
            found.Add($"{zones} (dropped, gathered or caught).");
        if (dataManager.GetExcelSheet<Item>().GetRowOrDefault(item) is { IsUntradable: false } row && row.ItemSearchCategory.RowId != 0)
            found.Add("Sold on the market board.");
        if (found.Count == 0)
            found.Add("The game files list no other way to get it.");

        return otherSources[item] = found.Distinct().Take(12).ToList();
    }

    private void DrawFishWindow()
    {
        if (fishInfo is not { } shown)
            return;

        var open = true;
        using var theme = Theme.Scope();
        ImGui.SetNextWindowSize(new Vector2(360f, 400f) * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Fish##MapFishInfo", ref open))
        {
            Seasons.Decorate();
            var item = shown.Item;
            ImGui.TextColored(Theme.AccentText, $"{LevelTag(item)}{ItemName(item)}");
            var tip = FishTips.Of(item);
            var bait = BaitOf(item);
            if (tip == null)
            {
                Theme.Wrapped("No bite or bait info.", Theme.Muted);
            }
            else if (!fishBuying)
            {
                var size = tip.Tug switch { "weak" => "Small", "strong" => "Medium", "legendary" => "Large", _ => "Unknown size" };
                Theme.Wrapped($"Size: {size}{(tip.Hookset.Length > 0 ? $", {tip.Hookset}" : string.Empty)}", Theme.Text);
                if (tip.Window.Length == 2)
                    Theme.Wrapped($"Time: {tip.Window[0]}-{tip.Window[1]} Eorzea time", Theme.Text);
                if (tip.Weather.Length > 0)
                    Theme.Wrapped($"Weather: {WeatherNames(tip.Weather)}", Theme.Text);
                if (tip.WeatherBefore.Length > 0)
                    Theme.Wrapped($"Weather before: {WeatherNames(tip.WeatherBefore)}", Theme.Text);
                if (tip.Intuition > 0)
                    Theme.Wrapped($"Needs Fisher's Intuition ({tip.Intuition}s).", Theme.Text);
                if (groupedEntities.TryGetValue(shown.Key, out var group))
                    Theme.Wrapped($"Spot: {group[0].Name}", Theme.Text);
            }

            if (bait > 0)
            {
                ImGui.Separator();
                var have = SessionStats.Carried(bait);
                Theme.Wrapped($"{(tip!.Mooch > 0 ? "Mooch" : "Bait")}: {ItemName(bait)} ({(have > 0 ? $"you have {have}" : "you have none")})",
                    have > 0 ? Theme.Text : new Vector4(1f, 0.45f, 0.45f, 1f));

                var sellers = VendorsOf(bait);
                if (sellers.Count > 0)
                {
                    Theme.Wrapped("Sold by:", Theme.Muted);
                    var here = clientState.TerritoryType;
                    foreach (var vendor in sellers.OrderBy(v => v.Territory != here).ThenBy(v => ZoneName(v.Territory)).Take(20))
                    {
                        // Without automation: a walk to the ones here, and no teleporting.
                        if (!Manual || vendor.Territory == here)
                        {
                            if (Theme.SmallButton($"{(vendor.Territory == here ? "Go" : "Teleport")}##{vendor.Name}{vendor.Territory}"))
                                GoTo(vendor);
                            ImGui.SameLine();
                        }
                        Theme.Wrapped($"{vendor.Name}, {ZoneName(vendor.Territory)}", Theme.Text);
                    }
                }
                else
                {
                    Theme.Wrapped("No vendor sells it for gil. Other ways:", Theme.Muted);
                    foreach (var line in OtherSources(bait))
                        Theme.Wrapped(line, Theme.Text);
                }
            }

            if (groupedEntities.TryGetValue(shown.Key, out var spots) && Theme.Button("Fish for this"))
                FishFor(spots, shown.Key, item);
            if (navStatus.Length > 0)
                Theme.Wrapped(navStatus, Theme.Muted);
        }

        ImGui.End();
        if (!open)
            fishInfo = null;
    }
}
