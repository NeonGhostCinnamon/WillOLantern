using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// The quests waiting to be picked up in this zone, as the game itself lists them for its map.
public sealed partial class MapSidebarWindow
{
    private sealed record OpenQuest(uint Row, string Name, int Level, Vector3 At);

    private List<OpenQuest> quests = new();
    private string questSearch = string.Empty;
    private (uint Zone, long Second) questsFor;

    // Read once a second: the header shows the count even while the list is closed.
    private unsafe void ReadQuests()
    {
        var zone = clientState.TerritoryType;
        var key = (zone, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (key == questsFor)
            return;
        questsFor = key;

        var found = new List<OpenQuest>();
        var map = FFXIVClientStructs.FFXIV.Client.Game.UI.Map.Instance();
        if (map != null)
        {
            foreach (var marker in map->UnacceptedQuestMarkers)
            {
                var name = marker.Label.ToString();
                if (name.Length == 0)
                    continue;

                foreach (var place in marker.MarkerData.AsSpan())
                {
                    if (place.TerritoryTypeId != zone)
                        continue;

                    // Quest rows start at 65536; the marker keeps only what's above that.
                    var row = marker.ObjectiveId < 65536 ? marker.ObjectiveId + 65536 : marker.ObjectiveId;
                    // The marker's own level is often 0; the quest's is the one to go by.
                    var needed = dataManager.GetExcelSheet<Quest>().GetRowOrDefault(row)?.ClassJobLevel[0] ?? marker.RecommendedLevel;
                    found.Add(new OpenQuest(row, name, needed, place.Position));
                    break;
                }
            }
        }

        quests = found;
    }

    private IEnumerable<OpenQuest> SortedQuests()
    {
        var shown = quests.Where(q => (searchText.Length == 0 || q.Name.Contains(searchText, StringComparison.OrdinalIgnoreCase))
            && (questSearch.Length == 0 || q.Name.Contains(questSearch, StringComparison.OrdinalIgnoreCase)));
        var player = objectTable.LocalPlayer?.Position ?? Vector3.Zero;
        return config.QuestSort switch
        {
            1 => shown.OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase),
            2 => shown.OrderBy(q => Vector3.DistanceSquared(q.At, player)),
            3 => shown.OrderByDescending(q => q.Level).ThenBy(q => q.Name),
            _ => shown.OrderBy(q => q.Level).ThenBy(q => q.Name),
        };
    }

    private void DrawQuestSection()
    {
        ReadQuests();
        var title = quests.Count > 0 ? $"Quests ({quests.Count})" : "Quests";
        if (!Header($"{title}###quests", "quest"))
            return;

        if (quests.Count == 0)
        {
            Theme.Wrapped("No quests to pick up here.", Theme.Muted);
            return;
        }

        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##questsearch", "Search quests...", ref questSearch, 128);
        Theme.ClearBox(ref questSearch);

        var sort = Math.Clamp(config.QuestSort, 0, 3);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (Chevrons.Combo("##questsort", ref sort, "Level, low first\0Name\0Nearest\0Level, high first\0"))
        {
            config.QuestSort = sort;
            saveConfig();
        }

        var listed = SortedQuests().ToList();
        if (listed.Count == 0)
            Theme.Wrapped("Nothing by that name.", Theme.Muted);
        foreach (var quest in listed)
            QuestCard(quest);
    }

    // A soft card for each quest: the name first, its level and kind under it, then go and do.
    private void QuestCard(OpenQuest quest)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var button = ImGui.GetFrameHeight() * 0.9f;
        var buttons = CanHandOff(quest.Row) ? (button * 2f) + (4f * scale) : button;
        var width = ImGui.GetContentRegionAvail().X;
        var pad = 8f * scale;
        var wrap = width - buttons - (pad * 3f);
        var line = ImGui.GetTextLineHeight();
        var kind = dataManager.GetExcelSheet<Quest>().GetRowOrDefault(quest.Row)?.JournalGenre.ValueNullable?.Name.ExtractText() ?? string.Empty;
        var under = kind.Length > 0 ? $"Level {quest.Level} \u00b7 {kind}" : $"Level {quest.Level}";
        var nameHigh = ImGui.CalcTextSize(quest.Name, false, wrap).Y;
        var high = nameHigh + ImGui.CalcTextSize(under, false, wrap).Y + (10f * scale);

        var at = ImGui.GetCursorScreenPos();
        var start = ImGui.GetCursorPos();
        ImGui.GetWindowDrawList().AddRectFilled(at, at + new Vector2(width, high), ImGui.GetColorU32(Theme.Field), 8f * scale);

        ImGui.SetCursorPos(start + new Vector2(pad, 5f * scale));
        ImGui.PushTextWrapPos(start.X + pad + wrap);
        ImGui.TextUnformatted(quest.Name);
        ImGui.SetCursorPosX(start.X + pad);
        ImGui.TextColored(Theme.Muted, under);
        ImGui.PopTextWrapPos();

        // The words are the right-click target, leaving the buttons their own clicks.
        ImGui.SetCursorPos(start);
        ImGui.InvisibleButton($"##questcard{quest.Row}", new Vector2(Math.Max(width - buttons - (pad * 2f), 1f), high));
        if (ImGui.IsItemHovered())
        {
            overlay.Pointed.Add(quest.At);
            Hint.Text("Right-click for details");
        }
        MenuDock.Next();
        if (ImGui.BeginPopupContextItem($"##questinfo{quest.Row}"))
        {
            using var plain = Fonts.Plain();
            DrawQuestInfo(quest);
            plain?.Dispose();
            Hint.MenuRow();
            ImGui.EndPopup();
        }

        ImGui.SetCursorPos(start + new Vector2(width - buttons - pad, (high - button) / 2f));
        if (Theme.AccentIcon($"##quest{quest.Row}", FontAwesomeIcon.MapMarkerAlt, Theme.Muted, Theme.AccentText, button))
            GoToQuest(quest);
        if (ImGui.IsItemHovered())
            Hint.Text("Go there");
        if (!Manual && CanHandOff(quest.Row))
        {
            ImGui.SameLine(0f, 4f * scale);
            if (Theme.AccentIcon($"##questdo{quest.Row}", FontAwesomeIcon.Play, Theme.Muted, Theme.AccentText, button))
                HandOffQuest(quest.Row, quest.Name);
            if (ImGui.IsItemHovered())
                Hint.Text($"Do it with {QuestDoer}");
        }

        ImGui.SetCursorPos(start);
        ImGui.Dummy(new Vector2(width, high));
    }

    private void GoToQuest(OpenQuest quest)
    {
        StopAll();
        WalkTo(quest.Name, quest.At);
    }

    private void DrawQuestInfo(OpenQuest quest)
    {
        ImGui.TextColored(Theme.AccentText, quest.Name);
        ImGui.TextUnformatted($"Level {quest.Level}");

        if (dataManager.GetExcelSheet<Quest>().GetRowOrDefault(quest.Row) is { } row)
        {
            void Line(string label, string value)
            {
                if (value.Length > 0)
                    ImGui.TextUnformatted($"{label}: {value}");
            }

            Line("Kind", row.JournalGenre.ValueNullable?.Name.ExtractText() ?? string.Empty);
            Line("Given by", dataManager.GetExcelSheet<ENpcResident>().GetRowOrDefault(row.IssuerStart.RowId)?.Singular.ExtractText() ?? string.Empty);
            Line("Classes", row.ClassJobCategory0.ValueNullable?.Name.ExtractText() ?? string.Empty);
            if (row.GilReward > 0)
                Line("Gil", $"{row.GilReward:N0}");

            var items = dataManager.GetExcelSheet<Item>();
            var rewards = row.Reward.Select(r => r.RowId).Concat(row.OptionalItemReward.Select(r => r.RowId))
                .Where(id => id > 0)
                .Select(id => items.GetRowOrDefault(id)?.Name.ExtractText())
                .Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
            if (rewards.Count > 0)
            {
                ImGui.TextUnformatted("Rewards:");
                foreach (var reward in rewards)
                    ImGui.BulletText(reward!);
            }

            Line("Follows", string.Join(", ", row.PreviousQuest.Where(q => q.RowId > 0)
                .Select(q => q.ValueNullable?.Name.ExtractText()).Where(n => !string.IsNullOrEmpty(n))));
        }

        ImGui.Separator();
        if (ImGui.MenuItem("Go there"))
            GoToQuest(quest);
        if (!Manual && CanHandOff(quest.Row) && ImGui.MenuItem($"Do with {QuestDoer}"))
            HandOffQuest(quest.Row, quest.Name);
    }
}
