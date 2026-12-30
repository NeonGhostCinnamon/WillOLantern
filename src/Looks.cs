using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;

namespace MapSidebar;

// The colour row used wherever something's look is set: in Settings and in the right-click menus alike.
internal static class Looks
{
    private static readonly Vector4[] Quick =
    {
        new(1f, 0.52f, 0.72f, 1f), Vector4.One, new(0.44f, 0.82f, 0.55f, 1f), new(0.95f, 0.76f, 0.31f, 1f), new(0f, 0f, 0f, 1f),
    };

    /// <summary>The theme's card colour, apart from the background behind it; and the title bands.</summary>
    public static Vector4 Card => Theme.Glass;
    public static Vector4 CardHead => Theme.GlassHover;

    // The boxes still open, to draw their edges round what went in them.
    private static readonly Stack<(Vector2 Start, float Width)> open = new();
    private static readonly Stack<uint> boxes = new();
    private static readonly Dictionary<uint, float> heights = new();

    /// <summary>What the next box's picture is drawn with, so it changes as its settings do.</summary>
    public sealed class Preview
    {
        public int Size = 100;
        public Vector4? Colour;
        public Vector4? Stroke;
        public float StrokeWidth;
        public int Font;
        public float Weight;
        public float? Rounding;
        public float Thickness;
    }

    public static Preview? Next { get; set; }

    /// <summary>
    /// A box with a shaded title saying which part is being changed: a picture of it, its name and what it is.
    /// "picture" is sample words, "box" or "dot"; "edge" lights only the outline. Close with End.
    /// </summary>
    public static void Section(string name, string what, string picture, bool edge = false) => Head(name, what, picture, edge, null);

    /// <summary>The same with an on/off switch; true when it is on and its settings should follow. Close with End either way.</summary>
    public static bool Section(string name, string what, string picture, bool edge, bool on, out bool toggled)
    {
        toggled = Head(name, what, picture, edge, on);
        return toggled ? !on : on;
    }

    private static bool Head(string name, string what, string picture, bool edge, bool? on)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var pad = 8f * scale;
        var look = Next;
        Next = null;
        var card = Theme.CardInnerRight - ImGui.GetCursorScreenPos().X;
        var inCard = card > 0f && Theme.CardInnerRight <= ImGui.GetWindowPos().X + ImGui.GetWindowSize().X + 1f;
        var line = ImGui.GetTextLineHeight();
        var glyph = picture switch
        {
            "bell" => Dalamud.Interface.FontAwesomeIcon.Bell.ToIconString(),
            _ => null,
        };
        var words_ = picture != "box" && picture != "dot";

        // The picture, as big as what's in it.
        var size = new Vector2(40f * scale, 28f * scale);
        var percent = Math.Clamp(look?.Size ?? 100, 50, 250);
        var radius = 8f * scale;
        if (look != null && words_)
        {
            using var sized = Fonts.Push(look.Font, percent);
            var measured = ImGui.CalcTextSize(picture) * (sized == null ? percent / 100f : 1f);
            size = Vector2.Max(size, measured + (new Vector2(12f, 8f) * scale));
        }
        else if (look != null && picture == "dot")
        {
            radius = Math.Min(8f * scale * percent / 100f, 18f * scale);
            size = Vector2.Max(size, new Vector2((radius * 2f) + (14f * scale)));
        }

        // A card in Settings keeps its width and the description wraps; a menu grows to fit its words.
        var toggle = on == null ? 0f : (ImGui.GetFrameHeight() * 0.8f * 1.9f) + (12f * scale);
        var beside = pad + size.X + (10f * scale);
        var needed = Math.Max(ImGui.CalcTextSize(name).X, ImGui.CalcTextSize(what).X) + beside + pad + toggle;
        var width = inCard ? card : Math.Max(330f * scale, needed);
        var room = Math.Max(width - beside - pad - toggle, 40f * scale);
        var whatHigh = ImGui.CalcTextSize(what, false, room).Y;
        var high = Math.Max(Math.Max(line + whatHigh + (8f * scale), 40f * scale), size.Y + (10f * scale));
        ImGui.Dummy(new Vector2(0f, 3f * scale));
        var start = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        // The body's colour goes behind what's drawn next, at the height the box came to last time.
        var id = ImGui.GetID($"##box{name}");
        if (heights.TryGetValue(id, out var tall0) && tall0 > high)
            draw.AddRectFilled(start, start + new Vector2(width, tall0), ImGui.GetColorU32(Card), 8f * scale);
        boxes.Push(id);
        draw.AddRectFilled(start, start + new Vector2(width, high), ImGui.GetColorU32(CardHead), 8f * scale);

        var box = start + new Vector2(pad, (high - size.Y) / 2f);
        var middle = box + (size / 2f);
        draw.AddRectFilled(box, box + size, ImGui.GetColorU32(Theme.Field), 6f * scale);
        var lit = ImGui.GetColorU32(look?.Colour ?? Theme.Pink);
        var stroke = ImGui.GetColorU32(look?.Stroke ?? new Vector4(0f, 0f, 0f, 1f));
        var strokeWide = (look?.StrokeWidth ?? 0f) * scale;
        var thick = (look is { Thickness: > 0f } ? look.Thickness : 2.5f) * scale;
        if (picture == "box")
        {
            var half = new Vector2(12f * scale, 8f * scale);
            var round = Math.Min((look?.Rounding ?? 3f) * scale, half.Y);
            if (!edge)
                draw.AddRectFilled(middle - half, middle + half, lit, round);
            else
            {
                draw.AddRect(middle - half, middle + half, lit, round, ImDrawFlags.None, thick);
                if (strokeWide > 0f)
                {
                    var out_ = new Vector2((thick + strokeWide) / 2f);
                    draw.AddRect(middle - half - out_, middle + half + out_, stroke, round, ImDrawFlags.None, strokeWide);
                }
            }
        }
        else if (picture == "dot")
        {
            if (!edge)
                draw.AddCircleFilled(middle, radius, lit, 24);
            else
            {
                if (strokeWide > 0f)
                    draw.AddCircle(middle, radius, stroke, 24, thick + (strokeWide * 2f));
                draw.AddCircle(middle, radius, lit, 24, thick);
            }
        }
        else if (glyph != null)
        {
            using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
                draw.AddText(middle - (ImGui.CalcTextSize(glyph) / 2f), lit, glyph);
        }
        else if (look != null)
        {
            using var sized = Fonts.Push(look.Font, percent);
            var letters = ImGui.GetFontSize() * (sized == null ? percent / 100f : 1f);
            var at = middle - (ImGui.CalcTextSize(picture) * (letters / ImGui.GetFontSize()) / 2f);
            Words(draw, ImGui.GetFont(), letters, at, ImGui.GetColorU32(look.Colour ?? Vector4.One), picture, stroke,
                look.StrokeWidth, look.Weight);
        }
        else
        {
            var at = middle - (ImGui.CalcTextSize(picture) / 2f);
            if (edge)
            {
                for (var x = -1; x <= 1; x++)
                    for (var y = -1; y <= 1; y++)
                        if (x != 0 || y != 0)
                            draw.AddText(at + (new Vector2(x, y) * (1.5f * scale)), lit, picture);
            }

            draw.AddText(at, edge ? ImGui.GetColorU32(Theme.Field) : ImGui.GetColorU32(ImGuiCol.Text), picture);
        }

        var words = new Vector2(box.X + size.X + (10f * scale), start.Y + ((high - line - whatHigh) / 2f));
        draw.AddText(words, ImGui.GetColorU32(ImGuiCol.Text), name);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), words + new Vector2(0f, line), ImGui.GetColorU32(Theme.Muted), what, room);

        var pressed = false;
        if (on is { } value)
        {
            var tall = ImGui.GetFrameHeight() * 0.8f;
            var wide = tall * 1.9f;
            var at = start + new Vector2(width - wide - pad, (high - tall) / 2f);
            ImGui.SetCursorScreenPos(at);
            pressed = ImGui.InvisibleButton($"##section{name}", new Vector2(wide, tall));
            if (ImGui.IsItemHovered())
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            draw.AddRectFilled(at, at + new Vector2(wide, tall), ImGui.GetColorU32(value ? Theme.Pink : Theme.Field), tall / 2f);
            draw.AddRect(at, at + new Vector2(wide, tall), ImGui.GetColorU32(value ? Theme.Outline : Theme.Border), tall / 2f);
            var knob = new Vector2(value ? at.X + wide - (tall / 2f) : at.X + (tall / 2f), at.Y + (tall / 2f));
            draw.AddCircleFilled(knob, (tall / 2f) - (3f * scale), ImGui.GetColorU32(value ? Theme.OnPink : Theme.Text), 20);
        }

        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, high));
        open.Push((start, width));
        ImGui.Indent(pad);
        return pressed;
    }

    /// <summary>Text with its stroke behind it, and heavier when given a thickness.</summary>
    public static void Words(ImDrawListPtr draw, ImFontPtr font, float size, Vector2 at, uint colour, string text,
        uint stroke, float width, float weight, float wrap = 0f)
    {
        var scale = ImGuiHelpers.GlobalScale;
        if (width > 0f)
        {
            for (var x = -1; x <= 1; x++)
            {
                for (var y = -1; y <= 1; y++)
                {
                    if (x != 0 || y != 0)
                        draw.AddText(font, size, at + (new Vector2(x, y) * width * scale), stroke, text, wrap);
                }
            }
        }

        draw.AddText(font, size, at, colour, text, wrap);
        for (var extra = 0.5f; extra <= weight + 0.01f; extra += 0.5f)
            draw.AddText(font, size, at + new Vector2(extra * scale, 0f), colour, text, wrap);
    }

    /// <summary>How far right the open box goes, on screen; nothing to keep inside when there's no box.</summary>
    public static float? Right => open.Count > 0 ? open.Peek().Item1.X + open.Peek().Item2 : null;

    private static (Vector2 Start, float Width) preview;

    /// <summary>How wide a sample inside the preview's frame can be.</summary>
    public static float PreviewRoom => preview.Width - (20f * ImGuiHelpers.GlobalScale);

    /// <summary>The frame round a live sample: a pink edge with "Preview" written on it. Close with EndPreview.</summary>
    public static void BeginPreview()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var card = Theme.CardInnerRight - ImGui.GetCursorScreenPos().X;
        var inCard = card > 0f && Theme.CardInnerRight <= ImGui.GetWindowPos().X + ImGui.GetWindowSize().X + 1f;
        ImGui.Dummy(new Vector2(0f, 3f * scale));
        preview = (ImGui.GetCursorScreenPos(), inCard ? card : 330f * scale);
        ImGui.Dummy(new Vector2(preview.Width, ImGui.GetTextLineHeight() + (4f * scale)));
        ImGui.Indent(10f * scale);
    }

    public static void EndPreview()
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.Unindent(10f * scale);
        ImGui.Dummy(new Vector2(0f, 5f * scale));
        var line = ImGui.GetTextLineHeight();
        var top = preview.Start + new Vector2(0f, line / 2f);
        var end = new Vector2(preview.Start.X + preview.Width, ImGui.GetCursorScreenPos().Y);
        var words = ImGui.CalcTextSize("Preview");
        var wordsAt = new Vector2(preview.Start.X + ((preview.Width - words.X) / 2f), preview.Start.Y);
        var (gapFrom, gapTo) = (wordsAt.X - (8f * scale), wordsAt.X + words.X + (8f * scale));
        var draw = ImGui.GetWindowDrawList();
        var pink = ImGui.GetColorU32(Theme.Pink);
        // Drawn in three parts, leaving a gap in the top edge for the word, whatever is behind the menu.
        var spare = new Vector2(2f * scale);
        foreach (var (from, to) in new[]
        {
            (top - spare, new Vector2(gapFrom, top.Y + line)),
            (new Vector2(gapTo, top.Y - spare.Y), new Vector2(end.X + spare.X, top.Y + line)),
            (new Vector2(top.X - spare.X, top.Y + line), end + spare),
        })
        {
            draw.PushClipRect(from, to, true);
            draw.AddRect(top, end, pink, 9f * scale, ImDrawFlags.None, 2f * scale);
            draw.PopClipRect();
        }

        draw.AddText(wordsAt, pink, "Preview");
        ImGui.Dummy(new Vector2(0f, 3f * scale));
    }

    public static void End()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var (start, width) = open.Pop();
        ImGui.Unindent(8f * scale);
        ImGui.Dummy(new Vector2(0f, 1f * scale));
        heights[boxes.Pop()] = ImGui.GetCursorScreenPos().Y - start.Y;
        ImGui.GetWindowDrawList().AddRect(start, new Vector2(start.X + width, ImGui.GetCursorScreenPos().Y),
            ImGui.GetColorU32(Theme.Border), 8f * scale);
    }

    /// <summary>A name, a few colours to click and a rainbow one for any other. True when the colour changed.</summary>
    public static bool Colour(string label, ref Vector4 colour, ImGuiColorEditFlags flags = ImGuiColorEditFlags.None)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var size = 16f * scale;
        var gap = 6f * scale;
        var shown = label.Split("##")[0];
        var changed = false;
        var seeThrough = (flags & ImGuiColorEditFlags.AlphaBar) != 0;

        ImGui.PushID(label);
        ImGui.BeginGroup();
        if (shown.Length > 0)
        {
            var left = ImGui.GetCursorPosX();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(shown);
            // Lined up in a column where the names are short enough.
            ImGui.SameLine();
            ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), left + (104f * scale)));
        }

        var draw = ImGui.GetWindowDrawList();
        var drop = (ImGui.GetFrameHeight() - size) / 2f;
        var listed = false;

        bool Spot(string id, out Vector2 centre)
        {
            var from = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton(id, new Vector2(size, ImGui.GetFrameHeight()));
            centre = from + new Vector2(size / 2f, drop + (size / 2f));
            return clicked;
        }

        void Edge(Vector2 centre, bool on) => draw.AddCircle(centre, (size / 2f) + (on ? 2f * scale : 0f),
            ImGui.GetColorU32(on ? Theme.Pink : Theme.Border), 24, on ? 2f * scale : 1f);

        for (var i = 0; i < Quick.Length; i++)
        {
            var on = Same(colour, Quick[i]);
            listed |= on;
            if (Spot($"##quick{i}", out var centre))
            {
                // A see-through colour stays as see-through as it was.
                colour = Quick[i] with { W = seeThrough && colour.W > 0f ? colour.W : 1f };
                changed = true;
            }

            draw.AddCircleFilled(centre, size / 2f, ImGui.GetColorU32(Quick[i]), 24);
            Edge(centre, on);
            ImGui.SameLine(0, gap);
        }

        if (Spot("##any", out var middle))
            ImGui.OpenPopup("##pick");
        if (ImGui.IsItemHovered())
            Hint.Text(seeThrough ? "Any colour, and how see-through it is" : "Any colour");
        for (var i = 0; i < 12; i++)
        {
            float r = 0f, g = 0f, b = 0f;
            ImGui.ColorConvertHSVtoRGB(i / 12f, 0.8f, 1f, ref r, ref g, ref b);
            draw.PathLineTo(middle);
            draw.PathArcTo(middle, size / 2f, MathF.PI * 2f * i / 12f, MathF.PI * 2f * (i + 1) / 12f, 4);
            draw.PathFillConvex(ImGui.GetColorU32(new Vector4(r, g, b, 1f)));
        }

        // A colour of your own shows in the middle of the rainbow one.
        if (!listed)
            draw.AddCircleFilled(middle, size / 4f, ImGui.GetColorU32(colour with { W = 1f }), 16);
        Edge(middle, !listed);

        if (ImGui.BeginPopup("##pick"))
        {
            var picking = seeThrough ? ImGuiColorEditFlags.AlphaBar : ImGuiColorEditFlags.NoAlpha;
            if (ImGui.ColorPicker4("##picker", ref colour, picking | ImGuiColorEditFlags.NoSidePreview))
                changed = true;
            Hint.MenuRow();
            ImGui.EndPopup();
        }

        ImGui.EndGroup();
        ImGui.PopID();
        return changed;
    }

    private static bool Same(Vector4 a, Vector4 b) =>
        Vector3.DistanceSquared(new Vector3(a.X, a.Y, a.Z), new Vector3(b.X, b.Y, b.Z)) < 0.001f;
}
