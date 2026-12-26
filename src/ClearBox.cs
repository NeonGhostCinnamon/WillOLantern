using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace MapSidebar;

internal static partial class Theme
{
    /// <summary>An x inside the right end of the box just drawn, shown while there's something to clear. True when pressed.</summary>
    public static bool ClearBox(ref string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        var (from, to) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        var side = to.Y - from.Y;
        // Laid over the box, which has to let it take the click.
        ImGui.SetItemAllowOverlap();
        ImGui.SameLine(0f, 0f);
        ImGui.SetCursorScreenPos(new System.Numerics.Vector2(to.X - side, from.Y));
        var pressed = ImGui.InvisibleButton($"##clear{from.Y}_{from.X}", new System.Numerics.Vector2(side));
        var colour = ImGui.GetColorU32(ImGui.IsItemHovered() ? AccentText : Muted);
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
        {
            var mark = FontAwesomeIcon.Times.ToIconString();
            var size = ImGui.CalcTextSize(mark);
            ImGui.GetWindowDrawList().AddText(new System.Numerics.Vector2(to.X - side, from.Y) + ((new System.Numerics.Vector2(side) - size) / 2f), colour, mark);
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Clear");
        if (pressed)
            text = string.Empty;
        return pressed;
    }
}
