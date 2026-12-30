using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>What an NPC sells and whether they play Triple Triad, from the game files.</summary>
public sealed record NpcRole(bool SellsForGil, bool Exchanges, List<string> Sells, uint CardPlayer, bool Repairs)
{
    public bool IsVendor => SellsForGil || Exchanges;
}

public static class NpcRoles
{
    private const uint RepairEntry = 720915;

    private static readonly Dictionary<uint, NpcRole> cache = new();

    private static readonly Dictionary<uint, List<uint>> locks = new();

    /// <summary>The quest each of an NPC's shops waits for, 0 for one that is open to anyone.</summary>
    public static List<uint> ShopQuests(uint id, IDataManager data)
    {
        if (locks.TryGetValue(id, out var known))
            return known;

        var found = new List<uint>();
        void Visit(RowRef entry, int depth, uint gate)
        {
            if (entry.RowId == 0 || depth > 3)
                return;

            if (entry.Is<GilShop>())
                found.Add(data.GetExcelSheet<GilShop>().GetRowOrDefault(entry.RowId)?.Quest.RowId is { } q and not 0 ? q : gate);
            else if (entry.Is<SpecialShop>())
                found.Add(data.GetExcelSheet<SpecialShop>().GetRowOrDefault(entry.RowId)?.Quest.RowId is { } q and not 0 ? q : gate);
            else if (entry.Is<FccShop>() || entry.Is<InclusionShop>())
                found.Add(gate);
            else if (entry.Is<TopicSelect>())
            {
                if (data.GetExcelSheet<TopicSelect>().GetRowOrDefault(entry.RowId) is { } menu)
                    foreach (var shop in menu.Shop)
                        Visit(shop, depth + 1, gate);
            }
            else if (entry.Is<PreHandler>())
            {
                if (data.GetExcelSheet<PreHandler>().GetRowOrDefault(entry.RowId) is { } held)
                    Visit(held.Target, depth + 1, held.UnlockQuest.RowId != 0 ? held.UnlockQuest.RowId : gate);
            }
        }

        if (data.GetExcelSheet<ENpcBase>().GetRowOrDefault(id) is { } npc)
            foreach (var entry in npc.ENpcData)
                Visit(entry, 0, 0);
        return locks[id] = found;
    }

    private static readonly Dictionary<uint, bool> travels = new();

    /// <summary>Whether they take you somewhere else: a warp or a chocobo porter, possibly behind a menu.</summary>
    public static bool Travels(uint id, IDataManager data)
    {
        if (travels.TryGetValue(id, out var known))
            return known;

        bool Visit(RowRef entry, int depth)
        {
            if (entry.RowId == 0 || depth > 3)
                return false;
            if (entry.Is<Warp>() || entry.Is<ChocoboTaxiStand>())
                return true;
            if (entry.Is<TopicSelect>())
                return data.GetExcelSheet<TopicSelect>().GetRowOrDefault(entry.RowId) is { } menu && menu.Shop.Any(s => Visit(s, depth + 1));
            return entry.Is<PreHandler>() && data.GetExcelSheet<PreHandler>().GetRowOrDefault(entry.RowId) is { } gate
                && Visit(gate.Target, depth + 1);
        }

        return travels[id] = data.GetExcelSheet<ENpcBase>().GetRowOrDefault(id) is { } npc && npc.ENpcData.Any(e => Visit(e, 0));
    }

    public static NpcRole Of(uint id, IDataManager data)
    {
        if (cache.TryGetValue(id, out var role))
            return role;

        var gil = false;
        var exchange = false;
        uint card = 0;
        var repairs = false;
        var sells = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        void Sell(uint itemId)
        {
            var name = itemId == 0 ? null : data.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.Name.ExtractText();
            if (!string.IsNullOrWhiteSpace(name))
                sells.Add(name);
        }

        // Shops are either listed on the NPC or sit behind a menu (TopicSelect) or a locked-until check (PreHandler).
        void Visit(RowRef entry, int depth)
        {
            if (entry.RowId == 0 || depth > 3)
                return;

            // The game gives every mender this same entry.
            if (entry.RowId == RepairEntry)
                repairs = true;

            if (entry.Is<GilShop>())
            {
                gil = true;
                if (data.GetSubrowExcelSheet<GilShopItem>().GetRowOrDefault(entry.RowId) is { } shop)
                {
                    foreach (var slot in shop)
                        Sell(slot.Item.RowId);
                }
            }
            else if (entry.Is<SpecialShop>())
            {
                exchange = true;
                if (data.GetExcelSheet<SpecialShop>().GetRowOrDefault(entry.RowId) is { } shop)
                {
                    foreach (var slot in shop.Item)
                    {
                        foreach (var received in slot.ReceiveItems)
                            Sell(received.Item.RowId);
                    }
                }
            }
            else if (entry.Is<FccShop>() || entry.Is<InclusionShop>())
            {
                exchange = true;
            }
            else if (entry.Is<TripleTriad>())
            {
                card = entry.RowId;
            }
            else if (entry.Is<TopicSelect>())
            {
                if (data.GetExcelSheet<TopicSelect>().GetRowOrDefault(entry.RowId) is { } menu)
                {
                    foreach (var shop in menu.Shop)
                        Visit(shop, depth + 1);
                }
            }
            else if (entry.Is<PreHandler>())
            {
                if (data.GetExcelSheet<PreHandler>().GetRowOrDefault(entry.RowId) is { } gate)
                    Visit(gate.Target, depth + 1);
            }
        }

        if (data.GetExcelSheet<ENpcBase>().GetRowOrDefault(id) is { } npc)
        {
            foreach (var entry in npc.ENpcData)
                Visit(entry, 0);
        }

        return cache[id] = new NpcRole(gil, exchange, sells.ToList(), card, repairs);
    }
}
