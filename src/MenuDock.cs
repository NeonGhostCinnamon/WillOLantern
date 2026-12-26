using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace MapSidebar;

/// <summary>
/// Right-click menus open in the map's bottom right corner, out of the way of what's being changed,
/// or its top right when the Lantern window is sitting down there.
/// </summary>
internal static class MenuDock
{
    private static Vector2 mapMin, mapMax, panelMin, panelMax;
    private static int mapSeen = -2, panelSeen = -2;

    public static void Map(Vector2 min, Vector2 max) => (mapMin, mapMax, mapSeen) = (min, max, ImGui.GetFrameCount());

    // Called while the Lantern window is being drawn.
    public static void Lantern(Vector2 pos, Vector2 size) => (panelMin, panelMax, panelSeen) = (pos, pos + size, ImGui.GetFrameCount());

    /// <summary>Call right before a right-click menu is begun.</summary>
    public static void Next()
    {
        // With the map not up, the menu opens at the mouse as usual.
        var now = ImGui.GetFrameCount();
        if (now - mapSeen > 1)
            return;

        // Taken when it reaches into the corner a menu would fill.
        var reach = 200f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var taken = now - panelSeen <= 1 && panelMax.X > mapMax.X - reach && panelMax.Y > mapMax.Y - reach;
        var inset = 4f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowPos(new Vector2(mapMax.X - inset, taken ? mapMin.Y + inset : mapMax.Y - inset), ImGuiCond.Always,
            new Vector2(1f, taken ? 0f : 1f));
    }
}
