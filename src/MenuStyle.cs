using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace MapSidebar;

// One look for every right-click menu: what was clicked, what you can do, keeping and copying, how it looks,
// and anything that stops or removes at the bottom in red.
public sealed partial class MapSidebarWindow
{
    private static readonly Vector4 MenuRed = new(1f, 0.55f, 0.55f, 1f);

    private static void MenuTitle(string text)
    {
        ImGui.TextColored(Theme.AccentText, text);
        ImGui.Separator();
    }

    private static void MenuPart(string label)
    {
        ImGui.Spacing();
        ImGui.TextColored(Theme.Muted, label);
    }

    private static bool MenuRow(FontAwesomeIcon icon, string label, bool enabled = true, bool selected = false, bool danger = false)
    {
        var (draw, at) = (ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos());
        if (danger)
            ImGui.PushStyleColor(ImGuiCol.Text, MenuRed);
        var picked = ImGui.MenuItem(IconRoom() + label, string.Empty, selected, enabled);
        if (danger)
            ImGui.PopStyleColor();
        RowMark(draw, at, icon, enabled ? danger ? MenuRed : Theme.AccentText : Theme.Muted);
        return picked;
    }

    // A row that opens more to the side; EndMenu when true, as usual.
    private static bool MenuSub(FontAwesomeIcon icon, string label)
    {
        var (draw, at) = (ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos());
        var open = Chevrons.Menu(IconRoom() + label);
        RowMark(draw, at, icon, Theme.AccentText);
        return open;
    }

    private static string IconRoom() =>
        new(' ', (int)MathF.Ceiling(ImGui.GetFontSize() * 1.5f / Math.Max(ImGui.CalcTextSize(" ").X, 1f)));

    private static void RowMark(ImDrawListPtr draw, Vector2 at, FontAwesomeIcon icon, Vector4 colour)
    {
        var line = ImGui.GetFontSize();
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
        {
            var mark = icon.ToIconString();
            var size = ImGui.CalcTextSize(mark);
            draw.AddText(at + new Vector2(Math.Max((line * 1.2f) - size.X, 0f) / 2f, (line - size.Y) / 2f), ImGui.GetColorU32(colour), mark);
        }
    }
}
