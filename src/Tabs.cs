using System.Collections.Generic;
using Dalamud.Bindings.ImGui;

namespace MapSidebar;

// The row of tabs at the top of a settings menu.
public sealed partial class MapSidebarWindow
{
    private readonly Dictionary<string, int> menuTabs = new();

    // Draws the buttons and says which is chosen; the choice is kept for next time.
    private int TabRow(string id, params string[] names)
    {
        var chosen = System.Math.Clamp(menuTabs.GetValueOrDefault(id), 0, names.Length - 1);
        for (var i = 0; i < names.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine(0f, 4f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
            if (Theme.Button($"{names[i]}##tab{id}{i}", default, on: i == chosen))
                menuTabs[id] = chosen = i;
        }

        ImGui.Spacing();
        return chosen;
    }
}
