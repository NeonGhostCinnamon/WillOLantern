using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Which FATEs you want: by kind, and one by one. Unwanted ones are neither listed nor chained into.
public sealed partial class MapSidebarWindow
{
    private static readonly (uint Icon, string Name)[] FateKindNames =
    {
        (60501, "Slay (hunting)"), (60502, "Boss"), (60503, "Pick up"), (60504, "Defend"), (60505, "Escort"),
    };

    private bool KindHidden(List<MapEntity> group)
    {
        // The special bosses stay listed whatever their kind.
        if (group[0].Category != EntityCategory.Fate || SpecialFates.Named(group[0].Name) != null)
            return false;

        var icon = LiveFate(group)?.MapIconId ?? dataManager.GetExcelSheet<Fate>().GetRowOrDefault(group[0].DataId)?.MapIcon ?? 0;
        return config.SkipFateKinds.Contains(icon);
    }

    private void DrawFateKindBoxes()
    {
        foreach (var (icon, name) in FateKindNames)
        {
            var on = !config.SkipFateKinds.Contains(icon);
            if (!ImGui.Checkbox($"{name}##kind{icon}", ref on))
                continue;

            if (on)
            {
                config.SkipFateKinds.Remove(icon);
            }
            else
            {
                config.SkipFateKinds.Add(icon);
                // Hidden ones come off the map too.
                selectedGroups.RemoveWhere(k => groupedEntities.TryGetValue(k, out var group) && KindHidden(group));
            }

            saveConfig();
            log.Information("[Fate] {0} FATEs {1}.", name, on ? "wanted" : "left out");
        }
    }

    private string FateKindSummary()
    {
        var wanted = FateKindNames.Where(k => !config.SkipFateKinds.Contains(k.Icon)).ToList();
        return wanted.Count == FateKindNames.Length ? "All kinds" : wanted.Count == 0 ? "No kinds" : $"{wanted.Count} of {FateKindNames.Length} kinds";
    }

    // Under the FATE list.
    private void DrawFateKindFilter()
    {
        ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X, 160f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale));
        if (!Chevrons.BeginCombo("##fatekinds", FateKindSummary()))
            return;

        DrawFateKindBoxes();
        ImGui.EndCombo();
    }

    // In the Lantern window: kinds, then each FATE by name, ticked for "do it".
    private void DrawFateChoices()
    {
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (!Chevrons.BeginCombo("##fatechoices", config.SkipFateNames.Count == 0 ? $"Doing: {FateKindSummary().ToLowerInvariant()}"
                : $"Doing: all but {config.SkipFateNames.Count}"))
        {
            Tip("Which kinds of FATE to do, and any to leave out.");
            return;
        }

        DrawFateKindBoxes();

        // Running ones first, then any you've left out that aren't up, so they can be taken back.
        var names = fateTable.Select(f => f.Name.TextValue).Where(n => n.Length > 0).Distinct().ToList();
        var others = config.SkipFateNames.Where(n => !names.Contains(n)).ToList();
        if (names.Count + others.Count > 0)
            ImGui.Separator();

        foreach (var name in names.Concat(others))
        {
            var doing = !config.SkipFateNames.Contains(name);
            if (!ImGui.Checkbox($"{name}##do{name}", ref doing))
                continue;

            if (doing)
                config.SkipFateNames.Remove(name);
            else
                config.SkipFateNames.Add(name);
            saveConfig();
            log.Information("[Fate] {0}: {1}.", name, doing ? "wanted" : "left out");
        }

        ImGui.EndCombo();
    }
}
