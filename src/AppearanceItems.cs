using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace MapSidebar;

// Settings > Appearance: every item that can be changed, each with all of its settings and a switch.
// Text has size, colour, stroke, font and thickness. A border has size (its corners), colour, stroke and thickness.
public sealed partial class SettingsWindow
{
    private static readonly Vector4 Ink = new(0f, 0f, 0f, 1f);
    private const int StripUnder = 0, StripNowhere = 3;

    private sealed class TextValues
    {
        public int Size = 100;
        public Vector4 Colour;
        public Vector4 Stroke = Ink;
        public float StrokeWidth;
        public int Font;
        public float Weight;
        // Only a colour or stroke you actually picked is kept; otherwise it goes on following its usual one.
        public bool Recoloured;
        public bool Restroked;
        public bool Rewidened;
    }

    private sealed class BorderValues
    {
        public float Size;
        public Vector4 Colour;
        public Vector4 Stroke = Ink;
        public float StrokeWidth;
        public float Thickness;
    }

    private static float Bar => (ImGui.GetFontSize() * 9f) + ImGui.GetFrameHeight();

    private ItemLook Extra(string id)
    {
        if (!config.ItemLooks.TryGetValue(id, out var look))
            config.ItemLooks[id] = look = new ItemLook();
        return look;
    }

    private void TextItem(string id, string name, string what, bool on, System.Action<bool> turn, TextValues now,
        System.Action<TextValues> keep, System.Action reset)
    {
        Looks.Next = new Looks.Preview
        {
            Size = now.Size, Colour = now.Colour, Stroke = now.Stroke, StrokeWidth = now.StrokeWidth, Font = now.Font, Weight = now.Weight,
        };
        // The card's words are a share of the usual size, which starts larger.
        if (id == "skyall")
            Looks.Next.Size = now.Size * 100 / 125;
        var shown = Looks.Section(name, what, "Aa", false, on, out var toggled);
        if (toggled)
        {
            turn(shown);
            unsaved = true;
        }

        if (shown)
        {
            var edited = false;
            var size = now.Size;
            if (Sliders.Int($"Size %##{id}", ref size, 60, 200, "%d", Bar, out _, 100))
                (now.Size, edited) = (size, true);
            if (Looks.Colour($"Colour##{id}", ref now.Colour, ImGuiColorEditFlags.NoInputs))
                (now.Recoloured, edited) = (true, true);
            if (Looks.Colour($"Stroke##{id}", ref now.Stroke, ImGuiColorEditFlags.NoInputs))
                (now.Restroked, edited) = (true, true);
            if (Sliders.Float($"Stroke width##{id}", ref now.StrokeWidth, 0f, 3f, "%.1f", Bar, out _, 0f))
                (now.Rewidened, edited) = (true, true);
            ImGui.SetNextItemWidth(S(200));
            edited |= Fonts.Combo($"Font##{id}", ref now.Font, "Usual font");
            edited |= Sliders.Float($"Thickness##{id}", ref now.Weight, 0f, 2f, "%.1f", Bar, out _, 0f);
            if (edited)
            {
                keep(now);
                unsaved = true;
            }

            if (Theme.SmallButton($"Back to usual##{id}"))
            {
                reset();
                unsaved = true;
            }
        }

        Looks.End();
    }

    private void BorderItem(string id, string name, string what, bool on, System.Action<bool> turn, BorderValues now,
        float mostRound, System.Action<BorderValues> keep, System.Action reset)
    {
        Looks.Next = new Looks.Preview
        {
            Rounding = now.Size, Colour = now.Colour, Stroke = now.Stroke, StrokeWidth = now.StrokeWidth, Thickness = now.Thickness,
        };
        var shown = Looks.Section(name, what, "box", true, on, out var toggled);
        if (toggled)
        {
            turn(shown);
            unsaved = true;
        }

        if (shown)
        {
            var edited = Sliders.Float($"Size (corners)##{id}", ref now.Size, 0f, mostRound, "%.0f", Bar, out _);
            edited |= Looks.Colour($"Colour##{id}", ref now.Colour, ImGuiColorEditFlags.NoInputs);
            edited |= Looks.Colour($"Stroke##{id}", ref now.Stroke, ImGuiColorEditFlags.NoInputs);
            edited |= Sliders.Float($"Stroke width##{id}", ref now.StrokeWidth, 0f, 4f, "%.1f", Bar, out _, 0f);
            edited |= Sliders.Float($"Thickness##{id}", ref now.Thickness, 0.5f, 5f, "%.1f", Bar, out _);
            if (edited)
            {
                keep(now);
                unsaved = true;
            }

            if (Theme.SmallButton($"Back to usual##{id}"))
            {
                reset();
                unsaved = true;
            }
        }

        Looks.End();
    }

    // One kind of line in the Lantern window.
    private void LineItem(string key, string name, string what)
    {
        config.PanelStyles.TryGetValue(key, out var style);
        PanelTextStyle Own()
        {
            if (!config.PanelStyles.TryGetValue(key, out var own))
                config.PanelStyles[key] = own = new PanelTextStyle();
            return own;
        }

        var timed = key == "timers";
        TextItem($"line{key}", name, what, style?.Off != true, v => Own().Off = !v, new TextValues
        {
            Size = style?.Size ?? 100,
            Colour = style?.Color ?? (timed ? config.StatusAccent ?? Theme.BrandPink : config.StatusText ?? Vector4.One),
            Stroke = style?.Edge ?? (timed ? config.TimerEdge : config.TextEdge) ?? Ink,
            StrokeWidth = style?.EdgeOn == false ? 0f : style is { EdgeWidth: > 0f } ? style.EdgeWidth : timed ? config.TimerEdgeWidth : config.TextEdgeWidth,
            Font = style?.Font ?? 0,
            Weight = style?.Weight ?? config.Look("panel").Weight ?? 0f,
        }, v =>
        {
            var own = Own();
            (own.Size, own.Font, own.Weight) = (v.Size, v.Font, v.Weight);
            if (v.Recoloured)
                own.Color = v.Colour;
            if (v.Restroked)
                own.Edge = v.Stroke;
            if (v.Rewidened)
                (own.EdgeWidth, own.EdgeOn) = (v.StrokeWidth, v.StrokeWidth > 0f);
        }, () => config.PanelStyles.Remove(key));
    }

    private void DrawLanternText()
    {
        Note("The switch hides that text. All text turns the whole window off.");
        TextItem("panelall", "All text", "everything on the Lantern window", config.ShowStatusPanel, v => config.ShowStatusPanel = v, new TextValues
        {
            Size = config.StatusTextSize, Colour = config.StatusText ?? Vector4.One, Stroke = config.TextEdge ?? Ink,
            StrokeWidth = config.TextEdgeWidth, Font = config.StatusFont, Weight = config.Look("panel").Weight ?? 0f,
        }, v =>
        {
            (config.StatusTextSize, config.StatusText, config.TextEdge, config.TextEdgeWidth, config.StatusFont) =
                (v.Size, v.Colour, v.Stroke, v.StrokeWidth, v.Font);
            Extra("panel").Weight = v.Weight;
        }, () =>
        {
            (config.StatusTextSize, config.StatusText, config.TextEdge, config.TextEdgeWidth, config.StatusFont) = (100, null, null, 0f, 0);
            Extra("panel").Weight = null;
        });
        LineItem("name", "Target names", "what's ticked, on its card");
        LineItem("status", "Status line", "what Lantern is doing");
        LineItem("counts", "Counts", "how many are up, killed or held");
        LineItem("goal", "Farm goal", "how far along the job is");
        LineItem("items", "Item notes", "where an item comes from");
        LineItem("timers", "Respawn timers", "when the next one is back");
        LineItem("problem", "Warnings", "why a job is stuck");
        LineItem("session", "Session", "this session's totals");
        LineItem("tug", "Fish tug", "how a fish bites");
        LineItem("bait", "Bait", "which bait and how many");
        LineItem("fishwhen", "Fish timing", "when a fish can be caught");
    }

    // An item kept only here: size, colour, stroke, font and thickness all in one place.
    private void PlainItem(string id, string name, string what, Vector4 colour)
    {
        var look = config.Look(id);
        TextItem(id, name, what, !look.Off, v => Extra(id).Off = !v, new TextValues
        {
            Size = look.Size, Colour = look.Colour ?? colour, Stroke = look.Stroke ?? Ink,
            StrokeWidth = look.StrokeWidth ?? (id == "mapname" ? 1f : 0f), Font = look.Font, Weight = look.Weight ?? 0f,
        }, v =>
        {
            var own = Extra(id);
            (own.Size, own.Font, own.Weight) = (v.Size, v.Font, v.Weight);
            if (v.Recoloured)
                own.Colour = v.Colour;
            if (v.Restroked)
                own.Stroke = v.Stroke;
            if (v.Rewidened)
                own.StrokeWidth = v.StrokeWidth;
        }, () => config.ItemLooks.Remove(id));
    }

    private void DrawMapText()
    {
        Note("A list or a mark you dressed by right-clicking it keeps its own heading.");
        PlainItem("heading", "List headings", "the titles of the lists; off is the usual look", Theme.Text);
        PlainItem("mapname", "Map names", "monster names on the map; off hides them", Vector4.One);
        PlainItem("rowname", "List row names", "the names in the lists; off is the usual look", Theme.Text);
        var counting = config.Look("countdown");
        TextItem("countdown", "Respawn countdown", "the time under each ring", config.RingCountdown, v => config.RingCountdown = v, new TextValues
        {
            Size = config.RingText, Colour = config.RingTextColor ?? Vector4.One, Stroke = config.RingTextBorderColor ?? Ink,
            StrokeWidth = config.RingTextBorder, Font = counting.Font, Weight = counting.Weight ?? 0f,
        }, v =>
        {
            (config.RingText, config.RingTextColor, config.RingTextBorderColor, config.RingTextBorder) =
                (v.Size, v.Colour, v.Stroke, (int)MathF.Round(v.StrokeWidth));
            var own = Extra("countdown");
            (own.Font, own.Weight) = (v.Font, v.Weight);
        }, () =>
        {
            (config.RingText, config.RingTextColor, config.RingTextBorderColor, config.RingTextBorder) = (100, null, null, 2);
            config.ItemLooks.Remove("countdown");
        });
    }

    // Every mark's outline, then the ones you gave their own by right-clicking.
    private void DrawIconOutlines()
    {
        var all = config.Look("iconoutline");
        Looks.Next = new Looks.Preview
        {
            Size = all.Size, Colour = all.Colour ?? Ink, Stroke = all.Stroke ?? Vector4.One,
            StrokeWidth = all.StrokeWidth ?? 0f, Thickness = all.Thickness ?? 1f,
        };
        var on = Looks.Section("Mark icon outlines", "the edge around each mark on the map", "dot", true, !all.Off, out var turned);
        if (turned)
        {
            Extra("iconoutline").Off = !on;
            unsaved = true;
        }

        if (on)
        {
            var size = all.Size;
            var colour = all.Colour ?? Ink;
            var stroke = all.Stroke ?? Vector4.One;
            var wide = all.StrokeWidth ?? 0f;
            var thick = all.Thickness ?? 1f;
            var edited = Sliders.Int("Size %##bmark", ref size, 50, 250, "%d", Bar, out _, 100);
            edited |= Looks.Colour("Colour##bmark", ref colour, ImGuiColorEditFlags.NoInputs);
            edited |= Looks.Colour("Stroke##bmark", ref stroke, ImGuiColorEditFlags.NoInputs);
            edited |= Sliders.Float("Stroke width##bmark", ref wide, 0f, 4f, "%.1f", Bar, out _, 0f);
            edited |= Sliders.Float("Thickness##bmark", ref thick, 0.5f, 5f, "%.1f", Bar, out _, 1f);
            if (edited)
            {
                var own = Extra("iconoutline");
                (own.Size, own.Colour, own.Stroke, own.StrokeWidth, own.Thickness) = (size, colour, stroke, wide, thick);
                unsaved = true;
            }

            if (Theme.SmallButton("Back to usual##bmark"))
            {
                config.ItemLooks.Remove("iconoutline");
                unsaved = true;
            }
        }

        SingleMarks("icon", config.EntryBorders);
        Looks.End();
    }

    private void DrawNameOutlines()
    {
        if (config.EntryNameBorders.Count == 0)
            return;

        Looks.Section("Mark name outlines", "names with their own edge; the rest follow Map names", "Aa", true);
        SingleMarks("name", config.EntryNameBorders);
        Looks.End();
    }

    private void SingleMarks(string id, System.Collections.Generic.Dictionary<string, MarkBorder> saved)
    {
        foreach (var (key, border) in new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, MarkBorder>>(saved))
        {
            ImGui.Separator();
            var parts = key.Split('|');
            ImGui.TextUnformatted(parts.Length > 1 ? parts[1] : key);
            var colour = border.Color;
            var wide = border.Width;
            var edited = Looks.Colour($"Colour##{id}{key}", ref colour, ImGuiColorEditFlags.NoInputs);
            edited |= Sliders.Float($"Thickness##{id}{key}", ref wide, 0f, 5f, "%.1f", Bar, out _);
            if (edited)
            {
                (border.Color, border.Width) = (colour, wide);
                unsaved = true;
            }

            if (Theme.SmallButton($"Same as the rest##{id}{key}"))
            {
                saved.Remove(key);
                unsaved = true;
            }
        }
    }

    private void DrawSkyText()
    {
        var day = config.CardDayText ?? Vector4.One;
        var whole = config.Look("sky");
        TextItem("skyall", "All card words", "the switch hides the whole sky card", config.SkyCard, v => config.SkyCard = v, new TextValues
        {
            Size = config.CardTextPercent, Colour = day, Stroke = config.CardTextEdge ?? Ink, StrokeWidth = config.CardTextEdgeWidth,
            Font = config.CardFont, Weight = config.CardTextWeight,
        }, v =>
        {
            (config.CardTextPercent, config.CardTextEdgeWidth, config.CardFont, config.CardTextWeight) = (v.Size, v.StrokeWidth, v.Font, v.Weight);
            if (v.Recoloured)
                config.CardDayText = config.CardNightText = v.Colour;
            if (v.Restroked)
                config.CardTextEdge = v.Stroke;
        },
        () => (config.CardTextPercent, config.CardDayText, config.CardNightText, config.CardTextEdge, config.CardTextEdgeWidth, config.CardFont, config.CardTextWeight) =
            (125, null, null, null, 1f, 0, 0f));

        TextValues Part(string id, int size, Vector4? colour, Vector4? edge, float? wide)
        {
            var look = config.Look(id);
            return new TextValues
            {
                Size = size, Colour = colour ?? day, Stroke = edge ?? config.CardTextEdge ?? Ink,
                StrokeWidth = wide ?? config.CardTextEdgeWidth, Font = look.Font, Weight = look.Weight ?? config.CardTextWeight,
            };
        }

        void Face(string id, TextValues v)
        {
            var own = Extra(id);
            (own.Font, own.Weight) = (v.Font, v.Weight);
        }

        TextItem("skytime", "Time", "the clock on the card", config.CardTime, v => config.CardTime = v,
            Part("sky.time", config.CardTimeSize, config.CardTimeColour, config.CardTimeEdge, config.CardTimeEdgeWidth), v =>
            {
                config.CardTimeSize = v.Size;
                if (v.Recoloured)
                    config.CardTimeColour = v.Colour;
                if (v.Restroked)
                    config.CardTimeEdge = v.Stroke;
                if (v.Rewidened)
                    config.CardTimeEdgeWidth = v.StrokeWidth;
                Face("sky.time", v);
            }, () =>
            {
                (config.CardTimeSize, config.CardTimeColour, config.CardTimeEdge, config.CardTimeEdgeWidth) = (100, null, null, null);
                config.ItemLooks.Remove("sky.time");
            });
        TextItem("skyzone", "Zone name", "the place", config.CardZone, v => config.CardZone = v,
            Part("sky.zone", config.CardZoneSize, config.CardZoneColour, config.CardZoneEdge, config.CardZoneEdgeWidth), v =>
            {
                config.CardZoneSize = v.Size;
                if (v.Recoloured)
                    config.CardZoneColour = v.Colour;
                if (v.Restroked)
                    config.CardZoneEdge = v.Stroke;
                if (v.Rewidened)
                    config.CardZoneEdgeWidth = v.StrokeWidth;
                Face("sky.zone", v);
            }, () =>
            {
                (config.CardZoneSize, config.CardZoneColour, config.CardZoneEdge, config.CardZoneEdgeWidth) = (100, null, null, null);
                config.ItemLooks.Remove("sky.zone");
            });
        TextItem("skycoords", "Coordinates", "where you stand", config.CardCoords, v => config.CardCoords = v,
            Part("sky.coords", config.CardCoordsSize, config.CardCoordsColour, config.CardCoordsEdge, config.CardCoordsEdgeWidth), v =>
            {
                config.CardCoordsSize = v.Size;
                if (v.Recoloured)
                    config.CardCoordsColour = v.Colour;
                if (v.Restroked)
                    config.CardCoordsEdge = v.Stroke;
                if (v.Rewidened)
                    config.CardCoordsEdgeWidth = v.StrokeWidth;
                Face("sky.coords", v);
            }, () =>
            {
                (config.CardCoordsSize, config.CardCoordsColour, config.CardCoordsEdge, config.CardCoordsEdgeWidth) = (100, null, null, null);
                config.ItemLooks.Remove("sky.coords");
            });
        var strip = config.Look("sky.strip");
        TextItem("skystrip", "Timers under the card", "their names and times", config.StripPlace != StripNowhere,
            v => config.StripPlace = v ? StripUnder : StripNowhere,
            Part("sky.strip", config.StripSize, config.StripNameColour, strip.Stroke, strip.StrokeWidth), v =>
            {
                config.StripSize = v.Size;
                if (v.Recoloured)
                    config.StripNameColour = config.StripValueColour = v.Colour;
                Face("sky.strip", v);
                if (v.Restroked)
                    Extra("sky.strip").Stroke = v.Stroke;
                if (v.Rewidened)
                    Extra("sky.strip").StrokeWidth = v.StrokeWidth;
            }, () =>
            {
                (config.StripSize, config.StripNameColour, config.StripValueColour) = (100, null, null);
                config.ItemLooks.Remove("sky.strip");
            });
    }

    private void DrawBorders()
    {
        var head = config.Look("headbox");
        BorderItem("bhead", "List heading boxes", "behind each list's title", config.ItemLooks.ContainsKey("headbox") && !head.Off,
            v => Extra("headbox").Off = !v, new BorderValues
            {
                Size = head.Rounding ?? 4f, Colour = head.Colour ?? Theme.Pink, Stroke = head.Stroke ?? Ink,
                StrokeWidth = head.StrokeWidth ?? 0f, Thickness = head.Thickness ?? 1f,
            }, 16f, v =>
            {
                var own = Extra("headbox");
                (own.Rounding, own.Colour, own.Stroke, own.StrokeWidth, own.Thickness) = (v.Size, v.Colour, v.Stroke, v.StrokeWidth, v.Thickness);
            }, () => config.ItemLooks.Remove("headbox"));
        DrawIconOutlines();
        DrawNameOutlines();

        var panel = config.Look("panel");
        BorderItem("bpanel", "Lantern window", "the line around the window", config.PanelEdgeWidth > 0f,
            v => config.PanelEdgeWidth = v ? 1.5f : 0f, new BorderValues
            {
                Size = panel.Rounding ?? 4f, Colour = config.PanelEdge ?? Ink, Stroke = panel.Stroke ?? Ink,
                StrokeWidth = panel.StrokeWidth ?? 0f, Thickness = config.PanelEdgeWidth,
            }, 16f, v =>
            {
                (config.PanelEdge, config.PanelEdgeWidth) = (v.Colour, v.Thickness);
                var own = Extra("panel");
                (own.Rounding, own.Stroke, own.StrokeWidth) = (v.Size, v.Stroke, v.StrokeWidth);
            }, () =>
            {
                (config.PanelEdge, config.PanelEdgeWidth) = (null, 0f);
                var own = Extra("panel");
                (own.Rounding, own.Stroke, own.StrokeWidth) = (null, null, null);
            });

        var cards = config.Look("cards");
        BorderItem("bcards", "Lantern cards", "the line around each card in the window", cards.Thickness is > 0f,
            v => Extra("cards").Thickness = v ? 1.5f : null, new BorderValues
            {
                Size = cards.Rounding ?? 6f, Colour = cards.Colour ?? Theme.Pink, Stroke = cards.Stroke ?? Ink,
                StrokeWidth = cards.StrokeWidth ?? 0f, Thickness = cards.Thickness ?? 1.5f,
            }, 16f, v =>
            {
                var own = Extra("cards");
                (own.Rounding, own.Colour, own.Stroke, own.StrokeWidth, own.Thickness) = (v.Size, v.Colour, v.Stroke, v.StrokeWidth, v.Thickness);
            }, () => config.ItemLooks.Remove("cards"));

        var sky = config.Look("skyborder");
        BorderItem("bsky", "Sky card", "the line around the card", config.CardBorder, v => config.CardBorder = v, new BorderValues
        {
            Size = config.CardRounding, Colour = config.CardEdge ?? Theme.Pink, Stroke = sky.Stroke ?? Ink,
            StrokeWidth = sky.StrokeWidth ?? 0f, Thickness = config.CardEdgeWidth,
        }, 20f, v =>
        {
            (config.CardRounding, config.CardEdge, config.CardEdgeWidth) = (v.Size, v.Colour, v.Thickness);
            var own = Extra("skyborder");
            (own.Stroke, own.StrokeWidth) = (v.Stroke, v.StrokeWidth);
        }, () =>
        {
            var fresh = new Configuration();
            (config.CardRounding, config.CardEdge, config.CardEdgeWidth) = (fresh.CardRounding, null, fresh.CardEdgeWidth);
            config.ItemLooks.Remove("skyborder");
        });

        // The icon's corners come from its shape, so its size is how big the icon is.
        var icon = config.Look("iconborder");
        Looks.Next = new Looks.Preview
        {
            Size = config.CardIconSize, Colour = config.CardIconBorderColour ?? Theme.Pink, Stroke = icon.Stroke ?? Ink,
            StrokeWidth = icon.StrokeWidth ?? 0f, Thickness = config.CardIconBorderWidth,
        };
        var lit = Looks.Section("Weather icon", "the line around the icon", "dot", true, config.CardIconBorder, out var flipped);
        if (flipped)
        {
            config.CardIconBorder = lit;
            unsaved = true;
        }

        if (lit)
        {
            var size = config.CardIconSize;
            var edge = config.CardIconBorderColour ?? Theme.Pink;
            var stroke = icon.Stroke ?? Ink;
            var wide = icon.StrokeWidth ?? 0f;
            var thick = config.CardIconBorderWidth;
            var edited = Sliders.Int("Size %##bicon", ref size, 50, 200, "%d", Bar, out _, 100);
            edited |= Looks.Colour("Colour##bicon", ref edge, ImGuiColorEditFlags.NoInputs);
            edited |= Looks.Colour("Stroke##bicon", ref stroke, ImGuiColorEditFlags.NoInputs);
            edited |= Sliders.Float("Stroke width##bicon", ref wide, 0f, 4f, "%.1f", Bar, out _, 0f);
            edited |= Sliders.Float("Thickness##bicon", ref thick, 0.5f, 5f, "%.1f", Bar, out _);
            if (edited)
            {
                (config.CardIconSize, config.CardIconBorderColour, config.CardIconBorderWidth) = (size, edge, thick);
                var own = Extra("iconborder");
                (own.Stroke, own.StrokeWidth) = (stroke, wide);
                unsaved = true;
            }
        }

        Looks.End();

        var ring = config.Look("ring");
        Looks.Next = new Looks.Preview
        {
            Size = config.RingSize, Colour = config.RingColor ?? Theme.BrandPink, Stroke = ring.Stroke ?? Ink,
            StrokeWidth = ring.StrokeWidth ?? 0f, Thickness = config.RingThickness,
        };
        var on = Looks.Section("Respawn ring", "the ring where a monster died", "dot", true, config.RingShow, out var turned);
        if (turned)
        {
            config.RingShow = on;
            unsaved = true;
        }

        if (on)
        {
            var size = config.RingSize;
            var colour = config.RingColor ?? Theme.BrandPink;
            var stroke = ring.Stroke ?? Ink;
            var wide = ring.StrokeWidth ?? 0f;
            float thick = config.RingThickness;
            var edited = Sliders.Int("Size %##bring", ref size, 50, 250, "%d", Bar, out _, 100);
            var painted = Looks.Colour("Colour##bring", ref colour, ImGuiColorEditFlags.NoInputs);
            edited |= painted;
            edited |= Looks.Colour("Stroke##bring", ref stroke, ImGuiColorEditFlags.NoInputs);
            edited |= Sliders.Float("Stroke width##bring", ref wide, 0f, 4f, "%.1f", Bar, out _, 0f);
            edited |= Sliders.Float("Thickness##bring", ref thick, 1f, 6f, "%.0f", Bar, out _);
            if (edited)
            {
                (config.RingSize, config.RingThickness) = (size, (int)MathF.Round(thick));
                if (painted)
                    config.RingColor = colour;
                var own = Extra("ring");
                (own.Stroke, own.StrokeWidth) = (stroke, wide);
                unsaved = true;
            }
        }

        Looks.End();
    }
}
