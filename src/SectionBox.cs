using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace MapSidebar;

// A box round whatever a list has open, so it's plain where its own things end.
// Drawn when the next row comes, as only then is it known how far down it goes.
public sealed partial class MapSidebarWindow
{
    private (float X, float Indent, Vector2 HeaderMin, Vector2 HeaderMax)? sectionBox;

    private void OpenBox(float x, Vector2 headerMin, Vector2 headerMax)
    {
        var indent = 5f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        sectionBox = (x, indent, headerMin, headerMax);
        // The title is tinted, thinly, as it lies over the words already there.
        ImGui.GetWindowDrawList().AddRectFilled(headerMin, headerMax, ImGui.GetColorU32(Theme.Pink with { W = 0.16f }), indent);
        ImGui.Indent(indent);
        Narrow(indent);
    }

    // There's no indent for the right side, so what counts as the width is pulled in while the box is open: search
    // boxes, drop-downs and cards that fill it then stop short of the border.
    private static void Narrow(float by)
    {
        var window = ImGuiP.GetCurrentWindow();
        window.WorkRect.Max.X -= by;
        window.ContentRegionRect.Max.X -= by;
    }

    // Called before a row that isn't inside the open one, and at the end of the rows.
    private void CloseBox()
    {
        if (sectionBox is not { } box)
            return;

        sectionBox = null;
        ImGui.Unindent(box.Indent);
        Narrow(-box.Indent);
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var bottom = ImGui.GetCursorScreenPos().Y;
        var edge = Theme.Pink with { W = 0.55f };
        ImGui.GetWindowDrawList().AddRect(box.HeaderMin, new Vector2(box.HeaderMax.X, bottom), ImGui.GetColorU32(edge), box.Indent, ImDrawFlags.None, scale);
        ImGui.Dummy(new Vector2(0f, 6f * scale));
    }

    // A row further in than the open one's title and contents is one of its own.
    private bool InsideBox(float x) => sectionBox is { } box && x > box.X + box.Indent + 1f;
}
