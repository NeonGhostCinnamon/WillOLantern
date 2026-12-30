using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace MapSidebar;

// A timer's card can draw the eye when little time is left, in the look you pick for it.
public sealed partial class MapSidebarWindow
{
    private const int WarnFlash = 0, WarnBorder = 1, WarnBell = 2, WarnBar = 3, WarnShine = 4, WarnGlow = 5, WarnStripes = 6,
        WarnChase = 7, WarnSparkle = 8, WarnWave = 9, WarnEmbers = 10, WarnFill = 11, WarnHeart = 12;

    private static readonly string[] WarnLooks =
        { "Flash", "Border", "Bell", "Bar", "Shine", "Glow", "Stripes", "Chase", "Sparkle", "Wave", "Embers", "Fill", "Heartbeat" };

    private static readonly string[] WarnTexts =
        { "None", "Pulse", "Blink", "Colour", "Rainbow", "Wave", "Bounce", "Shake", "Grow", "Shimmer" };
    private static readonly int[] WarnTimes = { 0, 1, 5, 10, 30 };

    // The timers whose own number of minutes is being typed.
    private readonly HashSet<string> warnOther = new();

    private bool Warning(string key, TimeSpan? left)
    {
        var options = OptionsFor(key);
        // Still warns once it's ready, until you've dealt with it.
        return config.FlashTimers && options.WarnAt > 0 && left is { } wait && wait <= TimeSpan.FromMinutes(options.WarnAt);
    }

    private bool TimerRowWarning() => MyTimers().Any(t => OptionsFor(t.Key).WarnRow && Warning(t.Key, t.Left));

    private Vector4 WarnTint(string key) => OptionsFor(key).WarnColour ?? Theme.Pink;

    // Dark writing on a light colour and light writing on a dark one.
    private static Vector4 WarnInk(Vector4 on) => (on.X * 0.3f) + (on.Y * 0.6f) + (on.Z * 0.1f) > 0.45f
        ? new Vector4(0.12f, 0.06f, 0.09f, 1f)
        : new Vector4(0.97f, 0.96f, 0.98f, 1f);

    // How far through its round a movement taking this many seconds is, from 0 to 1.
    private static float Round(double seconds, int speed)
    {
        var long_ = seconds * 100.0 / Math.Clamp(speed, 25, 400);
        return (float)(ImGui.GetTime() % long_ / long_);
    }

    // From 0 to 1 and back once each round.
    private static float Beat(double seconds, int speed) => 0.5f - (0.5f * MathF.Cos(Round(seconds, speed) * MathF.PI * 2f));

    // A short thump starting at this point of the round.
    private static float Thump(float round, float start) =>
        round >= start && round < start + 0.18f ? MathF.Sin((round - start) / 0.18f * MathF.PI) : 0f;

    // A point this far round the edge of a box, from 0 to 1.
    private static Vector2 OnEdge(Vector2 at, Vector2 size, float part)
    {
        var far = (part - MathF.Floor(part)) * 2f * (size.X + size.Y);
        if (far < size.X)
            return at + new Vector2(far, 0f);
        if ((far -= size.X) < size.Y)
            return at + new Vector2(size.X, far);
        if ((far -= size.Y) < size.X)
            return at + new Vector2(size.X - far, size.Y);
        return at + new Vector2(0f, size.Y - (far - size.X));
    }

    // Behind the card's words.
    private static void WarnUnder(int look, Vector2 at, Vector2 size, int speed, Vector4 tint, float share)
    {
        var draw = ImGui.GetWindowDrawList();
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var round = 6f * scale;
        if (look == WarnFlash)
        {
            draw.AddRectFilled(at, at + size, ImGui.GetColorU32(tint with { W = 0.55f * Beat(1.0, speed) }), round);
        }
        else if (look == WarnShine)
        {
            var wide = 46f * scale;
            var lean = size.Y * 0.4f;
            var x = at.X - wide - lean + ((size.X + wide + (lean * 2f)) * Round(1.8, speed));
            draw.PushClipRect(at, at + size, true);
            draw.AddQuadFilled(new Vector2(x + lean, at.Y), new Vector2(x + lean + wide, at.Y),
                new Vector2(x + wide, at.Y + size.Y), new Vector2(x, at.Y + size.Y), ImGui.GetColorU32(tint with { W = 0.3f }));
            draw.PopClipRect();
        }
        else if (look == WarnStripes)
        {
            var step = 18f * scale;
            var lean = size.Y * 0.6f;
            draw.PushClipRect(at, at + size, true);
            for (var x = at.X - lean - step + (step * Round(0.8, speed)); x < at.X + size.X; x += step)
            {
                draw.AddQuadFilled(new Vector2(x + lean, at.Y), new Vector2(x + lean + (step / 2f), at.Y),
                    new Vector2(x + (step / 2f), at.Y + size.Y), new Vector2(x, at.Y + size.Y), ImGui.GetColorU32(tint with { W = 0.28f }));
            }

            draw.PopClipRect();
        }
        else if (look == WarnSparkle)
        {
            var part = Round(1.6, speed);
            draw.PushClipRect(at, at + size, true);
            for (var i = 0; i < 11; i++)
            {
                var lit = MathF.Max(MathF.Sin((part + (i * 0.37f)) * MathF.PI * 2f), 0f);
                var spot = at + new Vector2(size.X * ((i * 0.618f) % 1f), size.Y * (0.15f + (0.7f * ((i * 0.431f) % 1f))));
                var arm = 4.5f * scale * lit;
                var colour = ImGui.GetColorU32(tint with { W = lit });
                draw.AddLine(spot - new Vector2(arm, 0f), spot + new Vector2(arm, 0f), colour, 1.5f * scale);
                draw.AddLine(spot - new Vector2(0f, arm), spot + new Vector2(0f, arm), colour, 1.5f * scale);
            }

            draw.PopClipRect();
        }
        else if (look == WarnWave)
        {
            var turn = Round(1.6, speed) * MathF.PI * 2f;
            var step = 3f * scale;
            for (var x = 0f; x < size.X; x += step)
            {
                var high = size.Y * (0.34f + (0.16f * MathF.Sin((x / (16f * scale)) + turn)));
                draw.AddRectFilled(at + new Vector2(x, size.Y - high), at + new Vector2(MathF.Min(x + step, size.X), size.Y),
                    ImGui.GetColorU32(tint with { W = 0.38f }));
            }
        }
        else if (look == WarnEmbers)
        {
            var part = Round(2.2, speed);
            draw.PushClipRect(at, at + size, true);
            for (var i = 0; i < 14; i++)
            {
                var up = (part + (i * 0.29f)) % 1f;
                var x = (size.X * ((i * 0.618f) % 1f)) + (MathF.Sin((up * 6f) + i) * 4f * scale);
                draw.AddCircleFilled(at + new Vector2(x, size.Y * (1f - up)), (1f + (i % 3)) * scale,
                    ImGui.GetColorU32(tint with { W = 0.8f * (1f - up) }));
            }

            draw.PopClipRect();
        }
        else if (look == WarnFill)
        {
            var wide = size.X * Math.Clamp(1f - share, 0f, 1f);
            if (wide > 0f)
                draw.AddRectFilled(at, at + new Vector2(wide, size.Y), ImGui.GetColorU32(tint with { W = 0.3f + (0.15f * Beat(1.2, speed)) }), round);
        }
        else if (look == WarnHeart)
        {
            var part = Round(1.3, speed);
            var thump = Thump(part, 0f) + Thump(part, 0.24f);
            draw.AddRectFilled(at, at + size, ImGui.GetColorU32(tint with { W = 0.55f * thump }), round);
        }
    }

    // Over the card: the border, and the bar that runs down with the time left.
    private static void WarnOver(int look, Vector2 at, Vector2 size, float share, int speed, Vector4 tint)
    {
        var draw = ImGui.GetWindowDrawList();
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        if (look == WarnBorder)
        {
            draw.AddRect(at, at + size, ImGui.GetColorU32(tint with { W = Beat(1.2, speed) }), 6f * scale, ImDrawFlags.None, 2f * scale);
        }
        else if (look == WarnBar)
        {
            var high = 3f * scale;
            var from = new Vector2(at.X, at.Y + size.Y - high);
            // Full again once it's ready.
            draw.AddRectFilled(from, from + new Vector2(size.X * (share <= 0f ? 1f : Math.Min(share, 1f)), high), ImGui.GetColorU32(tint), high / 2f);
        }
        else if (look == WarnGlow)
        {
            var strength = 0.25f + (0.75f * Beat(1.4, speed));
            for (var i = 0; i < 4; i++)
            {
                var out_ = new Vector2(i * scale);
                draw.AddRect(at - out_, at + size + out_, ImGui.GetColorU32(tint with { W = strength * (0.8f - (i * 0.2f)) }),
                    (6f + i) * scale, ImDrawFlags.None, 1.5f * scale);
            }
        }
        else if (look == WarnChase)
        {
            var part = Round(1.8, speed);
            for (var light = 0; light < 2; light++)
            {
                for (var i = 0; i < 14; i++)
                {
                    var spot = OnEdge(at, size, part + (light * 0.5f) - (i * 0.008f));
                    draw.AddCircleFilled(spot, (2.4f - (i * 0.12f)) * scale, ImGui.GetColorU32(tint with { W = 1f - (i / 15f) }));
                }
            }
        }
    }

    private static Vector4 Hue(float hue)
    {
        static float Part(float h, float n)
        {
            var k = (n + (h * 6f)) % 6f;
            return 1f - (0.55f * MathF.Max(MathF.Min(MathF.Min(k, 4f - k), 1f), 0f));
        }

        return new Vector4(Part(hue, 5f), Part(hue, 3f), Part(hue, 1f), 1f);
    }

    // Moves or recolours the letters drawn since that point. Only letters in their own ink change colour, so any
    // outline round them stays as it was.
    private static void WarnWords(int firstVertex, int effect, TimerOption options, uint ink)
    {
        var speed = options.WarnLink ? options.WarnSpeed : options.WarnTextSpeed ?? options.WarnSpeed;
        var tint = (options.WarnLink ? options.WarnColour : options.WarnTextColour ?? options.WarnColour) ?? Theme.Pink;
        var draw = ImGui.GetWindowDrawList();
        var end = draw.VtxBuffer.Size;
        if (effect <= 0 || end <= firstVertex)
            return;

        const uint Rgb = 0x00FFFFFF;
        var em = ImGui.GetFontSize();
        float left = float.MaxValue, right = float.MinValue, middle = 0f;
        for (var i = firstVertex; i < end; i++)
        {
            var spot = draw.VtxBuffer.Ref(i).Pos;
            (left, right, middle) = (MathF.Min(left, spot.X), MathF.Max(right, spot.X), middle + spot.Y);
        }

        middle /= end - firstVertex;
        var letter = 0f;
        for (var i = firstVertex; i < end; i++)
        {
            ref var vertex = ref draw.VtxBuffer.Ref(i);
            // Four corners to a letter, which all go together.
            if ((i - firstVertex) % 4 == 0)
                letter = vertex.Pos.X;

            var alpha = (vertex.Col >> 24) / 255f;
            var own = (vertex.Col & Rgb) == (ink & Rgb);
            // A colour of the words' own paints them, whatever they're doing.
            var recolour = !own ? null : options.WarnLink ? tint : options.WarnTextColour;
            switch (effect)
            {
                case 1:
                    alpha *= 0.25f + (0.75f * (1f - Beat(1.2, speed)));
                    break;
                case 2:
                    alpha = Round(0.9, speed) < 0.55f ? alpha : 0f;
                    break;
                case 3 when own:
                    recolour = Vector4.Lerp(ImGui.ColorConvertU32ToFloat4(ink), tint, Beat(1.4, speed));
                    break;
                case 4 when own:
                    recolour = Hue((Round(2.5, speed) + (letter / (em * 12f))) % 1f);
                    break;
                case 5:
                    vertex.Pos.Y += MathF.Sin((Round(1.2, speed) * MathF.PI * 2f) - (letter / (em * 1.1f))) * em * 0.17f;
                    break;
                case 6:
                    vertex.Pos.Y -= MathF.Abs(MathF.Sin(Round(0.9, speed) * MathF.PI)) * em * 0.24f;
                    break;
                case 7 when Round(1.4, speed) < 0.4f:
                    vertex.Pos.X += MathF.Sin(Round(1.4, speed) * MathF.PI * 28f) * em * 0.14f;
                    break;
                case 8:
                    var from = new Vector2(left, middle);
                    vertex.Pos = from + ((vertex.Pos - from) * (1f + (0.12f * Beat(1.1, speed))));
                    break;
                case 9 when own:
                    var band = left - (em * 2f) + (Round(1.6, speed) * (right - left + (em * 4f)));
                    var near = 1f - (MathF.Abs(letter - band) / (em * 1.6f));
                    if (near > 0f)
                        recolour = Vector4.Lerp(ImGui.ColorConvertU32ToFloat4(ink), tint with { W = 1f }, near);
                    break;
            }

            var colour = recolour is { } to ? ImGui.ColorConvertFloat4ToU32(to) & Rgb : vertex.Col & Rgb;
            vertex.Col = colour | ((uint)(Math.Clamp(alpha, 0f, 1f) * 255f) << 24);
        }
    }

    // Words drawn plainly, then given their effect.
    private static void WarnText(Vector2 at, uint ink, string words, int effect, TimerOption options)
    {
        var draw = ImGui.GetWindowDrawList();
        var first = draw.VtxBuffer.Size;
        draw.AddText(at, ink, words);
        WarnWords(first, effect, options, ink);
    }

    // Rocks whatever was drawn since that point about its middle, in two swings and a rest.
    private static void WarnRing(int firstVertex, Vector2 middle, int speed)
    {
        var part = Round(1.4, speed);
        if (part > 0.5f)
            return;

        var angle = MathF.Sin(part * MathF.PI * 8f) * 0.32f;
        var (sin, cos) = (MathF.Sin(angle), MathF.Cos(angle));
        var draw = ImGui.GetWindowDrawList();
        for (var i = firstVertex; i < draw.VtxBuffer.Size; i++)
        {
            ref var vertex = ref draw.VtxBuffer.Ref(i);
            var from = vertex.Pos - middle;
            vertex.Pos = middle + new Vector2((from.X * cos) - (from.Y * sin), (from.X * sin) + (from.Y * cos));
        }
    }

    // A small card showing the look as it will be, so it can be picked before a timer is due.
    private static void WarnSample(string name, TimerOption options, float width)
    {
        var (look, effect, speed) = (options.WarnLook, options.WarnText, options.WarnSpeed);
        var tint = options.WarnColour ?? Theme.Pink;
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var line = ImGui.GetTextLineHeight();
        var pad = 8f * scale;
        var size = new Vector2(width, line + (pad * 2f));
        var at = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(at, at + size, ImGui.GetColorU32(Theme.GlassHover), 6f * scale);
        var share = 1f - Round(6.0, speed);
        WarnUnder(look, at, size, speed, tint, share);

        var first = draw.VtxBuffer.Size;
        var iconAt = at + new Vector2(pad, pad);
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
        {
            var bell = FontAwesomeIcon.Bell.ToIconString();
            var bellSize = ImGui.CalcTextSize(bell);
            draw.AddText(iconAt, ImGui.GetColorU32(tint), bell);
            if (look == WarnBell)
                WarnRing(first, iconAt + (bellSize / 2f), speed);
        }

        WarnText(at + new Vector2(pad + (line * 1.6f), pad), ImGui.GetColorU32(Theme.Text), name, effect, options);
        var time = "4m";
        var timeAt = at + new Vector2(width - pad - ImGui.CalcTextSize(time).X, pad);
        if (look == WarnBell)
        {
            var edge = new Vector2(6f * scale, 1f * scale);
            draw.AddRectFilled(timeAt - edge, timeAt + ImGui.CalcTextSize(time) + edge, ImGui.GetColorU32(tint), 8f * scale);
        }

        WarnText(timeAt, ImGui.GetColorU32(look == WarnBell ? WarnInk(tint) : Theme.AccentText), time, effect, options);
        WarnOver(look, at, size, share, speed, tint);
        ImGui.Dummy(size);
    }

    // When to warn and what it looks like, a box each as the Lantern window's menu has them.
    private void DrawWarnChoices(string key)
    {
        var options = OptionsFor(key);
        var changed = false;
        var wide = ImGui.GetFontSize() * 11f;
        var tint = options.WarnColour ?? Theme.Pink;
        ImGui.PushID(key);

        Looks.BeginPreview();
        var shown = config.TimerLabels.GetValueOrDefault(key) ?? UsualName(key);
        WarnSample(shown, options, Looks.PreviewRoom);
        Looks.EndPreview();

        Looks.Next = new() { Colour = Theme.Pink };
        var timed = Looks.Section("Warning", "before it's due", "1:27", false, options.WarnAt > 0, out var toggled);
        if (toggled)
        {
            (options.WarnAt, changed) = (timed ? 5 : 0, true);
            warnOther.Remove(key);
        }

        if (timed)
        {
            var minutesList = WarnTimes.Where(m => m > 0).ToArray();
            var other = warnOther.Contains(key) || !minutesList.Contains(options.WarnAt);
            var when = other ? minutesList.Length : Array.IndexOf(minutesList, options.WarnAt);
            ImGui.SetNextItemWidth(wide);
            if (Chevrons.Combo("Time left##warnat", ref when, string.Concat(minutesList.Select(m => $"{m}m\0")) + "Other\0"))
            {
                if (when < minutesList.Length)
                {
                    (options.WarnAt, changed) = (minutesList[when], true);
                    warnOther.Remove(key);
                }
                else
                {
                    warnOther.Add(key);
                }
            }

            if (warnOther.Contains(key) || !minutesList.Contains(options.WarnAt))
            {
                var minutes = options.WarnAt;
                ImGui.SetNextItemWidth(wide);
                if (ImGui.InputInt("Minutes##warnother", ref minutes))
                    (options.WarnAt, changed) = (Math.Clamp(minutes, 1, 10080), true);
            }

            var row = options.WarnRow;
            if (!key.StartsWith("row:", StringComparison.Ordinal) && ImGui.Checkbox("Flash the Timers row too", ref row))
                (options.WarnRow, changed) = (row, true);
        }

        Looks.End();

        Looks.Next = new() { Colour = tint };
        var moving = Looks.Section("Background", "what moves behind the words", "box", false, options.WarnLook >= 0, out toggled);
        if (toggled)
            (options.WarnLook, changed) = (moving ? WarnBorder : -1, true);
        if (moving)
        {
            var look = options.WarnLook;
            ImGui.SetNextItemWidth(wide);
            if (Chevrons.Combo("Animation##warnlook", ref look, string.Concat(WarnLooks.Select(n => $"{n}\0"))))
                (options.WarnLook, changed) = (look, true);

            if (LinkButton(options))
                changed = true;
            if (Looks.Colour("Colour##warncolour", ref tint, ImGuiColorEditFlags.NoInputs))
                (options.WarnColour, changed) = (tint, true);
            if (Sliders.Reset("warncolour"))
                (options.WarnColour, changed) = (null, true);

            // The bar only follows the clock, so it has no speed to set.
            if (options.WarnLook != WarnBar)
            {
                var speed = options.WarnSpeed;
                if (Sliders.Int("Speed##warnspeed", ref speed, 25, 400, "%d%%", wide, out var let, 100))
                {
                    options.WarnSpeed = speed;
                    config.TimerOptions[key] = options;
                }

                if (let)
                    changed = true;
                if (Sliders.Reset("warnspeed"))
                    (options.WarnSpeed, changed) = (100, true);
            }
        }

        Looks.End();

        Looks.Next = new() { Colour = tint };
        var lettered = Looks.Section("Text effect", "what the words do", "Aa", false, options.WarnText > 0, out toggled);
        if (toggled)
            (options.WarnText, changed) = (lettered ? 1 : 0, true);
        if (lettered)
        {
            var words = options.WarnText - 1;
            ImGui.SetNextItemWidth(wide);
            if (Chevrons.Combo("Effect##warntext", ref words, string.Concat(WarnTexts.Skip(1).Select(n => $"{n}\0"))))
                (options.WarnText, changed) = (words + 1, true);

            if (LinkButton(options))
                changed = true;
            var link = options.WarnLink;
            var lettering = (link ? options.WarnColour : options.WarnTextColour ?? options.WarnColour) ?? Theme.Pink;
            if (Looks.Colour("Colour##warntextcolour", ref lettering, ImGuiColorEditFlags.NoInputs))
            {
                if (link)
                    options.WarnColour = lettering;
                else
                    options.WarnTextColour = lettering;
                changed = true;
            }

            if (Sliders.Reset("warntextcolour"))
            {
                if (link)
                    options.WarnColour = null;
                else
                    options.WarnTextColour = null;
                changed = true;
            }

            var pace = link ? options.WarnSpeed : options.WarnTextSpeed ?? options.WarnSpeed;
            if (Sliders.Int("Speed##warntextspeed", ref pace, 25, 400, "%d%%", wide, out var done, 100))
            {
                if (link)
                    options.WarnSpeed = pace;
                else
                    options.WarnTextSpeed = pace;
                config.TimerOptions[key] = options;
            }

            if (done)
                changed = true;
            if (Sliders.Reset("warntextspeed"))
            {
                if (link)
                    options.WarnSpeed = 100;
                else
                    options.WarnTextSpeed = null;
                changed = true;
            }
        }

        Looks.End();

        if (changed)
        {
            config.TimerOptions[key] = options;
            saveConfig();
        }

        ImGui.PopID();
    }

    // One button, shown on both cards, to share a colour and speed between them. True when clicked.
    private static bool LinkButton(TimerOption options)
    {
        var clicked = Theme.Button("Link colour and speed##warnlink", default, on: options.WarnLink);
        if (ImGui.IsItemHovered())
            Hint.Text(options.WarnLink ? "Background and text share them. Click to set them apart." : "Use the same for background and text.");
        if (clicked)
            options.WarnLink = !options.WarnLink;
        return clicked;
    }

    // The chat reminder's box: whether, how long before, and how you're told.
    private void DrawReminderBox(string key)
    {
        ImGui.PushID(key);
        Looks.Next = new() { Colour = Theme.Pink };
        var on = Looks.Section("Remind me in chat", "a message about it", "Aa", false, Reminds(key), out var toggled);
        if (toggled)
            SetReminds(key, on);

        if (on)
        {
            var options = OptionsFor(key);
            var changed = false;
            static string Lead(int minutes) => minutes == 0 ? "When it happens" : $"{minutes} min before";
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 11f);
            if (Chevrons.BeginCombo("##lead", Lead(options.Before)))
            {
                foreach (var minutes in LeadChoices)
                {
                    if (ImGui.Selectable(Lead(minutes), minutes == options.Before))
                        (options.Before, changed) = (minutes, true);
                }

                ImGui.EndCombo();
            }

            ImGui.TextColored(Theme.Muted, "Tell me by");
            var (screen, chat, sound) = (options.Screen, options.Chat, options.Sound);
            if (ImGui.Checkbox("Message on screen", ref screen))
                (options.Screen, changed) = (screen, true);
            if (ImGui.Checkbox("Chat message", ref chat))
                (options.Chat, changed) = (chat, true);
            if (ImGui.Checkbox("Sound", ref sound))
                (options.Sound, changed) = (sound, true);

            if (changed)
            {
                config.TimerOptions[key] = options;
                saveConfig();
            }
        }

        Looks.End();
        ImGui.PopID();
    }

    // How much of the warning's time is still to go.
    private float WarnShare(string key, TimeSpan left) =>
        left <= TimeSpan.Zero ? 0f : (float)(left.TotalMinutes / OptionsFor(key).WarnAt);

    // A warning on one row of the sky card's timers, behind its words.
    private void WarnRowUnder(int i, Vector2 at, Vector2 size)
    {
        if (i < stripKeys.Count && Warning(stripKeys[i], stripLeft[i]))
            WarnUnder(OptionsFor(stripKeys[i]).WarnLook, at, size, OptionsFor(stripKeys[i]).WarnSpeed, WarnTint(stripKeys[i]),
                WarnShare(stripKeys[i], stripLeft[i]!.Value));
    }

    // The words of a row on the sky card, drawn since that point.
    private void WarnRowWords(int i, int firstVertex, uint ink)
    {
        if (i < stripKeys.Count && Warning(stripKeys[i], stripLeft[i]))
            WarnWords(firstVertex, OptionsFor(stripKeys[i]).WarnText, OptionsFor(stripKeys[i]), ink);
    }

    private void WarnRowOver(int i, Vector2 at, Vector2 size)
    {
        if (i < stripKeys.Count && Warning(stripKeys[i], stripLeft[i]))
            WarnOver(OptionsFor(stripKeys[i]).WarnLook, at, size, WarnShare(stripKeys[i], stripLeft[i]!.Value), OptionsFor(stripKeys[i]).WarnSpeed, WarnTint(stripKeys[i]));
    }

    // A ringing bell ending at this spot, for a row that has none of its own.
    private void WarnRowBell(int i, Vector2 end, float alpha)
    {
        if (i >= stripKeys.Count || !Warning(stripKeys[i], stripLeft[i]) || OptionsFor(stripKeys[i]).WarnLook != WarnBell)
            return;

        var draw = ImGui.GetWindowDrawList();
        var first = draw.VtxBuffer.Size;
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
        {
            var bell = FontAwesomeIcon.Bell.ToIconString();
            var size = ImGui.CalcTextSize(bell);
            var from = end - new Vector2(size.X, 0f);
            var tint = WarnTint(stripKeys[i]);
            draw.AddText(from, ImGui.GetColorU32(tint with { W = tint.W * alpha }), bell);
            WarnRing(first, from + (size / 2f), OptionsFor(stripKeys[i]).WarnSpeed);
        }
    }

    /// <summary>Every timer on your list with its warning, for the settings window.</summary>
    public void DrawTimerWarnings()
    {
        // The sky card's own countdowns to resets count as timers too, when ticked.
        var timers = MyTimers().Select(t => (t.Key, t.Name))
            .Concat(TimerNames.Where((_, i) => i >= 3 && (config.CardTimers & (1 << i)) != 0)
                .Select(n => (Key: $"row:{n}", Name: $"{Label($"row:{n}", n)} (sky card)")))
            .ToList();
        if (timers.Count == 0)
        {
            Theme.Wrapped("Add a timer under Timers in the Toolbox first.", Theme.Muted);
            return;
        }

        foreach (var (key, name) in timers)
        {
            ImGui.Spacing();
            ImGui.TextColored(Theme.AccentText, name);
            DrawWarnChoices(key);
            if (!key.StartsWith("row:", StringComparison.Ordinal))
                DrawReminderBox(key);
            ImGui.Separator();
        }
    }
}
