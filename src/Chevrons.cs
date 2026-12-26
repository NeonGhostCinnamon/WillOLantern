using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace MapSidebar;

/// <summary>
/// Headers, folds, menus and drop-downs with a chevron where ImGui draws a triangle. Each works like the ImGui call
/// it stands in for; the triangle is made see-through and a chevron drawn in its place, in the same colour.
/// </summary>
public static class Chevrons
{
    private const uint Rgb = 0x00FFFFFF;

    public static bool Header(string label, ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.None)
    {
        var (draw, first, at) = Start();
        var open = ImGui.CollapsingHeader(label, flags);
        Pop(draw, first, label);
        Swap(draw, first, at, ArrowBox(at));
        return open;
    }

    /// <summary>A heading with nothing to unfold: the same row, without the arrow.</summary>
    public static void Bare(string label, ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.None)
    {
        var (draw, first, at) = Start();
        ImGui.SetNextItemOpen(false);
        ImGui.CollapsingHeader(label, flags);
        Pop(draw, first, label);
        var ink = ImGui.GetColorU32(ImGuiCol.Text) & Rgb;
        var to = ArrowBox(at);
        for (var i = first; i < draw.VtxBuffer.Size; i++)
        {
            ref var vertex = ref draw.VtxBuffer.Ref(i);
            if ((vertex.Col & Rgb) == ink && vertex.Pos.X >= at.X - 1f && vertex.Pos.X <= to.X + 1f
                && vertex.Pos.Y >= at.Y - 1f && vertex.Pos.Y <= to.Y + 1f)
                vertex.Col &= Rgb;
        }
    }

    public static bool Tree(string label, ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.None)
    {
        var (draw, first, at) = Start();
        var open = ImGui.TreeNodeEx(label, flags);
        Swap(draw, first, at, ArrowBox(at));
        return open;
    }

    public static bool Menu(string label, bool enabled = true)
    {
        var (draw, first, at) = Start();
        var right = ImGui.GetWindowPos().X + ImGui.GetWindowSize().X;
        var line = ImGui.GetFontSize();
        var from = new Vector2(right - ImGui.GetStyle().WindowPadding.X - (line * 1.4f), at.Y - ImGui.GetStyle().ItemSpacing.Y);
        var open = ImGui.BeginMenu(label, enabled);
        Swap(draw, first, from, new Vector2(right, at.Y + line + ImGui.GetStyle().ItemSpacing.Y));
        return open;
    }

    public static bool BeginCombo(string label, string preview, ImGuiComboFlags flags = ImGuiComboFlags.None)
    {
        var (draw, first, at) = Start();
        var (from, to) = ButtonBox(at);
        var open = ImGui.BeginCombo(label, preview, flags);
        Swap(draw, first, from, to);
        return open;
    }

    public static bool Combo(string label, ref int value, string items)
    {
        var (draw, first, at) = Start();
        var (from, to) = ButtonBox(at);
        var changed = ImGui.Combo(label, ref value, items);
        // An open list is a window of its own; the arrow is on the one the box sits in.
        Swap(draw, first, from, to);
        return changed;
    }

    public static bool ArrowButton(string id, ImGuiDir way)
    {
        var (draw, first, at) = Start();
        var side = new Vector2(ImGui.GetFrameHeight());
        var clicked = ImGui.ArrowButton(id, way);
        Swap(draw, first, at, at + side, way == ImGuiDir.Left);
        return clicked;
    }

    // "Ready" counts after the dot in a header are written in gold, so they're seen with the list closed.
    private static void Pop(ImDrawListPtr draw, int first, string label)
    {
        var id = label.IndexOf("##", StringComparison.Ordinal);
        var shown = id < 0 ? label : label[..id];
        var dot = shown.LastIndexOf('\u00b7');
        if (dot < 0 || !(shown.Contains("ready", StringComparison.Ordinal) || shown.TrimStart().StartsWith("Timers", StringComparison.Ordinal)))
            return;

        var letters = 0;
        foreach (var letter in shown[(dot + 1)..])
            letters += letter == ' ' ? 0 : 1;

        // Four corners to a letter, and the header's words are the last thing it draws in the text colour.
        var ink = ImGui.GetColorU32(ImGuiCol.Text) & Rgb;
        var gold = ImGui.GetColorU32(new Vector4(1f, 0.84f, 0.30f, 1f)) & Rgb;
        var left = letters * 4;
        for (var i = draw.VtxBuffer.Size - 1; i >= first && left > 0; i--)
        {
            ref var vertex = ref draw.VtxBuffer.Ref(i);
            if ((vertex.Col & Rgb) != ink)
                continue;

            vertex.Col = (vertex.Col & ~Rgb) | gold;
            left--;
        }
    }

    private static (ImDrawListPtr Draw, int First, Vector2 At) Start()
    {
        var draw = ImGui.GetWindowDrawList();
        return (draw, draw.VtxBuffer.Size, ImGui.GetCursorScreenPos());
    }

    // Where a fold's arrow sits: just inside its left edge.
    private static Vector2 ArrowBox(Vector2 at) =>
        at + new Vector2(ImGui.GetStyle().FramePadding.X + ImGui.GetFontSize() + 1f, ImGui.GetFrameHeight() + 1f);

    // The square button at the right end of a drop-down.
    private static (Vector2 From, Vector2 To) ButtonBox(Vector2 at)
    {
        var width = ImGui.CalcItemWidth();
        var high = ImGui.GetFrameHeight();
        return (at + new Vector2(width - high, 0f), at + new Vector2(width, high));
    }

    private static void Swap(ImDrawListPtr draw, int first, Vector2 from, Vector2 to, bool left = false)
    {
        var ink = ImGui.GetColorU32(ImGuiCol.Text) & Rgb;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        uint colour = 0;
        for (var i = first; i < draw.VtxBuffer.Size; i++)
        {
            ref var vertex = ref draw.VtxBuffer.Ref(i);
            if ((vertex.Col & Rgb) != ink || vertex.Pos.X < from.X - 1f || vertex.Pos.X > to.X + 1f
                || vertex.Pos.Y < from.Y - 1f || vertex.Pos.Y > to.Y + 1f)
                continue;

            if ((vertex.Col >> 24) > (colour >> 24))
                colour = vertex.Col;
            min = Vector2.Min(min, vertex.Pos);
            max = Vector2.Max(max, vertex.Pos);
            vertex.Col &= Rgb;
        }

        if (colour == 0)
            return;

        // A triangle pointing down is wider than it is tall; one pointing sideways is taller than wide.
        var size = max - min;
        var middle = (min + max) / 2f;
        var reach = ImGui.GetFontSize() * 0.26f;
        var (a, b, c) = size.X > size.Y
            ? (new Vector2(-reach, -reach / 2f), new Vector2(0f, reach / 2f), new Vector2(reach, -reach / 2f))
            : (new Vector2(-reach / 2f, -reach), new Vector2(reach / 2f, 0f), new Vector2(-reach / 2f, reach));
        if (left)
            (a, b, c) = (a with { X = -a.X }, b with { X = -b.X }, c with { X = -c.X });

        var thick = Math.Max(1.8f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale, 1.5f);
        draw.PathLineTo(middle + a);
        draw.PathLineTo(middle + b);
        draw.PathLineTo(middle + c);
        draw.PathStroke(colour, ImDrawFlags.None, thick);
    }
}
