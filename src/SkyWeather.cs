using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace MapSidebar;

/// <summary>
/// An animation for every weather in the game, each made of one or a few moving layers, drawn over the sky card.
/// </summary>
public static class SkyWeather
{
    private enum Move
    {
        Cloud, Rain, Flake, Rise, Streak, Wave, Bolt, Glint, Ring, Swirl, Bubble, Meteor, Shard, Sea, Tint, Zap, Beam, Petal, Funnel,
    }

    // What moves, its colour and strength, how many, how fast and how big.
    private readonly record struct Fx(Move Move, uint Rgb, float Alpha, int Count, float Speed, float Size);

    private static Fx F(Move move, uint rgb, float alpha, int count, float speed = 1f, float size = 1f) => new(move, rgb, alpha, count, speed, size);

    private const uint White = 0xFFFFFF, Water = 0x4A8CF2, Deep = 0x1E4FA8, Slate = 0x7A7F99, Ink = 0x2A2140, Gold = 0xFFC93C,
        Orange = 0xFF8A2A, Red = 0xE0343C, Pink = 0xFF7BB8, Violet = 0x9B5CE0, Purple = 0x55207A, Teal = 0x2FD6C0, Green = 0x4FC46A,
        Sand = 0xC49348, Ash = 0x6E6670, Cyan = 0x55D8FF, Lilac = 0xC9B6FF, Rose = 0xD9486E;

    private static readonly Dictionary<string, Fx[]> Weathers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Clear Skies"] = new[] { F(Move.Glint, Gold, 0.9f, 4, 0.6f) },
        ["Fair Skies"] = new[] { F(Move.Cloud, White, 0.55f, 2, 0.7f, 0.8f) },
        ["Clouds"] = new[] { F(Move.Cloud, White, 0.8f, 4) },
        ["Fog"] = new[] { F(Move.Tint, White, 0.12f, 1), F(Move.Cloud, White, 0.9f, 6, 0.6f, 1.9f) },
        ["Wind"] = new[] { F(Move.Wave, White, 0.8f, 7, 1f) },
        ["Gales"] = new[] { F(Move.Wave, White, 0.85f, 13, 2.8f, 1.3f) },
        ["Rain"] = new[] { F(Move.Tint, Slate, 0.16f, 1), F(Move.Cloud, Slate, 0.45f, 4), F(Move.Rain, Water, 0.75f, 24) },
        ["Showers"] = new[] { F(Move.Tint, Slate, 0.2f, 1), F(Move.Cloud, Slate, 0.45f, 4), F(Move.Rain, Water, 0.65f, 42, 1.4f) },
        ["Thunder"] = new[] { F(Move.Cloud, Slate, 0.55f, 4), F(Move.Bolt, Gold, 0.95f, 1) },
        ["Thunderstorms"] = new[] { F(Move.Cloud, Slate, 0.55f, 4), F(Move.Rain, Water, 0.6f, 36, 1.5f), F(Move.Bolt, Gold, 0.95f, 1) },
        ["Dust Storms"] = new[] { F(Move.Streak, Sand, 0.65f, 18, 1.8f, 0.6f), F(Move.Flake, Sand, 0.7f, 16, 3f, 0.7f) },
        ["Sandstorms"] = new[] { F(Move.Tint, Sand, 0.22f, 1), F(Move.Wave, Sand, 0.75f, 16, 2.4f, 0.8f) },
        ["Hot Spells"] = new[] { F(Move.Rise, Orange, 0.6f, 14, 0.6f) },
        ["Heat Waves"] = new[] { F(Move.Wave, Orange, 0.55f, 8, 0.25f, 1.6f), F(Move.Rise, Red, 0.45f, 8, 0.8f) },
        ["Snow"] = new[] { F(Move.Flake, White, 0.9f, 24) },
        ["Blizzards"] = new[] { F(Move.Flake, White, 0.95f, 55, 3.2f), F(Move.Streak, White, 0.6f, 8, 2.5f) },
        ["Gloom"] = new[] { F(Move.Tint, Purple, 0.22f, 1), F(Move.Rise, Violet, 0.7f, 14, 0.4f) },
        ["Auroras"] = new[] { F(Move.Wave, Teal, 0.5f, 5, 0.2f, 2.4f), F(Move.Wave, Violet, 0.4f, 4, 0.14f, 2.8f) },
        ["Darkness"] = new[] { F(Move.Tint, Ink, 0.4f, 1), F(Move.Swirl, Purple, 0.8f, 14, 0.5f) },
        ["Tension"] = new[] { F(Move.Ring, Red, 0.6f, 3, 1.8f) },
        ["Storm Clouds"] = new[] { F(Move.Cloud, Ink, 0.45f, 5, 2.2f, 1.2f) },
        ["Rough Seas"] = new[] { F(Move.Sea, Deep, 0.75f, 3, 1.8f, 1.5f), F(Move.Rain, Water, 0.5f, 14, 1.2f) },
        ["Louring"] = new[] { F(Move.Tint, Ash, 0.25f, 1), F(Move.Cloud, Ash, 0.6f, 4, 0.5f, 1.3f) },
        ["Eruptions"] = new[] { F(Move.Rise, Orange, 0.9f, 20, 1.8f, 1.3f), F(Move.Rise, Red, 0.8f, 12, 1.2f), F(Move.Cloud, Ash, 0.5f, 3) },
        ["Irradiance"] = new[] { F(Move.Beam, Gold, 0.3f, 4, 0.5f) },
        ["Core Radiation"] = new[] { F(Move.Ring, Green, 0.6f, 4, 0.8f), F(Move.Rise, Green, 0.6f, 10) },
        ["Shelf Clouds"] = new[] { F(Move.Cloud, Slate, 0.65f, 6, 1.1f, 1.4f) },
        ["Oppression"] = new[] { F(Move.Tint, Ink, 0.28f, 1), F(Move.Rain, Ink, 0.45f, 14, 0.35f, 1.8f) },
        ["Umbral Wind"] = new[] { F(Move.Wave, Violet, 0.75f, 11, 1.6f) },
        ["Umbral Static"] = new[] { F(Move.Zap, Violet, 0.85f, 5, 1.2f) },
        ["Smoke"] = new[] { F(Move.Bubble, Ash, 0.45f, 12, 0.5f, 1.8f) },
        ["Royal Levin"] = new[] { F(Move.Zap, Gold, 0.9f, 4), F(Move.Bolt, Gold, 0.95f, 2) },
        ["Hyperelectricity"] = new[] { F(Move.Zap, Cyan, 0.95f, 9, 2.4f) },
        ["CutScene"] = new[] { F(Move.Tint, Ink, 0.2f, 1), F(Move.Glint, White, 0.8f, 3) },
        ["Multiplicity"] = new[] { F(Move.Ring, Cyan, 0.5f, 3), F(Move.Ring, Pink, 0.5f, 3, 1.3f) },
        ["Dragonstorms"] = new[] { F(Move.Funnel, Teal, 0.6f, 1), F(Move.Rain, Teal, 0.5f, 20, 1.5f), F(Move.Bolt, Cyan, 0.9f, 1) },
        ["Subterrain"] = new[] { F(Move.Tint, 0x6B4A2A, 0.25f, 1), F(Move.Rain, Sand, 0.6f, 10, 0.5f, 0.5f) },
        ["Concordance"] = new[] { F(Move.Swirl, Gold, 0.85f, 8, 0.5f), F(Move.Swirl, Cyan, 0.85f, 8, -0.5f, 1.4f) },
        ["Beyond Time"] = new[] { F(Move.Ring, Lilac, 0.6f, 4, 0.35f), F(Move.Swirl, White, 0.7f, 12, 0.15f) },
        ["Demonic Infinity"] = new[] { F(Move.Tint, Red, 0.18f, 1), F(Move.Swirl, Red, 0.85f, 18, 1.4f) },
        ["Dimensional Disruption"] = new[] { F(Move.Shard, Violet, 0.75f, 12, 0.4f), F(Move.Zap, Pink, 0.7f, 3) },
        ["Revelstorms"] = new[] { F(Move.Petal, Gold, 0.85f, 14, 2f), F(Move.Petal, Pink, 0.85f, 14, 1.5f), F(Move.Wave, White, 0.5f, 6, 1.5f) },
        ["Eternal Bliss"] = new[] { F(Move.Petal, Pink, 0.85f, 18, 0.5f) },
        ["Wyrmstorms"] = new[] { F(Move.Funnel, Violet, 0.65f, 2, 1.4f), F(Move.Wave, Lilac, 0.7f, 8, 2f) },
        ["Quicklevin"] = new[] { F(Move.Bolt, Cyan, 0.95f, 3, 2.2f), F(Move.Rain, Cyan, 0.5f, 16, 2f) },
        ["White Cyclones"] = new[] { F(Move.Funnel, White, 0.85f, 2), F(Move.Flake, White, 0.8f, 18, 2.5f) },
        ["Ultimania"] = new[] { F(Move.Glint, Pink, 0.95f, 6, 2f), F(Move.Glint, Cyan, 0.95f, 6, 1.5f), F(Move.Ring, Gold, 0.5f, 2) },
        ["Moonlight"] = new[] { F(Move.Beam, Lilac, 0.3f, 2, 0.2f), F(Move.Glint, White, 0.9f, 7, 0.4f) },
        ["Red Moon"] = new[] { F(Move.Tint, Red, 0.2f, 1), F(Move.Ring, Red, 0.55f, 2, 0.4f) },
        ["Scarlet"] = new[] { F(Move.Petal, Red, 0.8f, 16, 0.9f) },
        ["Flames"] = new[] { F(Move.Sea, Orange, 0.8f, 3, 2.6f, 1.2f), F(Move.Rise, Gold, 0.85f, 16, 1.4f) },
        ["Tsunamis"] = new[] { F(Move.Sea, Water, 0.75f, 4, 2.4f, 2.4f) },
        ["Cyclones"] = new[] { F(Move.Funnel, Slate, 0.75f, 1, 1.6f), F(Move.Wave, White, 0.6f, 6, 2f) },
        ["Geostorms"] = new[] { F(Move.Shard, Sand, 0.85f, 14, 1.2f), F(Move.Streak, Sand, 0.5f, 10, 1.5f) },
        ["True Blue"] = new[] { F(Move.Tint, Water, 0.22f, 1), F(Move.Bubble, Water, 0.7f, 12) },
        ["Umbral Turbulence"] = new[] { F(Move.Funnel, Purple, 0.6f, 2, 2f), F(Move.Zap, Violet, 0.8f, 4) },
        ["Everlasting Light"] = new[] { F(Move.Tint, White, 0.3f, 1), F(Move.Beam, White, 0.5f, 6, 0.15f), F(Move.Glint, Gold, 0.9f, 5) },
        ["Termination"] = new[] { F(Move.Tint, Ink, 0.3f, 1), F(Move.Zap, Red, 0.9f, 5, 0.8f) },
        ["Dreams"] = new[] { F(Move.Bubble, Pink, 0.55f, 9, 0.3f, 1.4f), F(Move.Bubble, Lilac, 0.55f, 9, 0.22f), F(Move.Glint, White, 0.8f, 4, 0.5f) },
        ["Brilliance"] = new[] { F(Move.Glint, White, 1f, 10, 1.4f, 1.4f), F(Move.Beam, Gold, 0.25f, 3) },
        ["Umbral Flare"] = new[] { F(Move.Ring, Orange, 0.7f, 3, 1.4f), F(Move.Rise, Violet, 0.75f, 14, 1.3f) },
        ["Umbral Duststorms"] = new[] { F(Move.Tint, Purple, 0.15f, 1), F(Move.Wave, Sand, 0.7f, 12, 2f), F(Move.Flake, Violet, 0.7f, 14, 2.6f, 0.7f) },
        ["Umbral Levin"] = new[] { F(Move.Zap, Lilac, 0.85f, 4), F(Move.Bolt, Violet, 0.95f, 2, 1.3f) },
        ["Umbral Tempest"] = new[] { F(Move.Cloud, Purple, 0.45f, 4, 2.5f), F(Move.Rain, Violet, 0.65f, 34, 1.7f), F(Move.Bolt, Lilac, 0.95f, 1) },
        ["Starshower"] = new[] { F(Move.Meteor, Gold, 0.95f, 6), F(Move.Glint, White, 0.8f, 6) },
        ["Delirium"] = new[] { F(Move.Swirl, Pink, 0.85f, 10, 2f), F(Move.Swirl, Green, 0.8f, 10, -1.6f, 1.6f) },
        ["Firestorms"] = new[] { F(Move.Funnel, Orange, 0.65f, 2, 1.8f), F(Move.Rise, Red, 0.85f, 24, 2f) },
        ["Spectral Current"] = new[] { F(Move.Wave, Cyan, 0.6f, 7, 0.7f, 2f), F(Move.Bubble, Teal, 0.6f, 10, 0.6f, 0.7f) },
        ["Climactic"] = new[] { F(Move.Beam, Rose, 0.35f, 5, 1.4f), F(Move.Ring, Gold, 0.6f, 3, 1.2f) },
        ["Moon Dust"] = new[] { F(Move.Flake, Lilac, 0.85f, 30, 0.35f, 0.6f) },
        ["Astromagnetic Storms"] = new[] { F(Move.Ring, Cyan, 0.55f, 3), F(Move.Zap, Lilac, 0.8f, 4), F(Move.Meteor, White, 0.7f, 2, 0.7f) },
        ["Apocalypse"] = new[] { F(Move.Tint, Red, 0.25f, 1), F(Move.Meteor, Orange, 0.95f, 7, 1.5f, 1.4f), F(Move.Rise, Ash, 0.6f, 12) },
        ["Polarization"] = new[] { F(Move.Streak, Red, 0.65f, 8, 0.8f), F(Move.Streak, Water, 0.65f, 8, -0.8f) },
        ["Projection"] = new[] { F(Move.Beam, Cyan, 0.3f, 5, 1.8f, 0.5f), F(Move.Shard, Cyan, 0.5f, 6, 0.3f) },
        ["Pandæmonium"] = new[] { F(Move.Tint, Purple, 0.3f, 1), F(Move.Funnel, Rose, 0.55f, 1), F(Move.Swirl, Red, 0.8f, 10) },
        ["Ultimatum"] = new[] { F(Move.Ring, White, 0.7f, 2, 2.4f), F(Move.Tint, Rose, 0.18f, 1), F(Move.Zap, Red, 0.8f, 3) },
        ["Inevitability"] = new[] { F(Move.Rain, Rose, 0.55f, 16, 0.4f, 1.4f), F(Move.Ring, Ink, 0.45f, 2, 0.5f) },
        ["Transcendence"] = new[] { F(Move.Beam, Lilac, 0.4f, 4, 0.3f, 1.6f), F(Move.Rise, White, 0.9f, 18, 0.5f) },
        ["Vacuity"] = new[] { F(Move.Tint, Ash, 0.35f, 1), F(Move.Swirl, White, 0.55f, 6, 0.25f, 1.8f) },
        ["Lyrical Catharsis"] = new[] { F(Move.Wave, Pink, 0.7f, 5, 0.9f, 1.8f), F(Move.Petal, Lilac, 0.8f, 10, 0.7f) },
        ["Liminality"] = new[] { F(Move.Sea, Lilac, 0.55f, 3, 0.6f), F(Move.Rise, White, 0.7f, 8, 0.25f) },
        ["Reminiscence"] = new[] { F(Move.Petal, Gold, 0.7f, 10, 0.35f), F(Move.Bubble, White, 0.4f, 7, 0.25f) },
        ["Ominous Clouds"] = new[] { F(Move.Tint, Purple, 0.18f, 1), F(Move.Cloud, Purple, 0.55f, 5, 0.6f, 1.3f) },
        ["Atmospheric Phantasms"] = new[] { F(Move.Bubble, Cyan, 0.45f, 6, 0.35f, 2.2f), F(Move.Wave, Lilac, 0.35f, 4, 0.3f, 2f) },
        ["Illusory Disturbances"] = new[] { F(Move.Ring, Violet, 0.5f, 5, 0.6f), F(Move.Shard, Pink, 0.55f, 8, 0.25f) },
        ["Auroral Mirages"] = new[] { F(Move.Wave, Green, 0.45f, 5, 0.18f, 2.6f), F(Move.Wave, Pink, 0.4f, 4, 0.24f, 2.2f) },
        ["Electrostatic Dust"] = new[] { F(Move.Flake, Sand, 0.8f, 24, 1.2f, 0.7f), F(Move.Zap, Cyan, 0.85f, 3) },
        ["Meteor Showers"] = new[] { F(Move.Meteor, White, 0.95f, 9, 1.3f) },
        ["Sporing Mist"] = new[] { F(Move.Streak, Green, 0.35f, 8, 0.06f, 2f), F(Move.Rise, Green, 0.8f, 18, 0.3f, 1.4f) },
        ["Dying Breath"] = new[] { F(Move.Tint, Ash, 0.2f, 1), F(Move.Rise, Ash, 0.75f, 12, 0.2f, 1.6f) },
        ["Annealing Winds"] = new[] { F(Move.Wave, Orange, 0.75f, 9, 1.8f), F(Move.Flake, Gold, 0.85f, 12, 2.4f, 0.7f) },
        ["Glass Storms"] = new[] { F(Move.Shard, Cyan, 0.85f, 18, 1.8f), F(Move.Streak, White, 0.6f, 8, 1.8f) },
        ["Gravitational Flux"] = new[] { F(Move.Ring, Violet, 0.65f, 4, -0.9f), F(Move.Rise, Lilac, 0.8f, 12, 0.7f) },
        ["Bubble Bloom"] = new[] { F(Move.Bubble, Teal, 0.75f, 16, 0.8f), F(Move.Petal, Pink, 0.75f, 6, 0.4f) },
        ["Auroral Flares"] = new[] { F(Move.Beam, Teal, 0.35f, 4, 0.8f), F(Move.Wave, Rose, 0.55f, 5, 0.5f, 2f) },
        ["Floracane"] = new[] { F(Move.Funnel, Green, 0.65f, 1, 1.3f), F(Move.Petal, Pink, 0.9f, 20, 2.2f) },
    };

    private static float Frac(float v) => v - MathF.Floor(v);

    // A steady made-up number from 0 to 1 for this one of these, so each keeps its own size and shape.
    private static float Roll(int i, int salt) => Frac(MathF.Sin((i * 12.9898f) + (salt * 78.233f)) * 43758.547f);

    public static void Draw(ImDrawListPtr draw, string name, Vector2 min, Vector2 size, float scale, float alpha)
    {
        if (!Weathers.TryGetValue(name, out var layers))
        {
            // A weather added by a later patch still gets something of its own colour.
            if (name.Length == 0)
                return;
            var hash = 0u;
            foreach (var c in name)
                hash = (hash * 31) + c;
            layers = new[] { F((Move)(hash % 2 == 0 ? (int)Move.Glint : (int)Move.Swirl), (hash * 2654435761u) & 0xFFFFFF, 0.8f, 8) };
        }

        for (var i = 0; i < layers.Length; i++)
            Layer(draw, layers[i], i, min, size, scale, alpha);
    }

    private static void Layer(ImDrawListPtr draw, Fx fx, int layer, Vector2 min, Vector2 size, float scale, float alpha)
    {
        var time = (float)ImGui.GetTime();
        var t = time * fx.Speed;
        // Big enough to read on the card at a glance.
        var s = scale * fx.Size * 1.7f;
        uint Colour(float strength) => ImGui.GetColorU32(new Vector4(((fx.Rgb >> 16) & 255) / 255f, ((fx.Rgb >> 8) & 255) / 255f,
            (fx.Rgb & 255) / 255f, Math.Clamp(strength, 0f, 1f) * alpha));
        var colour = Colour(fx.Alpha);
        var max = min + size;
        var middle = min + (size / 2f);

        // Spread out by number, moving with time and wrapping round the card. Layers don't sit on each other.
        Vector2 Spot(int i, float speedX, float speedY) => min + new Vector2(
            Frac((i * 0.6180339f) + (layer * 0.31f) + (t * speedX)) * size.X,
            Frac((i * 0.3819661f) + (layer * 0.17f) + (t * speedY * (1f + (i % 3 * 0.15f)))) * size.Y);

        switch (fx.Move)
        {
            case Move.Tint:
                draw.AddRectFilled(min, max, Colour(fx.Alpha * (0.85f + (0.15f * MathF.Sin(time)))), 10f * scale);
                return;

            case Move.Bolt:
                for (var i = 0; i < fx.Count; i++)
                {
                    var beat = (time * Math.Abs(fx.Speed) + (i * 1.7f) + layer) % 5f;
                    if (beat is not (< 0.12f or > 0.22f and < 0.3f))
                        continue;

                    draw.AddRectFilled(min, max, Colour(0.18f), 10f * scale);
                    var top = new Vector2(min.X + (size.X * (0.84f - (i * 0.27f))), min.Y);
                    var a = top + new Vector2(-7f * scale, size.Y * 0.45f);
                    var b = top + new Vector2(2f * scale, size.Y * 0.45f);
                    draw.AddLine(top, a, colour, 2f * scale);
                    draw.AddLine(a, b, colour, 2f * scale);
                    draw.AddLine(b, top + new Vector2(-9f * scale, size.Y * 0.9f), colour, 2f * scale);
                }

                return;

            case Move.Sea:
                for (var w = 0; w < fx.Count; w++)
                {
                    var last = Vector2.Zero;
                    for (var step = 0; step <= 30; step++)
                    {
                        var x = size.X * step / 30f;
                        var y = size.Y - ((4f + (w * 6f)) * scale) + (MathF.Sin((step * 0.55f) + (t * (w % 2 == 0 ? 1.6f : -1.2f)) + w) * 3f * s);
                        var here = min + new Vector2(x, y);
                        if (step > 0)
                            draw.AddLine(last, here, Colour(fx.Alpha - (w * 0.12f)), 2f * s);
                        last = here;
                    }
                }

                return;

            case Move.Funnel:
                for (var f = 0; f < fx.Count; f++)
                {
                    var centreX = min.X + (Frac(0.78f - (f * 0.34f) + (t * 0.03f)) * size.X);
                    for (var ring = 0; ring < 6; ring++)
                    {
                        var width = (16f - (ring * 2.3f)) * s;
                        var at = new Vector2(centreX + (MathF.Sin((t * 3f) + ring) * 3f * scale), min.Y + (size.Y * (0.16f + (ring * 0.14f))));
                        var turn = (t * 5f) + (ring * 1.3f);
                        draw.AddLine(at + new Vector2(-width + (MathF.Cos(turn) * 3f * scale), 0), at + new Vector2(width, MathF.Sin(turn) * 2f * scale), colour, 1.6f * scale);
                    }
                }

                return;
        }

        if (fx.Move == Move.Rain)
        {
            Rain(draw, fx, layer, min, size, scale, Colour);
            return;
        }

        var even = s;
        for (var i = 0; i < fx.Count; i++)
        {
            // Each one between a bit over half and one and a half times the usual size.
            s = even * (0.55f + (Roll(i, layer + 1) * 0.95f));
            switch (fx.Move)
            {
                case Move.Cloud:
                {
                    // Each its own size and shape, drifting right across at its own pace and round again.
                    var c = size.Y / 56f * fx.Size * (0.55f + (Roll(i, layer + 2) * 0.85f));
                    var humps = 2 + (int)(Roll(i, layer + 3) * 3.99f);
                    var body = (22f + (humps * 11f)) * c;
                    var wide = body + (12f * c);
                    var at = min + new Vector2((Frac((i * 0.37f) + (layer * 0.2f) + (t * (0.009f + (Roll(i, layer + 4) * 0.012f)))) * (size.X + wide)) - wide,
                        size.Y * (0.14f + (Roll(i, layer + 5) * 0.62f)));
                    var puff = Colour(fx.Alpha * (0.4f + (Roll(i, layer + 6) * 0.25f)));
                    // A flat underside with heaps on top, biggest towards the middle and none quite alike.
                    var base_ = (9f + (Roll(i, layer + 7) * 6f)) * c;
                    Span<Vector3> round = stackalloc Vector3[8];
                    round[0] = new Vector3(at.X + (base_ / 2f), at.Y + (base_ / 2f), base_ / 2f);
                    round[1] = new Vector3(at.X + body - (base_ / 2f), at.Y + (base_ / 2f), base_ / 2f);
                    for (var h = 0; h < humps; h++)
                    {
                        var along = (h + 0.5f) / humps;
                        var high = (5f + (MathF.Sin(along * MathF.PI) * 7f) + (Roll(i + (h * 7), layer + 8) * 6f)) * c;
                        var x = Math.Clamp(along * body, high * 0.7f, Math.Max(high * 0.7f, body - (high * 0.7f)));
                        round[h + 2] = new Vector3(at.X + x, at.Y + (base_ * 0.25f * Roll(i + h, layer + 9)), high);
                    }

                    var flat = (round[0].X, at.Y, round[1].X, at.Y + base_);
                    Fill(draw, round[..(humps + 2)], flat, puff, min.Y, min.Y + size.Y);
                    break;
                }

                case Move.Flake:
                {
                    // Like the rain: each falls at its own pace and starts somewhere new every time round,
                    // swaying and drifting by its own amount, so they never line up.
                    var fall = (t * (0.11f + (Roll(i, layer + 13) * 0.14f))) + Roll(i, layer + 14);
                    var round_ = (int)(MathF.Floor(fall) % 997f);
                    var sway = MathF.Sin((time * (0.6f + Roll(i, layer + 15))) + (Roll(i, layer + 16) * MathF.Tau)) * (2f + (Roll(i, layer + 17) * 4f)) * scale;
                    var reach = 2.1f * s;
                    var at = new Vector2(
                        min.X + (Frac(Roll(i + (round_ * 31), layer + 18) + (Frac(fall) * (Roll(i, layer + 19) - 0.4f) * 0.25f)) * size.X) + sway,
                        min.Y + (Frac(fall) * (size.Y + (reach * 4f))) - (reach * 2f));
                    if (Roll(i, 11) < 0.6f)
                    {
                        draw.AddCircleFilled(at, reach * 0.75f, colour, 8);
                        break;
                    }

                    for (var arm = 0; arm < 3; arm++)
                    {
                        var angle = (arm * MathF.PI / 3f) + (time * (Roll(i, 12) - 0.5f)) + i;
                        var way = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * reach * 1.5f;
                        draw.AddLine(at - way, at + way, colour, 1.1f * scale);
                    }
                    break;
                }

                case Move.Rise:
                {
                    var at = Spot(i, 0f, -0.22f) + new Vector2(MathF.Sin((time * 1.5f) + i) * 4f * scale, 0);
                    draw.AddCircleFilled(at, (1f + (i % 3 * 0.6f)) * s, colour, 8);
                    break;
                }

                case Move.Streak:
                {
                    var at = Spot(i, 0.25f * (1f + (i % 3 * 0.2f)), 0f);
                    draw.AddLine(at, at + new Vector2(24f * s, 0), colour, 1.4f * s);
                    break;
                }

                case Move.Wave:
                {
                    var at = Spot(i, 0.22f * (1f + (i % 3 * 0.2f)), 0f);
                    var last = at;
                    for (var step = 1; step <= 5; step++)
                    {
                        var here = at + new Vector2(step * 6f * s, MathF.Sin((step * 1.1f) + (t * 2f) + i) * 3f * s);
                        draw.AddLine(last, here, colour, 1.4f * s);
                        last = here;
                    }

                    break;
                }

                case Move.Glint:
                {
                    var at = Spot(i + 3, 0f, 0f);
                    var reach = Math.Max(MathF.Sin((t * 2.4f) + (i * 1.9f)), 0f) * 4.5f * s;
                    draw.AddLine(at - new Vector2(reach, 0), at + new Vector2(reach, 0), colour, 1.3f * scale);
                    draw.AddLine(at - new Vector2(0, reach), at + new Vector2(0, reach), colour, 1.3f * scale);
                    break;
                }

                case Move.Ring:
                {
                    // Growing from the middle, or closing in on it when the speed is negative.
                    var grown = Frac((t * 0.35f) + (i / (float)fx.Count) + (layer * 0.13f));
                    var centre = middle + new Vector2(size.X * (layer % 2 == 0 ? 0.18f : -0.1f), 0);
                    draw.AddCircle(centre, grown * size.X * 0.35f * fx.Size, Colour(fx.Alpha * (1f - grown)), 40, 1.6f * scale);
                    break;
                }

                case Move.Swirl:
                {
                    var angle = (t * 1.2f) + (i * MathF.Tau / fx.Count);
                    var out_ = 0.55f + (Frac(i * 0.61f) * 0.45f);
                    var at = middle + new Vector2(MathF.Cos(angle) * size.X * 0.42f * out_, MathF.Sin(angle) * size.Y * 0.42f * out_);
                    draw.AddCircleFilled(at, (1.4f + (i % 3 * 0.5f)) * s, colour, 8);
                    break;
                }

                case Move.Bubble:
                {
                    var at = Spot(i, 0.01f, -0.15f) + new Vector2(MathF.Sin(time + i) * 3f * scale, 0);
                    draw.AddCircle(at, (2f + (i % 3 * 1.4f)) * s, colour, 16, 1.2f * scale);
                    break;
                }

                case Move.Meteor:
                {
                    var at = Spot(i, -0.35f, 0.5f);
                    draw.AddLine(at, at + new Vector2(12f, -8f) * s, Colour(fx.Alpha * 0.55f), 1.5f * s);
                    draw.AddCircleFilled(at, 2f * s, colour, 8);
                    break;
                }

                case Move.Shard:
                {
                    var at = Spot(i, 0.12f, 0.25f);
                    var turn = (t * 3f) + i;
                    Vector2 Corner(float a, float r) => at + new Vector2(MathF.Cos(turn + a), MathF.Sin(turn + a)) * r * s;
                    draw.AddTriangleFilled(Corner(0f, 5f), Corner(2.4f, 3f), Corner(4.1f, 2.5f), colour);
                    break;
                }

                case Move.Zap:
                {
                    // Jumps to a new place a few times a second.
                    var jump = (int)(time * Math.Abs(fx.Speed) * 4f) + (i * 7) + layer;
                    var at = min + new Vector2(Frac(jump * 0.6180339f) * size.X, Frac(jump * 0.7548776f) * size.Y);
                    var a = at + new Vector2(4f, 3f) * s;
                    var b = at + new Vector2(1f, 5f) * s;
                    draw.AddLine(at, a, colour, 1.4f * scale);
                    draw.AddLine(a, b, colour, 1.4f * scale);
                    draw.AddLine(b, at + new Vector2(6f, 10f) * s, colour, 1.4f * scale);
                    break;
                }

                case Move.Beam:
                {
                    var x = Frac((i / (float)fx.Count) + (t * 0.04f) + (layer * 0.1f)) * size.X;
                    var width = (6f + (i % 3 * 4f)) * s;
                    var top = min + new Vector2(x, 0);
                    draw.AddQuadFilled(top, top + new Vector2(width * 0.6f, 0), new Vector2(top.X + width - (10f * scale), max.Y),
                        new Vector2(top.X - (10f * scale), max.Y), Colour(fx.Alpha * (0.7f + (0.3f * MathF.Sin((t * 2f) + i)))));
                    break;
                }

                case Move.Petal:
                {
                    var at = Spot(i, 0.1f, 0.2f) + new Vector2(MathF.Sin((time * 1.3f) + i) * 5f * scale, 0);
                    var turn = (t * 2f) + i;
                    var half = new Vector2(MathF.Cos(turn), MathF.Sin(turn)) * 2.2f * s;
                    draw.AddCircleFilled(at + half, 2f * s, colour, 8);
                    draw.AddCircleFilled(at - half, 1.4f * s, colour, 8);
                    break;
                }
            }
        }
    }

    // Rain falls fast, all on one slant, in three depths: thin faint drops far off, long bright ones close,
    // each a streak that fades towards its tail, with a splash where the nearer ones land.
    private static void Rain(ImDrawListPtr draw, Fx fx, int layer, Vector2 min, Vector2 size, float scale, Func<float, uint> colour)
    {
        const float Lean = 0.26f;
        var time = (float)ImGui.GetTime();
        var ground = min.Y + size.Y - (2f * scale);
        var drops = (int)(fx.Count * 2.4f);
        for (var i = 0; i < drops; i++)
        {
            var depth = i % 3;
            var near = 0.55f + (depth * 0.3f);
            var length = (9f + (depth * 6f)) * fx.Size * scale * (0.6f + (Roll(i, layer + 1) * 0.8f));
            // Card heights a second; each drop a touch different, so they don't fall in ranks.
            var speed = (1.3f + (depth * 0.55f) + (Frac(i * 0.754877f) * 0.3f)) * fx.Speed;
            var fall = (time * speed) + Frac((i * 0.381966f) + (layer * 0.17f));
            var done = Frac(fall);
            // A new place across each time round.
            var across = Frac((i * 0.618034f) + (layer * 0.31f) + (MathF.Floor(fall) * 0.443f));
            var y = min.Y + (done * (size.Y + length)) - length;
            var x = min.X + (across * (size.X + (size.Y * Lean))) - ((y - min.Y) * Lean);

            var head = new Vector2(x - (length * Lean), y + length);
            var tail = new Vector2(x, y);
            var half = Vector2.Lerp(tail, head, 0.5f);
            var width = (1.1f + (depth * 0.5f)) * scale;
            draw.AddLine(tail, half, colour(fx.Alpha * near * 0.4f), width);
            draw.AddLine(half, head, colour(fx.Alpha * near * 1.15f), width);

            // Landing: two flecks thrown up and apart, fading as they go.
            if (depth == 0 || done < 0.86f)
                continue;

            var burst = (done - 0.86f) / 0.14f;
            var foot = new Vector2(min.X + (across * (size.X + (size.Y * Lean))) - (size.Y * Lean), ground);
            var out_ = (2f + (burst * 4f)) * scale;
            var up = MathF.Sin(burst * MathF.PI) * 3.5f * scale;
            var fleck = colour(fx.Alpha * (1f - burst));
            draw.AddCircleFilled(foot + new Vector2(-out_, -up), 1.1f * scale, fleck, 6);
            draw.AddCircleFilled(foot + new Vector2(out_, -up * 0.8f), 1.1f * scale, fleck, 6);
            draw.AddLine(foot - new Vector2(out_ * 0.8f, 0), foot + new Vector2(out_ * 0.8f, 0), fleck, scale);
        }
    }

    // Circles and one box filled as a single shape, row by row, so where they overlap isn't any darker.
    private static void Fill(ImDrawListPtr draw, ReadOnlySpan<Vector3> circles, (float Left, float Top, float Right, float Bottom) box,
        uint colour, float from, float to)
    {
        var top = box.Top;
        var bottom = box.Bottom;
        foreach (var c in circles)
        {
            top = Math.Min(top, c.Y - c.Z);
            bottom = Math.Max(bottom, c.Y + c.Z);
        }

        Span<Vector2> runs = stackalloc Vector2[circles.Length + 1];
        for (var y = MathF.Floor(Math.Max(top, from)); y < Math.Min(bottom, to); y += 1f)
        {
            var count = 0;
            var at = y + 0.5f;
            foreach (var c in circles)
            {
                var off = at - c.Y;
                if (MathF.Abs(off) >= c.Z)
                    continue;
                var half = MathF.Sqrt((c.Z * c.Z) - (off * off));
                runs[count++] = new Vector2(c.X - half, c.X + half);
            }

            if (at >= box.Top && at < box.Bottom)
                runs[count++] = new Vector2(box.Left, box.Right);
            if (count == 0)
                continue;

            // Left to right, joining the ones that touch.
            for (var a = 1; a < count; a++)
            {
                for (var b = a; b > 0 && runs[b].X < runs[b - 1].X; b--)
                    (runs[b], runs[b - 1]) = (runs[b - 1], runs[b]);
            }

            var run = runs[0];
            for (var a = 1; a <= count; a++)
            {
                if (a < count && runs[a].X <= run.Y)
                {
                    run.Y = Math.Max(run.Y, runs[a].Y);
                    continue;
                }

                draw.AddRectFilled(new Vector2(run.X, y), new Vector2(run.Y, y + 1f), colour);
                if (a < count)
                    run = runs[a];
            }
        }
    }
}
