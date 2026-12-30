using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace MapSidebar;

// The "Preview" box at the top of the menus that change how something looks: the thing itself, as it is now.
public sealed partial class MapSidebarWindow
{
    // A line of the Lantern window's words and one of its countdowns, on its background.
    private void PanelPreview(bool thisLine)
    {
        Looks.BeginPreview();
        var scale = ImGuiHelpers.GlobalScale;
        var pad = 8f * scale;
        var draw = ImGui.GetWindowDrawList();
        var style = thisLine ? config.PanelStyles.GetValueOrDefault(editing.Key) : null;
        var percent = (int)(config.StatusTextSize * (style?.Size ?? 100) / 100f);
        using (var face = Fonts.Push(style is { Font: not 0 } ? style.Font : config.StatusFont, percent))
        {
            var size = ImGui.GetFontSize() * (face == null ? percent / 100f : 1f);
            var words = thisLine ? editing.Label : "Lantern window";
            var high = (size * 2f) + (pad * 2f);
            var at = ImGui.GetCursorScreenPos();
            var wide = Looks.PreviewRoom;
            draw.AddRectFilled(at, at + new Vector2(wide, high), ImGui.GetColorU32(PanelBack),
                (config.Look("panel").Rounding ?? 4f) * scale);
            var edge = style?.EdgeOn == false ? 0f : style is { EdgeWidth: > 0f } ? style.EdgeWidth : config.TextEdgeWidth;
            Looks.Words(draw, ImGui.GetFont(), size, at + new Vector2(pad, pad),
                ImGui.GetColorU32(style?.Color ?? (thisLine ? editing.Color : PanelText)), words,
                ImGui.GetColorU32(style?.Edge ?? config.TextEdge ?? new Vector4(0f, 0f, 0f, 1f)), edge,
                style?.Weight ?? config.Look("panel").Weight ?? 0f);
            Looks.Words(draw, ImGui.GetFont(), size, at + new Vector2(pad, pad + size), ImGui.GetColorU32(PanelAccent), "1:27",
                ImGui.GetColorU32(config.TimerEdge ?? new Vector4(0f, 0f, 0f, 1f)), config.TimerEdgeWidth, config.Look("panel").Weight ?? 0f);
            ImGui.Dummy(new Vector2(wide, high));
        }

        Looks.EndPreview();
    }

    // A list's heading and one of its marks.
    private void ListPreview(string title, EntityCategory[] categories)
    {
        Looks.BeginPreview();
        var scale = ImGuiHelpers.GlobalScale;
        var draw = ImGui.GetWindowDrawList();
        var heading = config.ListHeadings.GetValueOrDefault(categories[0]) ?? new HeadingStyle();
        var wide = Looks.PreviewRoom;
        using (var face = Fonts.Push(heading.Font, heading.Percent))
        {
            var size = ImGui.GetFontSize() * (face == null ? heading.Percent / 100f : 1f);
            var at = ImGui.GetCursorScreenPos();
            var high = size + (8f * scale);
            draw.AddRectFilled(at, at + new Vector2(wide, high), ImGui.GetColorU32(heading.Box ?? ImGui.GetStyle().Colors[(int)ImGuiCol.Header]), 4f * scale);
            draw.AddText(ImGui.GetFont(), size, at + new Vector2(8f * scale, 4f * scale), ImGui.GetColorU32(heading.Text ?? Theme.AccentText), title);
            ImGui.Dummy(new Vector2(wide, high));
        }

        var colour = ColorFor(categories[0]);
        var row = ImGui.GetCursorScreenPos();
        var tall = 30f * scale;
        var sizes = ListSizeOf(categories[0]);
        var mark = 10f * scale * sizes.X / Math.Max(UsualIconSize(categories[0]), 0.01f);
        var middle = row + new Vector2(20f * scale, tall / 2f);
        var tint = ImGui.GetColorU32(colour);
        var icon = config.ListIcons.GetValueOrDefault(categories[0]) ?? Icons.Default(categories[0], string.Empty);
        if (!Icons.Draw(draw, middle, mark * 2.2f, icon, tint, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 1f)), 1f))
            draw.AddCircleFilled(middle, mark, tint);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize() * sizes.Y, middle + new Vector2(16f * scale, -ImGui.GetFontSize() * sizes.Y / 2f), tint, "A mark's name");
        ImGui.Dummy(new Vector2(wide, tall));
        Looks.EndPreview();
    }

    // The sky card itself, drawn a second time with nothing to click.
    private void SkyPreview()
    {
        if (!config.SkyCard)
            return;

        Looks.BeginPreview();
        DrawWhereAndWhen(true);
        Looks.EndPreview();
    }

    // The timers' rows, for when they aren't part of the card.
    private void StripPreview()
    {
        if (config.SkyCard && config.StripPlace is StripUnder or StripAbove)
        {
            SkyPreview();
            return;
        }

        Looks.BeginPreview();
        foreach (var (name, value) in StripRows())
        {
            ImGui.TextColored(config.StripNameColour ?? PanelText, name);
            ImGui.SameLine();
            ImGui.TextColored(config.StripValueColour ?? PanelAccent, value);
        }

        Looks.EndPreview();
    }

    // Your pixel self, standing still.
    private void SelfPreview()
    {
        if (objectTable.LocalPlayer == null)
            return;

        Looks.BeginPreview();
        var pixel = MathF.Max(MathF.Floor(3f * ImGuiHelpers.GlobalScale), 1f);
        var size = new Vector2(SelfWide, SelfHigh) * pixel;
        var at = ImGui.GetCursorScreenPos();
        DrawSelf(ImGui.GetWindowDrawList(), at, pixel, new SelfPose(SelfDoing.Stand, ImGui.GetTime(), 0f, false, false, false), false,
            ImGui.GetStyle().Alpha);
        ImGui.Dummy(size);
        Looks.EndPreview();
    }
}
