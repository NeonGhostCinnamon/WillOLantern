using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace MapSidebar;

// The looks the sky card can have: what's drawn behind the words, and where the sun or moon sits.
internal static class SkyTemplates
{
    public const string Names = "Sun path\0Sunrise hills\0Corner sunburst\0Clock ring\0Sea horizon\0Big time\0Slim bar\0Your own\0";

    public const string ArtNames = "None\0Hills\0Sun beams\0Water\0Side stripe\0";
    public const string SunNames = "Plain\0With rays\0Clock ring\0Travelling a path\0";
    public const int NoArt = 0, ArtHills = 1, ArtBeams = 2, ArtWater = 3, ArtStripe = 4;
    public const int SunPlain = 0, SunRays = 1, SunRing = 2, SunPath = 3;

    public const int Path = 0, Hills = 1, Burst = 2, Ring = 3, Sea = 4, BigTime = 5, Slim = 6, Own = 7, Count = 8;

    /// <summary>Everything a template needs to draw itself.</summary>
    internal sealed class Sky
    {
        public ImDrawListPtr Draw;
        public Vector2 Min, Max;
        public float Scale, Alpha, Line, Pad, Round, Time, Gone;
        public bool Day;
        /// <summary>What "Your own" is built from.</summary>
        public int Art, SunStyle;
        public uint Back;

        public Vector2 Size => Max - Min;

        public uint Colour(float r, float g, float b, float a = 1f) => ImGui.GetColorU32(new Vector4(r, g, b, a * Alpha));

        // The lowest point inside the rounded corners at this distance across.
        public float Floor(float x)
        {
            var near = Math.Min(x - Min.X, Max.X - x);
            if (near >= Round || Round <= 0f)
                return Max.Y;
            var into = Round - Math.Max(near, 0f);
            return Max.Y - (Round - MathF.Sqrt(Math.Max((Round * Round) - (into * into), 0f)));
        }
    }

    /// <summary>The card's height in lines of text.</summary>
    public static float Lines(int template, bool sun) => template switch
    {
        Path => sun ? 5f : 3f,
        Sea => 5f,
        BigTime => 4.6f,
        Slim => 2f,
        _ => 4f,
    };

    /// <summary>Where the sun or moon is by default, and how big. Hills, Ring and the rest stand still.</summary>
    public static (Vector2 Centre, float Radius) Sun(int template, Sky sky)
    {
        var (min, max, size, line, pad) = (sky.Min, sky.Max, sky.Size, sky.Line, sky.Pad);
        var small = Math.Max(line * 0.62f, 9f * sky.Scale);
        return template switch
        {
            Hills => (new Vector2(min.X + (size.X * 0.17f), max.Y - (line * 1.55f)), line * 0.95f),
            Burst => (min + new Vector2(line * 1.5f), line * 1.15f),
            Ring => (new Vector2(min.X + pad + (line * 1.55f), min.Y + (size.Y / 2f)), line * 1.45f),
            Sea => (new Vector2(min.X + (size.X * 0.74f), max.Y - (line * 1.9f)), line * 1.05f),
            BigTime => (new Vector2(min.X + (size.X * 0.68f), min.Y + pad + (line * 0.9f)), small),
            Slim => (new Vector2(min.X + pad + line, min.Y + (size.Y / 2f)), line * 0.62f),
            Own when sky.SunStyle == SunPath => (Along(sky, small, Math.Clamp(sky.Gone, 0.05f, 0.95f)), small),
            Own => (new Vector2(min.X + pad + (line * 1.55f), min.Y + (size.Y / 2f)), line * 1.3f),
            _ => (Along(sky, small, Math.Clamp(sky.Gone, 0.05f, 0.95f)), small),
        };
    }

    private static Vector2 Along(Sky sky, float radius, float t)
    {
        var horizon = sky.Max.Y - sky.Pad - sky.Line - (3f * sky.Scale);
        var rise = horizon - (sky.Min.Y + sky.Pad + radius);
        var from = sky.Min.X + sky.Pad + (6f * sky.Scale);
        var to = sky.Max.X - sky.Pad - (6f * sky.Scale);
        return new Vector2(from + ((to - from) * t), horizon - (4f * t * (1f - t) * rise));
    }

    /// <summary>Draws the template; <paramref name="moved"/> is how far the sun has been dragged from its usual place.</summary>
    public static void Draw(int template, Sky sky, Vector2 moved, bool sun)
    {
        var draw = sky.Draw;
        var (min, max, size, line, scale, day, time) = (sky.Min, sky.Max, sky.Size, sky.Line, sky.Scale, sky.Day, sky.Time);
        var (centre, radius) = Sun(template, sky);
        centre += moved;

        // Behind everything else, so the hills, water and moon pass in front of them.
        if (!day)
            Stars(sky);

        if (template == Own)
        {
            DrawOwn(sky, centre, radius, moved, sun);
            return;
        }

        // Sea and big-time keep their water and stripe when the sun is switched off.
        if (template == BigTime)
        {
            draw.PushClipRect(min, new Vector2(min.X + (7f * scale), max.Y), true);
            draw.AddRectFilled(min, max, sky.Colour(1f, 0.62f, 0.18f), sky.Round);
            draw.PopClipRect();
        }

        switch (template)
        {
            case Path when sun:
            {
                Track(sky, radius, moved);
                Clock(sky, centre, radius);
                break;
            }

            case Ring when sun:
                Clock(sky, centre, radius);
                break;

            case Hills:
            {
                if (sun)
                    Orb(sky, centre, radius, rays: true);
                var far = day ? sky.Colour(0.91f, 0.63f, 0.66f) : sky.Colour(0.30f, 0.26f, 0.50f);
                var near = day ? sky.Colour(0.73f, 0.44f, 0.55f) : sky.Colour(0.22f, 0.19f, 0.38f);
                Hill(sky, max.Y - (line * 1.05f), line * 0.35f, 1.6f, 0.4f, far);
                Hill(sky, max.Y - (line * 0.5f), line * 0.28f, 1.1f, 2.6f, near);
                break;
            }

            case Burst when sun:
                Beams(sky, centre);
                Orb(sky, centre, radius, rays: false);
                break;

            case Sea:
                if (sun)
                    Orb(sky, centre, radius, rays: false);
                Water(sky, centre.X, radius, sun);
                break;

            case BigTime or Slim when sun:
                Orb(sky, centre, radius, rays: template == BigTime);
                break;
        }
    }

    private static void Track(Sky sky, float radius, Vector2 moved)
    {
        var scale = sky.Scale;
        var path = sky.Day ? sky.Colour(0.88f, 0.69f, 0.44f) : sky.Colour(0.55f, 0.51f, 0.78f);
        var from = Along(sky, radius, 0f) + moved;
        var to = Along(sky, radius, 1f) + moved;
        var dots = (int)Math.Max(12f, (to.X - from.X) / (9f * scale));
        for (var i = 0; i <= dots; i++)
            sky.Draw.AddCircleFilled(Along(sky, radius, i / (float)dots) + moved, 1.2f * scale, path, 8);
        sky.Draw.AddLine(from - new Vector2(6f * scale, 0), to + new Vector2(6f * scale, 0), path, 2f * scale);
    }

    private static void Beams(Sky sky, Vector2 centre)
    {
        var beam = sky.Day ? sky.Colour(1f, 0.72f, 0.28f, 0.22f) : sky.Colour(0.72f, 0.68f, 1f, 0.10f);
        var reach = sky.Size.Length();
        var inset = new Vector2(sky.Round * 0.3f);
        sky.Draw.PushClipRect(sky.Min + inset, sky.Max - inset, true);
        for (var i = 0; i < 12; i++)
        {
            var angle = (i * MathF.PI / 6f) + (sky.Time * 0.06f);
            sky.Draw.AddTriangleFilled(centre,
                centre + (new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * reach),
                centre + (new Vector2(MathF.Cos(angle + 0.2f), MathF.Sin(angle + 0.2f)) * reach), beam);
        }

        sky.Draw.PopClipRect();
    }

    // Water along the bottom, with the light glinting on it under the sun.
    private static void Water(Sky sky, float sunX, float radius, bool sun)
    {
        var (line, scale) = (sky.Line, sky.Scale);
        var top = sky.Max.Y - (line * 1.9f);
        sky.Draw.AddRectFilled(new Vector2(sky.Min.X, top), sky.Max, sky.Day ? sky.Colour(0.25f, 0.56f, 0.71f, 0.9f) : sky.Colour(0.09f, 0.12f, 0.27f, 0.95f),
            sky.Round, ImDrawFlags.RoundCornersBottom);
        if (!sun)
            return;

        var glint = sky.Day ? sky.Colour(1f, 0.91f, 0.64f) : sky.Colour(0.85f, 0.85f, 1f, 0.8f);
        for (var i = 0; i < 3; i++)
        {
            var half = radius * (0.95f - (i * 0.27f)) * (1f + (MathF.Sin((sky.Time * 1.6f) + i) * 0.12f));
            var at = new Vector2(sunX, top + (line * (0.35f + (i * 0.42f))));
            sky.Draw.AddLine(at - new Vector2(half, 0), at + new Vector2(half, 0), glint, 2.4f * scale);
        }
    }

    private static void BothHills(Sky sky)
    {
        Hill(sky, sky.Max.Y - (sky.Line * 1.05f), sky.Line * 0.35f, 1.6f, 0.4f, sky.Day ? sky.Colour(0.91f, 0.63f, 0.66f) : sky.Colour(0.30f, 0.26f, 0.50f));
        Hill(sky, sky.Max.Y - (sky.Line * 0.5f), sky.Line * 0.28f, 1.1f, 2.6f, sky.Day ? sky.Colour(0.73f, 0.44f, 0.55f) : sky.Colour(0.22f, 0.19f, 0.38f));
    }

    private static void Stripe(Sky sky)
    {
        sky.Draw.PushClipRect(sky.Min, new Vector2(sky.Min.X + (7f * sky.Scale), sky.Max.Y), true);
        sky.Draw.AddRectFilled(sky.Min, sky.Max, sky.Colour(1f, 0.62f, 0.18f), sky.Round);
        sky.Draw.PopClipRect();
    }

    // Your own: the background you picked, with the sun drawn the way you picked.
    private static void DrawOwn(Sky sky, Vector2 centre, float radius, Vector2 moved, bool sun)
    {
        if (sky.Art == ArtStripe)
            Stripe(sky);
        if (sky.Art == ArtBeams && sun)
            Beams(sky, centre);
        if (sun)
        {
            if (sky.SunStyle == SunPath)
                Track(sky, radius, moved);
            if (sky.SunStyle is SunRing or SunPath)
                Clock(sky, centre, radius);
            else
                Orb(sky, centre, radius, sky.SunStyle == SunRays);
        }

        // In front of the sun, so it sets behind them.
        if (sky.Art == ArtHills)
            BothHills(sky);
        if (sky.Art == ArtWater)
            Water(sky, centre.X, radius, sun);
    }

    private static void Hill(Sky sky, float top, float high, float waves, float shift, uint colour)
    {
        const int Steps = 48;
        for (var i = 0; i < Steps; i++)
        {
            Vector2 Crest(int step)
            {
                var x = sky.Min.X + (sky.Size.X * step / Steps);
                var y = top + (MathF.Sin((step * waves * MathF.Tau / Steps) + shift) * high);
                return new Vector2(x, Math.Min(y, sky.Floor(x)));
            }

            var a = Crest(i);
            var b = Crest(i + 1);
            sky.Draw.AddQuadFilled(a, b, new Vector2(b.X, sky.Floor(b.X)), new Vector2(a.X, sky.Floor(a.X)), colour);
        }
    }

    // A field of small stars, all turning slowly the same way as the real sky does, each twinkling on its own.
    public static void Stars(Sky sky)
    {
        // The same numbers every time for the same star, so none of them jumps about.
        static float Pick(int star, float salt)
        {
            var value = MathF.Sin((star * 12.9898f) + (salt * 78.233f)) * 43758.5453f;
            return value - MathF.Floor(value);
        }

        const int Count = 34;
        var size = sky.Size;
        for (var i = 0; i < Count; i++)
        {
            // Across and out again in about five minutes, rising and falling along an arc.
            var across = (Pick(i, 1f) + (sky.Time / 300f)) % 1f;
            var arc = MathF.Sin(across * MathF.PI) * 0.16f;
            var at = sky.Min + new Vector2(across * size.X, (0.05f + (Pick(i, 2f) * 0.85f) - arc + 0.08f) * size.Y);
            if (at.Y < sky.Min.Y + (2f * sky.Scale) || at.Y > sky.Max.Y - (2f * sky.Scale))
                continue;

            var twinkle = 0.55f + (0.45f * MathF.Sin((sky.Time * (0.8f + (Pick(i, 3f) * 2f))) + (Pick(i, 4f) * 6.28f)));
            var fade = Math.Clamp(MathF.Min(across, 1f - across) * 8f, 0f, 1f);
            var star = sky.Colour(1f, 0.96f, 0.84f, fade * (0.3f + (0.7f * twinkle)));
            var big = Pick(i, 5f);
            sky.Draw.AddCircleFilled(at, (0.6f + (big * 0.9f)) * sky.Scale, star, 8);

            // The few brightest ones glint.
            if (big < 0.85f)
                continue;

            var reach = (2f + (2.2f * twinkle)) * sky.Scale;
            sky.Draw.AddLine(at - new Vector2(reach, 0), at + new Vector2(reach, 0), star, sky.Scale);
            sky.Draw.AddLine(at - new Vector2(0, reach), at + new Vector2(0, reach), star, sky.Scale);
        }
    }

    // The sun, with turning rays if asked; a crescent at night.
    private static void Orb(Sky sky, Vector2 centre, float radius, bool rays)
    {
        var draw = sky.Draw;
        var breath = 1f + (MathF.Sin(sky.Time * 1.4f) * 0.07f);
        draw.AddCircleFilled(centre, radius * 1.45f * breath, sky.Day ? sky.Colour(1f, 0.76f, 0.30f, 0.26f) : sky.Colour(0.75f, 0.72f, 1f, 0.16f), 40);
        if (!sky.Day)
        {
            draw.AddCircleFilled(centre, radius, sky.Colour(1f, 0.93f, 0.66f), 40);
            draw.AddCircleFilled(centre + new Vector2(radius * 0.45f, -radius * 0.32f), radius * 0.82f, sky.Back, 40);
            return;
        }

        if (rays)
        {
            for (var i = 0; i < 12; i++)
            {
                var angle = (sky.Time * 0.2f) + (i * MathF.PI / 6f);
                var way = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                draw.AddLine(centre + (way * radius * 1.35f), centre + (way * radius * 1.75f), sky.Colour(1f, 0.66f, 0.18f), 2.2f * sky.Scale);
            }
        }

        draw.AddCircleFilled(centre, radius, sky.Colour(1f, 0.70f, 0.20f), 40);
        draw.AddCircleFilled(centre - new Vector2(radius * 0.14f), radius * 0.66f, sky.Colour(1f, 0.84f, 0.38f), 32);
    }

    // The sun or moon in a ring that fills as its half of the day passes.
    private static void Clock(Sky sky, Vector2 centre, float radius)
    {
        var draw = sky.Draw;
        var day = sky.Day;
        var thick = Math.Max(radius * 0.22f, 3f * sky.Scale);
        var breath = 1f + (MathF.Sin(sky.Time * 1.4f) * 0.07f);
        draw.AddCircleFilled(centre, radius * 1.5f * breath, day ? sky.Colour(1f, 0.76f, 0.30f, 0.22f) : sky.Colour(0.75f, 0.72f, 1f, 0.16f), 40);
        draw.AddCircleFilled(centre, radius, sky.Back, 40);
        draw.AddCircle(centre, radius, day ? sky.Colour(0.95f, 0.82f, 0.61f) : sky.Colour(0.38f, 0.35f, 0.58f), 48, thick);
        var start = -MathF.PI / 2f;
        draw.PathArcTo(centre, radius, start, start + (MathF.Tau * Math.Clamp(sky.Gone, 0.01f, 1f)), 48);
        draw.PathStroke(day ? sky.Colour(1f, 0.62f, 0.18f) : sky.Colour(1f, 0.93f, 0.66f), ImDrawFlags.None, thick);
        draw.AddCircleFilled(centre, radius * 0.58f, day ? sky.Colour(1f, 0.76f, 0.30f) : sky.Colour(1f, 0.93f, 0.66f), 32);
        if (!day)
            draw.AddCircleFilled(centre + new Vector2(radius * 0.28f, -radius * 0.2f), radius * 0.48f, sky.Back, 32);
    }
}
