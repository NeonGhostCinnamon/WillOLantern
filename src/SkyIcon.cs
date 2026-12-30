using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace MapSidebar;

// The weather picture on the card: the shape it sits on, its size, colours and border.
public sealed partial class MapSidebarWindow
{
    private const string IconShapes = "The game's own\0Circle\0Rounded box\0Square\0Diamond\0Hexagon\0";

    // Plate behind, picture on it, colour over both, border round the lot.
    private void DrawWeatherIcon(ImDrawListPtr draw, Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap picture,
        Vector2 at, float side, float alpha, Func<Vector4, uint> colourOf)
    {
        var shape = Math.Clamp(config.CardIconShape, 0, 5);
        var white = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, alpha));
        var centre = at + new Vector2(side / 2f);
        if (shape > 0 && config.CardIconPlate is { } plate)
            Shape(draw, shape, at, side, colourOf(plate), 0f);
        else if (shape > 0)
            Shape(draw, shape, at, side, colourOf(new Vector4(0.16f, 0.14f, 0.30f, 0.85f)), 0f);

        // The game's picture is a round badge with a rim and empty corners. In a shape of your own it starts big
        // enough for the art to fill that shape, rim cut off; zoom out to see the whole badge again.
        var fill = shape switch { 1 => 1.3f, 2 => 1.65f, 3 => 1.75f, 4 => 1.3f, 5 => 1.45f, _ => 1f };
        var wide = side * fill * Math.Clamp(config.CardIconZoom, 50, 300) / 100f;
        if (wide <= side)
        {
            var half = new Vector2(wide / 2f);
            draw.AddImage(picture.Handle, centre - half, centre + half, Vector2.Zero, Vector2.One, white);
        }
        else
        {
            // Zoomed past its shape: only what's inside the shape shows.
            Cut(draw, picture, shape == 0 ? 1 : shape, at, side, wide, white);
        }

        if (config.CardIconTint is { } tint)
            Shape(draw, shape == 0 ? 1 : shape, at, side, colourOf(tint), 0f);
        if (config.CardIconBorder && config.Look("iconborder") is { StrokeWidth: > 0f } framed)
            Shape(draw, shape == 0 ? 1 : shape, at, side, colourOf(framed.Stroke ?? new Vector4(0f, 0f, 0f, 1f)),
                (config.CardIconBorderWidth + (framed.StrokeWidth.Value * 2f)) * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (config.CardIconBorder)
            Shape(draw, shape == 0 ? 1 : shape, at, side, colourOf(config.CardIconBorderColour ?? Theme.Pink),
                config.CardIconBorderWidth * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
    }

    // The middle of the picture, drawn `wide` across, cut to the shape.
    private static void Cut(ImDrawListPtr draw, Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap picture,
        int shape, Vector2 at, float side, float wide, uint colour)
    {
        var centre = at + new Vector2(side / 2f);
        Vector2 Uv(Vector2 point) => new Vector2(0.5f) + ((point - centre) / wide);
        var far = at + new Vector2(side);
        if (shape is 1 or 2 or 3)
        {
            var round = shape switch { 1 => side / 2f, 2 => side * 0.24f, _ => 0f };
            draw.AddImageRounded(picture.Handle, at, far, Uv(at), Uv(far), colour, round);
            return;
        }

        var points = new Vector2[shape == 4 ? 4 : 6];
        for (var i = 0; i < points.Length; i++)
        {
            var turn = (-MathF.PI / 2f) + (i * MathF.Tau / points.Length);
            points[i] = centre + (new Vector2(MathF.Cos(turn), MathF.Sin(turn)) * (side / 2f));
        }

        void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d) =>
            draw.AddImageQuad(picture.Handle, a, b, c, d, Uv(a), Uv(b), Uv(c), Uv(d), colour);

        if (points.Length == 4)
        {
            Quad(points[0], points[1], points[2], points[3]);
        }
        else
        {
            Quad(points[0], points[1], points[2], points[3]);
            Quad(points[3], points[4], points[5], points[0]);
        }
    }

    // Filled when the line is 0, otherwise just the edge.
    private static void Shape(ImDrawListPtr draw, int shape, Vector2 at, float side, uint colour, float line)
    {
        var far = at + new Vector2(side);
        if (shape is 2 or 3)
        {
            var round = shape == 2 ? side * 0.24f : 0f;
            if (line <= 0f)
                draw.AddRectFilled(at, far, colour, round);
            else
                draw.AddRect(at, far, colour, round, ImDrawFlags.None, line);
            return;
        }

        var centre = at + new Vector2(side / 2f);
        var corners = shape switch { 4 => 4, 5 => 6, _ => 32 };
        // A diamond and a hexagon both start at the top.
        var from = shape == 1 ? 0f : -MathF.PI / 2f;
        for (var i = 0; i < corners; i++)
        {
            var turn = from + (i * MathF.Tau / corners);
            draw.PathLineTo(centre + (new Vector2(MathF.Cos(turn), MathF.Sin(turn)) * (side / 2f)));
        }

        if (line <= 0f)
            draw.PathFillConvex(colour);
        else
            draw.PathStroke(colour, ImDrawFlags.Closed, line);
    }

    private void DrawIconOptions()
    {
        var width = ImGui.GetFontSize() * 9f;
        var tab = config.CardWeather ? TabRow("icon", "Shape", "Colour", "Border") : 0;
        var shape = Math.Clamp(config.CardIconShape, 0, 5);
        if (tab == 0)
        {
            Looks.Next = new() { Size = config.CardIconSize };
            var show = Looks.Section("Weather icon", "its shape and size", "dot", false, config.CardWeather, out var toggled);
            if (toggled)
            {
                config.CardWeather = show;
                saveConfig();
            }

            if (show)
            {
                ImGui.SetNextItemWidth(width);
                if (Chevrons.Combo("Shape##icon", ref shape, IconShapes))
                {
                    config.CardIconShape = shape;
                    saveConfig();
                }

                var zoom = config.CardIconZoom;
                if (Sliders.Int("Zoom in %##icon", ref zoom, 50, 300, "%d", width + ImGui.GetFrameHeight(), out var zoomed, 100))
                    config.CardIconZoom = zoom;
                if (zoomed)
                    saveConfig();

                var size = config.CardIconSize;
                if (Sliders.Int("Size %##icon", ref size, 50, 200, "%d", width + ImGui.GetFrameHeight(), out var sized, 100))
                    config.CardIconSize = size;
                if (sized)
                    saveConfig();
            }

            Looks.End();
        }
        else if (tab == 1)
        {
            // Unticked is none at all; ticked opens its colour.
            void Optional(string label, Vector4? value, Vector4 first, Action<Vector4?> set)
            {
                var on = value != null;
                if (ImGui.Checkbox($"{label}##icon{label}", ref on))
                {
                    set(on ? first : null);
                    saveConfig();
                }

                if (value is not { } colour)
                    return;
                ImGui.SameLine();
                if (Looks.Colour($"##iconcolour{label}", ref colour, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar))
                {
                    set(colour);
                    saveConfig();
                }
            }

            Looks.Next = new() { Colour = config.CardIconTint ?? config.CardIconPlate };
            Looks.Section("Icon colours", "over and behind the weather icon", "dot");
            Optional("Overlay colour", config.CardIconTint, Theme.Pink with { W = 0.35f }, v => config.CardIconTint = v);
            if (shape > 0)
            {
                var back = config.CardIconPlate ?? new Vector4(0.16f, 0.14f, 0.30f, 0.85f);
                if (Looks.Colour("Background##icon", ref back, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar))
                {
                    config.CardIconPlate = back;
                    saveConfig();
                }
            }

            Looks.End();
        }
        else
        {
            Looks.Next = new() { Colour = config.CardIconBorderColour ?? Theme.Pink, Thickness = config.CardIconBorderWidth };
            var border = Looks.Section("Icon border", "the line around the weather icon", "box", true, config.CardIconBorder, out var toggled);
            if (toggled)
            {
                config.CardIconBorder = border;
                saveConfig();
            }

            if (border)
            {
                var edge = config.CardIconBorderColour ?? Theme.Pink;
                if (Looks.Colour("Colour##iconborder", ref edge, ImGuiColorEditFlags.NoInputs))
                {
                    config.CardIconBorderColour = edge;
                    saveConfig();
                }

                var thick = config.CardIconBorderWidth;
                if (Sliders.Float("Thickness##iconedge", ref thick, 0.5f, 5f, "%.1f", width + ImGui.GetFrameHeight(), out var done, 1.5f))
                    config.CardIconBorderWidth = thick;
                if (done)
                    saveConfig();
            }

            Looks.End();
        }

        if (config.CardWeather && Theme.SmallButton("Usual appearance##icon"))
        {
            ResetWeatherIcon();
            saveConfig();
        }
    }

    private void ResetWeatherIcon()
    {
        (config.CardIconShape, config.CardIconSize, config.CardIconBorder, config.CardIconBorderWidth) = (0, 100, false, 1.5f);
        config.CardIconZoom = 100;
        config.CardIconTint = config.CardIconPlate = config.CardIconBorderColour = null;
    }
}
