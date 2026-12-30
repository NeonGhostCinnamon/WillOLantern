using System.Numerics;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace MapSidebar;

// A slider with a box beside it, for typing the number instead of dragging to it.
internal static class Sliders
{
    // What's been typed so far in a box still being typed in: taken once it's finished, so "150" isn't cut short at "1".
    private static readonly Dictionary<uint, float> typing = new();

    /// <summary>True while the value changes; <paramref name="done"/> once, when it's let go or typed.</summary>
    public static bool Float(string label, ref float value, float min, float max, string format, float width, out bool done, float? usual = null)
    {
        ImGui.BeginGroup();
        var box = Box(format, max);
        var room = Room(box, width);
        ImGui.SetNextItemWidth(room);
        // The number is written beside the bar, where the handle can't cover it.
        var changed = ImGui.SliderFloat($"##bar{label}", ref value, min, max, " ");
        done = ImGui.IsItemDeactivatedAfterEdit();
        if (usual is { } normal && ResetAsked())
        {
            value = normal;
            changed = done = true;
        }

        if (Typed(label, ref value, min, max, format, box))
            changed = done = true;
        ImGui.EndGroup();
        return changed;
    }

    /// <summary>A small arrow beside a setting that puts it back to how it started. True when pressed.</summary>
    public static bool Reset(string id)
    {
        ImGui.SameLine();
        var pressed = Theme.IconCircle($"##reset{id}", Dalamud.Interface.FontAwesomeIcon.Undo, Theme.Muted, ImGui.GetFrameHeight());
        if (ImGui.IsItemHovered())
            Hint.Text("Reset");
        return pressed;
    }

    public static bool Int(string label, ref int value, int min, int max, string format, float width, out bool done, int? usual = null)
    {
        ImGui.BeginGroup();
        var box = Box(format, max);
        var room = Room(box, width);
        ImGui.SetNextItemWidth(room);
        var changed = ImGui.SliderInt($"##bar{label}", ref value, min, max, " ");
        done = ImGui.IsItemDeactivatedAfterEdit();
        if (usual is { } normal && ResetAsked())
        {
            value = normal;
            changed = done = true;
        }

        float number = value;
        if (Typed(label, ref number, min, max, format, box))
        {
            value = (int)number;
            changed = done = true;
        }

        ImGui.EndGroup();
        return changed;
    }

    // Wide enough for the biggest number with its unit.
    private static float Box(string format, float max) =>
        Math.Max(ImGui.CalcTextSize(Show(Unit(format), max)).X + (ImGui.GetStyle().FramePadding.X * 2f) + (6f * ImGuiHelpers.GlobalScale),
            44f * ImGuiHelpers.GlobalScale);

    // The bar takes what the number box leaves.
    private static float Room(float box, float width) =>
        Math.Max(width - box - ImGui.GetStyle().ItemSpacing.X, 60f * ImGuiHelpers.GlobalScale);

    private static bool ResetAsked() => ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right);

    // The number beside the bar, to type one in. True once one has been taken.
    private static bool Typed(string label, ref float value, float min, float max, string format, float width)
    {
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        var id = ImGui.GetID(label);
        var typed = typing.TryGetValue(id, out var soFar) ? soFar : value;
        if (ImGui.InputFloat(label, ref typed, 0f, 0f, Unit(format)))
            typing[id] = typed;
        if (ImGui.IsItemDeactivatedAfterEdit() && typing.Remove(id, out var finished))
        {
            value = Math.Clamp(finished, min, max);
            return true;
        }

        if (!ImGui.IsItemActive())
            typing.Remove(id);
        return false;
    }

    // The bar's format as a box can use it: "%d%%" keeps its percent sign, and plain words such as "Off" are dropped.
    private static string Unit(string format) => format.Contains("%d") ? format.Replace("%d", "%.0f")
        : Regex.IsMatch(format, @"%(\.\d)?f") ? format : "%.0f";

    // The format filled in, to measure how much room a number needs.
    private static string Show(string format, float value) =>
        Regex.Replace(format, @"%(?:\.(\d))?f", m => value.ToString("F" + (m.Groups[1].Success ? m.Groups[1].Value : "1")))
            .Replace("%%", "%");

    /// <summary>
    /// A position: a bar across the top, a bar down the right side and four arrows between them, with the two numbers
    /// underneath. True when it moved; <paramref name="done"/> once it's worth saving.
    /// </summary>
    public static bool Pad(string id, ref int x, ref int y, int minX, int maxX, int minY, int maxY, int step, out bool done)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var thick = 14f * scale;
        var side = 30f * scale;
        var gap = 5f * scale;
        var field = (side * 3f) + (gap * 2f);
        var draw = ImGui.GetWindowDrawList();
        var pink = ImGui.GetColorU32(Theme.Pink);
        var faint = ImGui.GetColorU32(Theme.Pink with { W = 0.3f });
        var line = 1.8f * scale;
        var from = ImGui.GetCursorScreenPos();
        var (changed, finished) = (false, false);
        maxX = Math.Max(maxX, minX + 1);
        maxY = Math.Max(maxY, minY + 1);

        // The bars: press or drag anywhere along one.
        void Bar(string name, Vector2 at, Vector2 size, ref int value, int min, int max, bool down)
        {
            ImGui.SetCursorScreenPos(at);
            ImGui.InvisibleButton($"##{name}{id}", size);
            var knob = down ? size.X : size.Y;
            var run = (down ? size.Y : size.X) - knob;
            if (ImGui.IsItemActive())
            {
                var along = ((down ? ImGui.GetMousePos().Y - at.Y : ImGui.GetMousePos().X - at.X) - (knob / 2f)) / run;
                var to = (int)MathF.Round(min + (Math.Clamp(along, 0f, 1f) * (max - min)));
                if (to != value)
                    (value, changed) = (to, true);
            }

            finished |= ImGui.IsItemDeactivated();
            if (ImGui.IsItemHovered() || ImGui.IsItemActive())
                Hint.Text($"{value}");
            var part = Math.Clamp((value - min) / (float)(max - min), 0f, 1f);
            var grab = at + (down ? new Vector2(0f, part * run) : new Vector2(part * run, 0f));
            draw.AddRect(at, at + size, pink, 2f * scale, ImDrawFlags.None, line);
            draw.AddRectFilled(grab + new Vector2(3f * scale), grab + new Vector2(knob - (3f * scale)), pink, 2f * scale);
        }

        Bar("across", from, new Vector2(field, thick), ref x, minX, maxX, false);
        Bar("down", from + new Vector2(field + gap, 0f), new Vector2(thick, thick + gap + field), ref y, minY, maxY, true);

        // The arrows, in a cross. Held, they keep going.
        var corner = from + new Vector2(0f, thick + gap);
        ImGui.PushButtonRepeat(true);
        foreach (var (name, cell, way) in new[]
        {
            ("up", new Vector2(1f, 0f), new Vector2(0f, -1f)), ("left", new Vector2(0f, 1f), new Vector2(-1f, 0f)),
            ("right", new Vector2(2f, 1f), new Vector2(1f, 0f)), ("lower", new Vector2(1f, 2f), new Vector2(0f, 1f)),
        })
        {
            var at = corner + (cell * (side + gap));
            ImGui.SetCursorScreenPos(at);
            if (ImGui.InvisibleButton($"##{name}{id}", new Vector2(side)))
            {
                x = Math.Clamp(x + ((int)way.X * step), minX, maxX);
                y = Math.Clamp(y + ((int)way.Y * step), minY, maxY);
                changed = true;
            }

            finished |= ImGui.IsItemDeactivated();
            var centre = at + new Vector2(side / 2f);
            var across = new Vector2(-way.Y, way.X);
            Vector2 At(float along, float wide) => centre + ((way * along) + (across * wide)) * (side / 2f);
            var shape = new[] { At(0.95f, 0f), At(0.05f, 0.85f), At(0.05f, 0.36f), At(-0.9f, 0.36f), At(-0.9f, -0.36f), At(0.05f, -0.36f), At(0.05f, -0.85f) };
            if (ImGui.IsItemHovered())
            {
                draw.AddTriangleFilled(shape[0], shape[1], shape[6], faint);
                draw.AddQuadFilled(shape[2], shape[3], shape[4], shape[5], faint);
            }

            foreach (var point in shape)
                draw.PathLineTo(point);
            draw.PathStroke(pink, ImDrawFlags.Closed, line);
        }

        ImGui.PopButtonRepeat();

        // The numbers, to type one in.
        ImGui.SetCursorScreenPos(corner + new Vector2(0f, field + gap));
        ImGui.Dummy(Vector2.Zero);
        var half = (field + gap + thick - ImGui.GetStyle().ItemSpacing.X) / 2f;
        void Number(string name, ref int value, int min, int max)
        {
            ImGui.SetNextItemWidth(half);
            var key = ImGui.GetID($"{name}{id}");
            var typed = typing.TryGetValue(key, out var soFar) ? (int)soFar : value;
            if (ImGui.InputInt($"##{name}{id}", ref typed, 0, 0))
                typing[key] = typed;
            if (ImGui.IsItemDeactivatedAfterEdit() && typing.Remove(key, out var written))
            {
                value = Math.Clamp((int)written, min, max);
                changed = finished = true;
            }
            else if (!ImGui.IsItemActive())
            {
                typing.Remove(key);
            }
        }

        Number("typedacross", ref x, minX, maxX);
        ImGui.SameLine();
        Number("typeddown", ref y, minY, maxY);
        done = finished;
        return changed;
    }
}
