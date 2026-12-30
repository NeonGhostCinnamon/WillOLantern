using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace MapSidebar;

// People who take you somewhere else (chocobo keepers, ferry hands, lift and gate attendants), grouped in the NPC list.
public partial class MapSidebarWindow
{
    // A row of its own beside Vendors and Card players. Those people stay in All NPCs too.
    private void DrawTravelRow()
    {
        if (!config.GroupTravel)
            return;

        var groups = Sorted(EntityCategory.Npc, groupedEntities.Values
            .Where(g => g[0].Category == EntityCategory.Npc && TakesYouSomewhere(g))
            .Where(g => searchText.Length == 0 || Matches(g, searchText))).ToList();
        var count = groups.Count.ToString();
        var room = (int)Math.Ceiling(Math.Max((ImGui.GetFontSize() * 1.55f) - (ImGui.GetStyle().FramePadding.X * 2f), 0f)
            / Math.Max(ImGui.CalcTextSize(" ").X, 1f));
        var label = $"{new string(' ', room)}Travel###travelrow{(searchText.Length > 0 ? "-search" : string.Empty)}";
        if (Revealing && groups.Any(g => outlined.Contains(g[0].GroupKey)))
            ImGui.SetNextItemOpen(true);

        ImGui.PushStyleColor(ImGuiCol.Text, groups.Count == 0 ? Theme.Muted : Theme.Text);
        ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Theme.Text with { W = 0.08f });
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, Theme.Text with { W = 0.14f });
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        var open = Chevrons.Header(label, ImGuiTreeNodeFlags.None);
        DressRow(FontAwesomeIcon.Horse, count);
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(4);
        if (!open)
            return;

        // The same people are listed under All NPCs, so their boxes need ids of their own here.
        ImGui.PushID("travel");
        foreach (var group in groups)
            DrawEntry(group);
        ImGui.PopID();
    }

    private bool TakesYouSomewhere(List<MapEntity> group) => group.Any(e => NpcRoles.Travels(e.DataId, dataManager));
}
