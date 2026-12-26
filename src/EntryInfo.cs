using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>One headed block of text in the "More info" window.</summary>
public sealed record InfoSection(string Title, List<string> Lines);

/// <summary>Gathers what the game files say about a list entry.</summary>
public static class EntryInfo
{
    public static List<InfoSection> For(IReadOnlyList<MapEntity> group, IDataManager data)
    {
        var sections = new List<InfoSection>();
        var ids = group.Select(e => e.DataId).Distinct().ToList();

        void Add(string title, IEnumerable<string?> lines)
        {
            var kept = lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l!).Distinct().ToList();
            if (kept.Count > 0)
                sections.Add(new InfoSection(title, kept));
        }

        var levels = group.Where(e => e.Level > 0).Select(e => e.Level).ToList();
        if (levels.Count > 0)
            Add("Level", new[] { levels.Min() == levels.Max() ? $"{levels.Min()}" : $"{levels.Min()} to {levels.Max()}" });

        switch (group[0].Category)
        {
            case EntityCategory.Npc:
            case EntityCategory.Vendor:
            case EntityCategory.CardPlayer:
            case EntityCategory.Repair:
                Npc(ids, data, Add);
                break;

            case EntityCategory.Monster:
            case EntityCategory.HuntMark:
                if (group[0].Rank.Length > 0)
                    Add("Hunt mark", new[] { $"Rank {group[0].Rank}" });
                var items = data.GetExcelSheet<Item>();
                var drops = ids.SelectMany(MonsterDrops.Of)
                    .Select(id => items.GetRowOrDefault(id)?.Name.ExtractText()).OrderBy(n => n).ToList();
                Add("Drops", drops.Count > 0 ? drops : new List<string?> { "None recorded." });
                break;

            case EntityCategory.Mining:
            case EntityCategory.Botany:
                Add("Items", NodeItems(ids, data));
                break;

            case EntityCategory.Fishing:
                var spots = data.GetExcelSheet<FishingSpot>();
                Add("Fish", ids.SelectMany(id => spots.GetRowOrDefault(id) is { } spot
                    ? spot.Item.Where(i => i.RowId != 0).Select(i => i.ValueNullable?.Name.ExtractText()).ToList()
                    : new List<string?>()));
                break;

            case EntityCategory.Fate:
                var fates = data.GetExcelSheet<Fate>();
                foreach (var id in ids.Take(1))
                {
                    if (fates.GetRowOrDefault(id) is not { } fate)
                        continue;

                    Add("Level range", new[] { $"{fate.ClassJobLevel} to {fate.ClassJobLevelMax}" });
                    Add("About", new[] { fate.Description.ExtractText() });
                }

                Add("Now", new[] { group[0].Active ? "Running." : "Not running." });
                break;
        }

        return sections;
    }

    private static void Npc(List<uint> ids, IDataManager data, Action<string, IEnumerable<string?>> add)
    {
        var residents = data.GetExcelSheet<ENpcResident>();
        add("Title", ids.Select(id => residents.GetRowOrDefault(id)?.Title.ExtractText()));

        var quests = data.GetExcelSheet<Quest>()
            .Where(q => ids.Contains(q.IssuerStart.RowId) && q.Name.ExtractText().Length > 0)
            .ToList();
        add("Quest giver", quests.Count > 0
            ? quests.OrderBy(q => q.ClassJobLevel[0])
                .Select(q => $"Lv {q.ClassJobLevel[0]} - {q.Name.ExtractText()}{(QuestManager.IsQuestComplete(q.RowId) ? " (done)" : string.Empty)}")
                .ToList()
            : new List<string> { "No, starts no quests." });

        var bases = data.GetExcelSheet<ENpcBase>();
        var roles = ids.Select(id => NpcRoles.Of(id, data)).ToList();
        var services = new List<string>();
        if (roles.Any(r => r.SellsForGil))
            services.Add("Sells items for gil");
        if (roles.Any(r => r.Exchanges))
            services.Add("Exchange shop");
        if (roles.Any(r => r.CardPlayer != 0))
            services.Add("Plays Triple Triad");

        foreach (var id in ids)
        {
            if (bases.GetRowOrDefault(id) is not { } npc)
                continue;

            foreach (var entry in npc.ENpcData.Where(d => d.RowId != 0))
            {
                if (entry.Is<Warp>())
                    services.Add("Transports you");
                else if (entry.Is<Quest>())
                    services.Add("Takes part in quests");
            }
        }

        add("Services", services);

        var cards = data.GetExcelSheet<TripleTriad>();
        var items = data.GetExcelSheet<Item>();
        foreach (var card in roles.Where(r => r.CardPlayer != 0).Select(r => r.CardPlayer).Distinct())
        {
            if (cards.GetRowOrDefault(card) is not { } match)
                continue;

            add("Match fee", new[] { $"{match.Fee} MGP" });
            add("Card rewards", match.ItemPossibleReward
                .Where(i => i.RowId != 0)
                .Select(i => items.GetRowOrDefault(i.RowId)?.Name.ExtractText()));
        }

        add("Sells", roles.SelectMany(r => r.Sells));
    }

    private static IEnumerable<string?> NodeItems(List<uint> baseIds, IDataManager data)
    {
        var bases = data.GetExcelSheet<GatheringPointBase>();
        var gathering = data.GetExcelSheet<GatheringItem>();
        var items = data.GetExcelSheet<Item>();
        foreach (var id in baseIds)
        {
            if (bases.GetRowOrDefault(id) is not { } node)
                continue;

            foreach (var slot in node.Item.Where(i => i.RowId != 0))
            {
                if (gathering.GetRowOrDefault(slot.RowId) is { } entry)
                    yield return items.GetRowOrDefault(entry.Item.RowId)?.Name.ExtractText();
            }
        }
    }
}
