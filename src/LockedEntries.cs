using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// FATEs, card players and shops you haven't unlocked: kept in their list, in a group of their own that says how.
public partial class MapSidebarWindow
{
    private readonly Dictionary<string, string> lockNotes = new();

    private static bool CanLock(EntityCategory category) =>
        category is EntityCategory.Fate or EntityCategory.CardPlayer or EntityCategory.Vendor;

    // How to unlock this entry, or empty when it already is.
    private string LockNote(List<MapEntity> group)
    {
        var key = group[0].GroupKey;
        if (lockNotes.TryGetValue(key, out var known))
            return known;

        var notes = group.Select(Needed).ToList();
        return lockNotes[key] = notes.All(n => n.Length > 0) ? notes[0] : string.Empty;
    }

    private string Needed(MapEntity e)
    {
        switch (e.Category)
        {
            case EntityCategory.Fate:
                return dataManager.GetExcelSheet<Fate>().GetRowOrDefault(e.DataId) is { } fate
                    ? Unmet(new[] { fate.RequiredQuest.RowId }, false) : string.Empty;
            case EntityCategory.CardPlayer:
                var card = NpcRoles.Of(e.DataId, dataManager).CardPlayer;
                return card != 0 && dataManager.GetExcelSheet<TripleTriad>().GetRowOrDefault(card) is { } match
                    ? Unmet(match.PreviousQuest.Select(q => q.RowId), match.PreviousQuestJoin == 2) : string.Empty;
            case EntityCategory.Vendor:
                // Locked only when every one of their shops is.
                var shops = NpcRoles.ShopQuests(e.DataId, dataManager);
                return shops.Count > 0 && shops.All(q => q != 0 && !QuestManager.IsQuestComplete(q))
                    ? Unmet(shops.Distinct(), true) : string.Empty;
            default:
                return string.Empty;
        }
    }

    // What is still to do: every one of these quests, or any one of them.
    private string Unmet(IEnumerable<uint> quests, bool any)
    {
        var all = quests.Where(q => q != 0).ToList();
        var left = all.Where(q => !QuestManager.IsQuestComplete(q)).ToList();
        if (left.Count == 0 || (any && left.Count < all.Count))
            return string.Empty;

        var said = left.Take(3).Select(HowToGet).ToList();
        return $"Finish {string.Join(any ? " or " : " and ", said)}{(left.Count > 3 ? $" (and {left.Count - 3} more)" : string.Empty)}.";
    }

    private string HowToGet(uint id)
    {
        if (dataManager.GetExcelSheet<Quest>().GetRowOrDefault(id) is not { } quest)
            return "a quest";

        var giver = dataManager.GetExcelSheet<ENpcResident>().GetRowOrDefault(quest.IssuerStart.RowId)?.Singular.ExtractText();
        var place = quest.IssuerLocation.ValueNullable?.Territory.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText();
        var level = quest.ClassJobLevel.FirstOrDefault();
        var from = string.IsNullOrEmpty(giver) ? string.Empty
            : $" from {giver}{(string.IsNullOrEmpty(place) ? string.Empty : $" in {place}")}";
        return $"\"{quest.Name.ExtractText()}\" (Lv {level}{from})";
    }

    private void DrawLockedTier(EntityCategory category, List<List<MapEntity>> groups)
    {
        if (groups.Count == 0)
            return;

        var flags = searchText.Length > 0 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
        if (Revealing && groups.Any(g => outlined.Contains(g[0].GroupKey)))
            ImGui.SetNextItemOpen(true);
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.AccentText);
        var open = Chevrons.Tree($"Not unlocked ({groups.Count})###locked{category}{(searchText.Length > 0 ? "-search" : string.Empty)}", flags);
        ImGui.PopStyleColor();
        if (!open)
            return;

        foreach (var group in groups)
        {
            DrawEntry(group);
            Theme.Wrapped(LockNote(group), Theme.Muted);
        }

        ImGui.TreePop();
    }
}
