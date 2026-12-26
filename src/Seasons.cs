using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;

namespace MapSidebar;

public enum SeasonChoice
{
    Automatic,
    Spring,
    Summer,
    Autumn,
    Winter,
    Valentines,
    Easter,
    Halloween,
    Christmas,
    NewYear,
}

/// <summary>
/// Little background items for the season, with a garland on holidays. The date is the
/// computer's; seasons are the northern hemisphere's, and any one can be kept all year instead.
/// </summary>
public static class Seasons
{
    public static bool SeasonsOn { get; set; } = true;
    public static bool HolidaysOn { get; set; } = true;
    public static bool Decorated => SeasonsOn || HolidaysOn;

    // Switched on as its kind (season or holiday), and not taken out of the list.
    private static bool Allowed(SeasonChoice season) => !Off.Contains(season) && (Holiday(season) ? HolidaysOn : SeasonsOn);

    /// <summary>How fast the items move, in percent, and the range of their sizes.</summary>
    public static int Speed { get; set; } = 15;
    public static int MinSize { get; set; } = 10;
    public static int MaxSize { get; set; } = 20;

    public static bool Rotate { get; set; } = true;

    /// <summary>How solid the items are, in percent.</summary>
    public static int Opacity { get; set; } = 18;

    /// <summary>The fewest and most items drifting across each window at once.</summary>
    public static int MinAmount { get; set; } = 6;
    public static int MaxAmount { get; set; } = 14;

    /// <summary>Seasons and holidays the player has taken out.</summary>
    public static HashSet<SeasonChoice> Off { get; set; } = new();

    /// <summary>The player's own holidays, and the id of one being kept all year, if any.</summary>
    public static List<CustomHoliday> Own { get; set; } = new();
    public static string Kept { get; set; } = string.Empty;

    // One of your own comes before the built-in ones while its time lasts.
    private static CustomHoliday? OwnNow()
    {
        if (!HolidaysOn)
            return null;

        var kept = Own.Find(h => h.Id == Kept);
        if (kept != null || Choice != SeasonChoice.Automatic)
            return kept;

        var now = DateTime.Now;
        return Own.Find(h => h.Enabled && h.Covers(now));
    }

    private static string Symbol(FontAwesomeIcon icon) => $"fa:{(int)icon}";

    // Runs at the chosen speed, so changing it doesn't make the items jump.
    private static double clock, clockAt;

    private static float Clock()
    {
        var now = ImGui.GetTime();
        clock += (now - clockAt) * (Speed / 100.0);
        clockAt = now;
        return (float)clock;
    }
    public static SeasonChoice Choice { get; set; } = SeasonChoice.Automatic;

    public static string Name(SeasonChoice season) => season switch
    {
        SeasonChoice.Valentines => "Valentine's",
        SeasonChoice.NewYear => "New Year",
        _ => season.ToString(),
    };

    public static SeasonChoice Current => Choice != SeasonChoice.Automatic && Allowed(Choice) ? Choice : On(DateTime.Today);

    public static SeasonChoice On(DateTime day)
    {
        var date = (day.Month, day.Day);
        if (date is (12, 31) or (1, <= 2) && Allowed(SeasonChoice.NewYear))
            return SeasonChoice.NewYear;
        if (date is (12, <= 26) && Allowed(SeasonChoice.Christmas))
            return SeasonChoice.Christmas;
        if (date is (10, >= 24) && Allowed(SeasonChoice.Halloween))
            return SeasonChoice.Halloween;
        if (date is (2, >= 10 and <= 15) && Allowed(SeasonChoice.Valentines))
            return SeasonChoice.Valentines;

        // Good Friday to Easter Monday.
        var fromEaster = (day.Date - Easter(day.Year)).Days;
        if (fromEaster is >= -2 and <= 1 && Allowed(SeasonChoice.Easter))
            return SeasonChoice.Easter;

        var season = day.Month switch
        {
            3 or 4 or 5 => SeasonChoice.Spring,
            6 or 7 or 8 => SeasonChoice.Summer,
            9 or 10 or 11 => SeasonChoice.Autumn,
            _ => SeasonChoice.Winter,
        };
        return Allowed(season) ? season : SeasonChoice.Automatic;
    }

    // The usual calendar arithmetic for Easter Sunday.
    private static DateTime Easter(int year)
    {
        var golden = year % 19;
        var century = year / 100;
        var rest = year % 100;
        var moon = ((19 * golden) + century - (century / 4) - ((century - ((century + 8) / 25) + 1) / 3) + 15) % 30;
        var week = (32 + (2 * (century % 4)) + (2 * (rest / 4)) - moon - (rest % 4)) % 7;
        var shift = (golden + (11 * moon) + (22 * week)) / 451;
        var total = moon + week - (7 * shift) + 114;
        return new DateTime(year, total / 31, (total % 31) + 1);
    }

    private static (FontAwesomeIcon[] Shapes, Vector4[] Colours, bool Falls) Look(SeasonChoice season) => season switch
    {
        SeasonChoice.Spring => (new[] { FontAwesomeIcon.Seedling, FontAwesomeIcon.Leaf, FontAwesomeIcon.Feather },
            new[] { Rgb(140, 220, 150), Rgb(255, 180, 210) }, true),
        SeasonChoice.Summer => (new[] { FontAwesomeIcon.Sun, FontAwesomeIcon.IceCream, FontAwesomeIcon.Fish },
            new[] { Rgb(255, 210, 90), Rgb(255, 160, 190), Rgb(130, 200, 255) }, false),
        SeasonChoice.Autumn => (new[] { FontAwesomeIcon.Leaf },
            new[] { Rgb(230, 130, 60), Rgb(200, 90, 50), Rgb(225, 175, 70) }, true),
        SeasonChoice.Winter => (new[] { FontAwesomeIcon.Snowflake }, new[] { Rgb(210, 235, 255) }, true),
        SeasonChoice.Valentines => (new[] { FontAwesomeIcon.Heart }, new[] { Rgb(255, 120, 170), Rgb(235, 80, 110) }, false),
        SeasonChoice.Easter => (new[] { FontAwesomeIcon.Egg, FontAwesomeIcon.Seedling },
            new[] { Rgb(255, 200, 220), Rgb(190, 215, 255), Rgb(255, 235, 160) }, false),
        SeasonChoice.Halloween => (new[] { FontAwesomeIcon.Ghost, FontAwesomeIcon.Spider, FontAwesomeIcon.Cat, FontAwesomeIcon.Moon },
            new[] { Rgb(255, 150, 50), Rgb(190, 140, 255), Rgb(230, 230, 240) }, false),
        SeasonChoice.Christmas => (new[] { FontAwesomeIcon.Snowflake, FontAwesomeIcon.Snowflake, FontAwesomeIcon.Gift, FontAwesomeIcon.CandyCane, FontAwesomeIcon.Star, FontAwesomeIcon.Tree },
            new[] { Rgb(230, 240, 255), Rgb(235, 90, 90), Rgb(110, 210, 130) }, true),
        _ => (new[] { FontAwesomeIcon.Star, FontAwesomeIcon.GlassCheers },
            new[] { Rgb(255, 215, 100), Rgb(255, 130, 190), Rgb(130, 200, 255) }, true),
    };

    private static Vector4 Rgb(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f, 1f);

    private static bool Holiday(SeasonChoice season) => season >= SeasonChoice.Valentines;

    /// <summary>
    /// Faint shapes drifting behind the current window's contents, and a string of lights along its top on holidays.
    /// Call right after Begin, so everything else is drawn over them.
    /// </summary>
    public static void Decorate()
    {
        if (!Decorated)
            return;

        string[] shapes;
        Vector4[] colours;
        bool falls, garland;
        if (OwnNow() is { } own)
        {
            (falls, garland) = (own.Falls, own.Garland);
            shapes = own.Icons.Count > 0 ? own.Icons.ToArray() : new[] { Symbol(FontAwesomeIcon.Star) };
            colours = own.Colours.Count > 0 ? own.Colours.ToArray() : new[] { Vector4.One };
        }
        else
        {
            var season = Current;
            if (season == SeasonChoice.Automatic)
                return;

            var look = Look(season);
            (colours, falls, garland) = (look.Colours, look.Falls, Holiday(season));
            shapes = Array.ConvertAll(look.Shapes, Symbol);
        }

        var scale = ImGuiHelpers.GlobalScale;
        var from = ImGui.GetWindowPos();
        var size = ImGui.GetWindowSize();
        var list = ImGui.GetWindowDrawList();
        var time = Clock();
        var count = MaxAmount;
        // Each item makes trip after trip across the window, with a new place, shape, colour and pace each time.
        var window = ImGui.GetID("##seasonitems");
        for (var i = 0; i < count; i++)
        {
            var key = window + (i * 101);
            var seconds = 9f + (14f * Chance(key, 0, 1));
            var trip = (time / seconds) + Chance(key, 0, 2);
            var round = (int)MathF.Floor(trip);
            var along = trip - round;
            // Those above the fewest sit some trips out, so the number on show comes and goes.
            if (i >= MinAmount && Chance(key, round, 14) < 0.5f)
                continue;

            // Snow and leaves fall; hearts, ghosts and the like float up.
            var y = falls ? along : 1f - along;
            var x = Chance(key, round, 3) * size.X;
            var sway = MathF.Sin((time * (0.4f + Chance(key, round, 4))) + (6.3f * Chance(key, round, 5)))
                * (4f + (16f * Chance(key, round, 6))) * scale;
            var drift = (Chance(key, round, 7) - 0.5f) * 0.35f * size.X * along;
            // Fades in and out at the ends of its trip, so none pops into view.
            var fade = Math.Clamp(Math.Min(along, 1f - along) * 6f, 0f, 1f);
            var colour = colours[(int)(Chance(key, round, 8) * colours.Length)] with { W = Opacity / 100f * fade };
            var first = list.VtxBuffer.Size;
            var height = (MinSize + ((MaxSize - MinSize) * Chance(key, round, 9))) * scale;
            var at = from + new Vector2(x + sway + drift, y * size.Y);
            Icons.Draw(list, at, height / 2f, shapes[(int)(Chance(key, round, 10) * shapes.Length)], ImGui.GetColorU32(colour), 0, 0f);
            if (Rotate)
            {
                // Either way round, each at its own rate, from its own starting angle.
                var turn = (Chance(key, round, 11) < 0.5f ? -1f : 1f) * (0.8f + (2.2f * Chance(key, round, 12)));
                Turn(list, first, (time * turn) + (6.3f * Chance(key, round, 13)));
            }
        }

        if (garland)
            Garland(list, from, size.X, scale, time, shapes, colours);
    }

    // A sagging string along the top, with the holiday's shapes swinging from it and lights between them.
    private static void Garland(ImDrawListPtr list, Vector2 from, float width, float scale, float time,
        string[] shapes, Vector4[] colours)
    {
        var strength = Opacity / 18f;
        var swags = Math.Max(2, (int)(width / (46f * scale)));
        var span = width / swags;
        var wire = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.18f * strength));
        Vector2 At(float x) => from + new Vector2(x, (2f + (7f * MathF.Sin(MathF.PI * Part(x / span)))) * scale);

        var last = At(0f);
        for (var x = 4f * scale; x <= width; x += 4f * scale)
        {
            var next = At(x);
            list.AddLine(last, next, wire, 1f * scale);
            last = next;
        }

        var size = 11f * scale;
        for (var i = 0; i < swags; i++)
        {
            var colour = colours[i % colours.Length];
            var swing = MathF.Sin((time * 1.6f) + i) * 1.5f * scale;
            var hang = At((i + 0.5f) * span);
            Icons.Draw(list, hang + new Vector2(swing, size / 2f), size / 2f, shapes[i % shapes.Length],
                ImGui.GetColorU32(colour with { W = Math.Min(0.55f * strength, 1f) }), 0, 0f);
            var glow = 0.35f + (0.2f * MathF.Sin((time * 2f) + (i * 1.7f)));
            list.AddCircleFilled(At((i + 0.02f) * span) + new Vector2(0f, 2f * scale), 2.4f * scale,
                ImGui.GetColorU32(colours[(i + 1) % colours.Length] with { W = Math.Min(glow * strength, 1f) }));
        }
    }

    // Text can't be drawn at an angle, so the corners just added are turned about their middle afterwards.
    private static void Turn(ImDrawListPtr list, int first, float angle)
    {
        var vertices = list.VtxBuffer;
        var last = vertices.Size;
        if (last <= first)
            return;

        var low = new Vector2(float.MaxValue);
        var high = new Vector2(float.MinValue);
        for (var i = first; i < last; i++)
        {
            low = Vector2.Min(low, vertices[i].Pos);
            high = Vector2.Max(high, vertices[i].Pos);
        }

        var middle = (low + high) / 2f;
        var (sin, cos) = MathF.SinCos(angle);
        for (var i = first; i < last; i++)
        {
            var from = vertices[i].Pos - middle;
            vertices.Ref(i).Pos = middle + new Vector2((from.X * cos) - (from.Y * sin), (from.X * sin) + (from.Y * cos));
        }
    }

    // Different every time the plugin loads.
    private static readonly int Seed = Environment.TickCount;

    // A number from 0 up to 1 that stays the same for one item's trip.
    private static float Chance(long item, int trip, int what)
    {
        var mixed = unchecked((uint)((item * 73856093) ^ (trip * 19349663L) ^ (what * 83492791L) ^ Seed));
        mixed = unchecked((mixed ^ (mixed >> 16)) * 0x45d9f3b);
        mixed = unchecked((mixed ^ (mixed >> 16)) * 0x45d9f3b);
        return ((mixed ^ (mixed >> 16)) % 10000) / 10000f;
    }

    private static float Part(float value) => value - MathF.Floor(value);
}
