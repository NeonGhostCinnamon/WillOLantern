using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;

namespace MapSidebar;

/// <summary>
/// The pixel you. Each class's clothes and weapon are drawn ahead of time (SelfSprites.txt); the head, face, hair,
/// your race's ears and tail, and what it's doing are put on here. Plain cells out, so it can be looked at without
/// the game.
/// </summary>
public static partial class SelfSprite
{
    /// <summary>The room it's laid out in, and where the doll's own counting starts within it.</summary>
    public const int Wide = 96;
    public const int High = 76;
    /// <summary>Middle of the doll, across.</summary>
    public const int Middle = Left0 + 12;
    private const int Left0 = 36;
    private const int Top0 = High - 4 - 33;

    public enum View { Front, Angle, Side, Back }

    public record struct Figure
    {
        public int Race;
        public bool Female;
        /// <summary>0 bob (a man: short), 1 short, 2 long, 3 ponytail, 4 twin tails, 5 bob.</summary>
        public int Hair;
        public uint Job;
        public View View;
        /// <summary>Facing the other way.</summary>
        public bool Left;
        public bool Sit;
        /// <summary>Eyes shut: a blink or a sleep.</summary>
        public bool Shut;
        /// <summary>Eyes closed and content, or squeezed up happy.</summary>
        public bool Content;
        public bool Happy;
        public int Glance;
        /// <summary>0 standing, 1 and 2 the two halves of a step.</summary>
        public int Step;
        /// <summary>Off the ground, legs tucked up behind.</summary>
        public bool Fly;
        /// <summary>Weapon out.</summary>
        public bool Armed;
        public bool Raining;
        /// <summary>Fishing: the line is out in the water, so the rod is drawn without its own line and lure.</summary>
        public bool Cast;
        /// <summary>The game is set to hide headgear.</summary>
        public bool NoHat;
        /// <summary>0 none, 1 or 2 as the z drifts up.</summary>
        public int Sleeping;
    }

    /// <summary>Your own colouring, and what you're wearing: head, body, hands, legs and feet, null where unknown.</summary>
    public record struct Palette(Vector3 Hair, Vector3 Skin, Vector3 Eyes)
    {
        public Vector3? Hat;
        public Vector3? Body;
        public Vector3? Hands;
        public Vector3? Legs;
        public Vector3? Feet;
        public Vector3? Trim;
    }

    public static readonly Vector3 Plum = new(0.27f, 0.125f, 0.26f);
    private static readonly Vector3 Glint = Vector3.One;

    // One drawn outfit: colours by place, a letter for the parts that take your own colouring, and which lie over the head.
    private sealed record Drawing(List<(int X, int Y, Vector3 Colour, char Role, bool Over)> Cells, HashSet<(int X, int Y)> Weapon, Dictionary<(int X, int Y), Vector3> Whole);

    private static readonly Dictionary<(uint Job, char Sex, bool Drawn), Drawing> Drawings = Read();

    private static Dictionary<(uint, char, bool), Drawing> Read()
    {
        var all = new Dictionary<(uint, char, bool), Drawing>();
        using var stream = typeof(SelfSprite).Assembly.GetManifestResourceStream("SelfSprites.txt");
        if (stream == null)
            return all;

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (!line.StartsWith('@'))
                continue;

            var head = line.Split(' ');
            var (job, sex, drawn) = (uint.Parse(head[1], CultureInfo.InvariantCulture), head[2][0], head[3] == "drawn");
            var (left, top, rows) = (int.Parse(head[4], CultureInfo.InvariantCulture), int.Parse(head[5], CultureInfo.InvariantCulture),
                int.Parse(head[6], CultureInfo.InvariantCulture));
            var colours = new Dictionary<char, Vector3>();
            foreach (var entry in (reader.ReadLine() ?? "p").Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..])
            {
                var value = int.Parse(entry.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                colours[entry[0]] = new Vector3((value >> 16) & 0xFF, (value >> 8) & 0xFF, value & 0xFF) / 255f;
            }

            var art = new string[rows];
            for (var i = 0; i < rows; i++)
                art[i] = reader.ReadLine() ?? string.Empty;
            var cells = new List<(int, int, Vector3, char, bool)>();
            var weapon = new HashSet<(int, int)>();
            for (var i = 0; i < rows; i++)
            {
                var over = reader.ReadLine() ?? string.Empty;
                for (var x = 0; x < over.Length; x++)
                    if (over[x] == '2')
                        weapon.Add((left + x, top + i));

                for (var x = 0; x < art[i].Length; x++)
                {
                    var c = art[i][x];
                    if (c != '.')
                        cells.Add((left + x, top + i, colours.GetValueOrDefault(c), c is '!' or '"' or '#' or '$' ? c : '\0',
                            x < over.Length && over[x] == '1'));
                }
            }

            // A real mask or pair of glasses is many squares over the face; a handful are stray dark dots by the
            // eyes, which side on would float past the nose.
            static bool Face((int X, int Y, Vector3 Colour, char Role, bool Over) c) => c.Over && c.Y is >= 9 and <= 15 && c.X is >= 3 and <= 20;
            if (cells.FindAll(Face).Count <= 6)
                cells.RemoveAll(Face);

            var whole = new Dictionary<(int, int), Vector3>();
            all[(job, sex, drawn)] = new Drawing(cells, weapon, whole);
            // Then, for some, the weapon entire, the parts behind the doll included.
            if (reader.Peek() != 'w')
                continue;
            var size = (reader.ReadLine() ?? string.Empty).Split(' ');
            var (wx, wy, high) = (int.Parse(size[1], CultureInfo.InvariantCulture), int.Parse(size[2], CultureInfo.InvariantCulture),
                int.Parse(size[3], CultureInfo.InvariantCulture));
            for (var y = 0; y < high; y++)
            {
                var row = reader.ReadLine() ?? string.Empty;
                for (var x = 0; x < row.Length; x++)
                    if (row[x] != '.')
                        whole[(wx + x, wy + y)] = colours.GetValueOrDefault(row[x]);
            }

        }

        return all;
    }

    private static readonly Dictionary<Drawing, Drawing> Bare = new(ReferenceEqualityComparer.Instance);

    // What's in the hands: a fisher's rod loses its hanging line and lure while the line is cast.
    private static Drawing? InHand(Figure f)
    {
        var drawing = Find(f.Job, f.Female, f.Armed);
        if (!f.Cast || f.Job != 18 || drawing == null)
            return drawing;
        if (Bare.TryGetValue(drawing, out var kept))
            return kept;

        // Row by row from under the tip to the lure: the rod is the first run of cells, and the rest hangs off it.
        var off = new HashSet<(int X, int Y)>();
        foreach (var row in drawing.Whole.Keys.Where(c => c.Y is >= -1 and <= 16).GroupBy(c => c.Y))
        {
            var across = row.OrderBy(c => c.X).ToList();
            var rod = 1;
            while (rod < across.Count && across[rod].X == across[rod - 1].X + 1)
                rod++;
            // At the lure the two touch, so the rod is known by its width there.
            if (row.Key is 14 or 15)
                rod = Math.Min(rod, 4);
            off.UnionWith(across.Skip(rod));
        }

        return Bare[drawing] = new Drawing(
            drawing.Cells.Where(c => !(off.Contains((c.X, c.Y)) && drawing.Weapon.Contains((c.X, c.Y)))).ToList(),
            drawing.Weapon.Where(c => !off.Contains(c)).ToHashSet(),
            drawing.Whole.Where(c => !off.Contains(c.Key)).ToDictionary(c => c.Key, c => c.Value));
    }

    private static Drawing? Find(uint job, bool female, bool drawn)
    {
        var sex = female ? 'f' : 'm';
        if (Drawings.TryGetValue((job, 'a', drawn), out var shared) || Drawings.TryGetValue((job, sex, drawn), out shared))
            return shared;

        // A class that hasn't been drawn yet wears the work clothes, empty handed.
        return Drawings.GetValueOrDefault((16u, 'a', false));
    }

    // Half a head, mirrored: hair, its shade, skin, its shade, and the outline.
    private static readonly string[] WomanHead =
    {
        "........HHHH", "......HHHHHH", ".....HHHHHHH", "....HHHHHHHH", "...HHHHHHHHH", "...HHHHHHHHH", "..HHHHHHHHHH", "..HHHHHHHHHH",
        "..HHHHHHhHHH", "..HHHhSShSSh", "..HHhXSSSSSS", "..HHhXSSSSSS", "..HHhXSSSSSS", "..HHhXSSSSSS", "..HHhXSSSSSS",
    };

    private static readonly string[] ManHead =
    {
        "........HHHH", "......HHHHHH", ".....HHHHHHH", "....HHHHHHHH", "...HHHHHHHHH", "...HHHHHHHHH", "..HHHHHHHHHH", "..HHHHHHHHHH",
        "..HHHHHHhHHH", "..HHHhSShSSh", "..HHhXSSSSSS", "...hXSSSSSSS", "...XSSSSSSSS", "....XSSSSSSS", ".....XSSSSSS",
    };

    // Heights and breadths by race (Hyur first), a woman's then a man's.
    private static readonly (int Woman, int Man)[] Taller = { (0, 1), (3, 4), (-5, -5), (0, 1), (3, 4), (-1, 3), (2, 3), (3, 4) };
    private static readonly (int Woman, int Man)[] Broader = { (0, 1), (0, 0), (0, 0), (0, 1), (1, 2), (0, 1), (1, 2), (0, 0) };

    /// <summary>Every coloured cell, outline and weapon and all, counted from the top left of the room.</summary>
    public static Dictionary<(int X, int Y), Vector3> Render(Figure f, Palette p)
    {
        // The same pose, outfit and colours give the same picture, so it is drawn once and kept.
        if (Drawn.TryGetValue((f, p), out var kept))
            return kept;

        if (Drawn.Count >= Kept)
            Drawn.Clear();
        return Drawn[(f, p)] = Ink(Draw(f, p));
    }

    /// <summary>Lets the kept pictures go.</summary>
    public static void Forget()
    {
        Drawn.Clear();
        Drawn.TrimExcess();
    }

    private const int Kept = 64;
    private static readonly Dictionary<(Figure, Palette), Dictionary<(int X, int Y), Vector3>> Drawn = new();

    // The outlines, drawn in plum, are inked near black so they hold against the game behind.
    private static readonly Vector3 Black = new(0.07f, 0.035f, 0.07f);
    private static readonly Vector3 Steel = new(0.45f, 0.45f, 0.58f);

    private static bool Outline(Vector3 c) => Math.Max(c.X, Math.Max(c.Y, c.Z)) < 0.3f && c.X - c.Y > 0.08f && c.Z - c.Y > 0.08f;

    // Outlines turn black, and any edge left without one (a pale or recoloured square on the outside) gets one.
    private static Dictionary<(int X, int Y), Vector3> Ink(Dictionary<(int X, int Y), Vector3> drawn)
    {
        var inked = new Dictionary<(int X, int Y), Vector3>(drawn.Count);
        foreach (var (at, colour) in drawn)
            inked[at] = Outline(colour) ? Black : colour;
        // A one-square blade between two black lines reads as a black bar: its outer sides are steel instead.
        foreach (var ((x, y), colour) in drawn)
        {
            if (Math.Max(colour.X, Math.Max(colour.Y, colour.Z)) < 0.75f || colour.Z < colour.X - 0.02f)
                continue;
            if (!drawn.TryGetValue((x - 1, y), out var left) || !drawn.TryGetValue((x + 1, y), out var right) || !Outline(left) || !Outline(right))
                continue;
            foreach (var side in new[] { -1, 1 })
                if (!drawn.ContainsKey((x + (side * 2), y)))
                    inked[(x + side, y)] = Steel;
        }

        foreach (var ((x, y), colour) in drawn)
        {
            if (Outline(colour) || Math.Max(colour.X, Math.Max(colour.Y, colour.Z)) < 0.2f)
                continue;
            foreach (var (nx, ny) in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
                // Never below the feet.
                if (nx >= 0 && nx < Wide && ny >= 0 && ny < High - 2)
                    inked.TryAdd((nx, ny), Black);
        }

        return inked;
    }

    private static Dictionary<(int X, int Y), Vector3> Draw(Figure f, Palette p)
    {
        p.Skin = Readable(p.Skin);
        if (f.View == View.Side)
            return Profile(f, p);
        var race = Math.Clamp(f.Race, 1, 8);
        var back = f.View == View.Back;
        var turn = f.View == View.Angle ? 2 : f.View == View.Side ? 3 : 0;
        var head = f.Hair == 1 || (f.Hair == 0 && !f.Female) ? ManHead : WomanHead;

        var skinShade = Vector3.Lerp(p.Skin, new Vector3(0.9f, 0.45f, 0.5f), 0.22f);
        var hairShade = Vector3.Lerp(p.Hair * 0.82f, Plum, 0.08f);
        var cells = new Dictionary<(int X, int Y), Vector3>();
        void Dot(int x, int y, Vector3 colour) => cells[(x, y)] = colour;
        void Both(int x, int y, Vector3 colour)
        {
            Dot(x, y, colour);
            Dot(23 - x, y, colour);
        }

        // A patch written for the left side, and its mirror.
        void Pair(int x, int y, string[] art, Func<char, Vector3> ink, bool edged = true)
        {
            var patch = new Dictionary<(int X, int Y), Vector3>();
            for (var row = 0; row < art.Length; row++)
            {
                for (var col = 0; col < art[row].Length; col++)
                {
                    if (art[row][col] == '.')
                        continue;
                    patch[(x + col, y + row)] = ink(art[row][col]);
                    patch[(23 - x - col, y + row)] = ink(art[row][col]);
                }
            }

            if (edged)
                Edge(patch);
            foreach (var (at, colour) in patch)
                cells[at] = colour;
        }

        // Tails start behind the hips, so they never float.
        // Au Ra have their own: long, scaled like their horns, lying low and tapering to a point at the hip.
        if (race == 6)
        {
            var scale = new Vector3(0.84f, 0.84f, 0.87f);
            var tail = new Dictionary<(int X, int Y), Vector3>();
            string[] art =
            {
                "........L.", ".......LW.", ".......WD.", "......LWW.", "......WDW.",
                "WW...LWWW.", "WDWLWWDW..", ".WWDWWWW..", "..WWWWW...",
            };
            for (var row = 0; row < art.Length; row++)
                for (var col = 0; col < art[row].Length; col++)
                    if (art[row][col] != '.')
                        tail[(f.View == View.Angle ? 4 - col : 19 + col, 24 + row)] = art[row][col] switch
                        {
                            'D' => new Vector3(0.62f, 0.63f, 0.72f),
                            'L' => new Vector3(0.97f, 0.96f, 0.94f),
                            _ => scale,
                        };
            for (var x = 14; x < 19; x++)
                for (var y = 28; y < 31; y++)
                    tail[(f.View == View.Angle ? 23 - x : x, y)] = scale;
            Edge(tail);
            foreach (var (at, colour) in tail)
                cells[at] = colour;
        }

        if (race is 4 or 7)
        {
            var fur = race == 4 ? p.Hair : p.Hair * 0.92f;
            var tail = new Dictionary<(int X, int Y), Vector3>();
            // A short puff low at the hip: anything raised to the hands reads as another arm.
            string[] art = { "..WWW.....", "WWWWWW....", "WWWWWWT...", "WWWWWTT...", ".WWWTT...." };
            for (var row = 0; row < art.Length; row++)
                for (var col = 0; col < art[row].Length; col++)
                    if (art[row][col] != '.')
                        tail[(f.View == View.Angle ? 4 - col : 19 + col, 23 + row)] = art[row][col] == 'T' ? fur * 0.62f : fur;
            for (var x = 14; x < 20; x++)
                for (var y = 25; y < 27; y++)
                    tail[(f.View == View.Angle ? 23 - x : x, y)] = fur;
            Edge(tail);
            foreach (var (at, colour) in tail)
                cells[at] = colour;
        }

        var drawing = InHand(f);
        // The design's own main colours, taken with the weapon away, are what your gear's colours replace.
        var dyes = Dyes(Find(f.Job, f.Female, false), p);
        Vector3 Own((int X, int Y, Vector3 Colour, char Role, bool Over) c) => c.Role switch
        {
            '!' => p.Skin,
            '"' => skinShade,
            '#' => p.Hair,
            '$' => hairShade,
            _ => Dyed(dyes, c.X, c.Y, c.Colour),
        };
        if (drawing != null)
        {
            foreach (var c in drawing.Cells)
            {
                if (c.Over)
                    continue;
                // Short hair has no locks down over the shoulders: the clothes beside them show instead.
                if (head != ManHead || c.Role is not ('#' or '$') || c.Y < 15)
                    Dot(c.X, c.Y, Own(c));
                else if (Beside(drawing, c.X, c.Y, Own) is { } cloth)
                    Dot(c.X, c.Y, cloth);
            }

            // And the line that went round them goes too.
            if (head == ManHead)
            {
                var loose = new List<(int X, int Y)>();
                foreach (var ((x, y), colour) in cells)
                    if (y is >= 13 and <= 22 && x is >= 0 and < 24 && colour == Plum && !Filled(x - 1, y) && !Filled(x + 1, y)
                        && !Filled(x, y - 1) && !Filled(x, y + 1))
                        loose.Add((x, y));
                foreach (var at in loose)
                    cells.Remove(at);
                bool Filled(int x, int y) => cells.TryGetValue((x, y), out var beside) && beside != Plum;
            }
        }

        // Long hair and a ponytail hang behind the head.
        if (f.Hair == 2)
        {
            var locks = new[] { "HHh", "HHh", "HHh", "HHh", "HHh", "HHh", "HHh", ".Hh" };
            Pair(3, 13, locks, c => c == 'h' ? hairShade : p.Hair);
        }
        else if (f.Hair is 3 or 4)
        {
            var tail = new Dictionary<(int X, int Y), Vector3>();
            string[] art = { "HH..", "HHH.", ".HHH", ".HHH", ".HHh", ".HHh", ".HHh", "..Hh", "..Hh", ".Hh.", ".h.." };
            for (var row = 0; row < art.Length; row++)
                for (var col = 0; col < art[row].Length; col++)
                    if (art[row][col] != '.')
                    {
                        var ink = art[row][col] == 'h' ? hairShade : p.Hair;
                        tail[(20 + col, 5 + row)] = ink;
                        // Twin tails have its mirror too.
                        if (f.Hair == 4)
                            tail[(3 - col, 5 + row)] = ink;
                    }
            Edge(tail);
            foreach (var (at, colour) in tail)
                cells[at] = colour;
        }

        // The head, shaded down its right side, with a line round it wherever it meets nothing.
        var skull = new HashSet<(int X, int Y)>();
        for (var y = 0; y < head.Length; y++)
        {
            var half = head[y];
            for (var x = 0; x < 24; x++)
            {
                var what = half[x < 12 ? x : 23 - x];
                if (what == '.')
                    continue;
                var end = x > 13 && (x + 2 > 23 || head[y][23 - (x + 2)] == '.');
                if (back && what is 'S' or 's' or 'X')
                    what = y > 11 && what == 'X' ? 'h' : 'H';
                Dot(x, y, what switch
                {
                    'H' => end ? hairShade : p.Hair,
                    'h' => hairShade,
                    'S' => end ? skinShade : p.Skin,
                    's' => skinShade,
                    _ => Plum,
                });
                skull.Add((x, y));
            }
        }

        foreach (var (x, y) in skull)
            foreach (var beside in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
                if (!cells.ContainsKey(beside))
                    cells[beside] = Plum;

        if (back)
        {
            foreach (var x in new[] { 6, 11, 17 })
                for (var y = 3; y < 13; y++)
                    Dot(x, y, hairShade);
        }
        else
        {
            // The face.
            var eyes = Vector3.Lerp(p.Eyes * 0.6f, Plum, 0.45f);
            var mouth = new Vector3(0.75f, 0.31f, 0.39f);
            var blush = new Vector3(0.96f, 0.59f, 0.63f);
            var rows = f.Female ? 3 : 2;
            foreach (var first in new[] { 7, 15 })
            {
                var at = first + turn;
                if (f.Shut || f.Content)
                {
                    Dot(at, 13, eyes);
                    Dot(at + 1, 13, eyes);
                    Dot(at - 1, 12, eyes);
                    Dot(at + 2, 12, eyes);
                }
                else if (f.Happy)
                {
                    Dot(at, 12, eyes);
                    Dot(at + 1, 12, eyes);
                    Dot(at - 1, 13, eyes);
                    Dot(at + 2, 13, eyes);
                }
                else
                {
                    var x = at + f.Glance;
                    for (var y = 11; y < 11 + rows; y++)
                    {
                        Dot(x, y, eyes);
                        Dot(x + 1, y, eyes);
                    }

                    Dot(x, 11, Glint);
                }
            }

            Dot(5 + turn, 14, blush);
            Dot(6 + turn, 14, blush);
            Dot(Math.Min(17 + turn, 20), 14, blush);
            Dot(Math.Min(18 + turn, 20), 14, blush);
            Dot(11 + turn, 14, mouth);
            Dot(12 + turn, 14, mouth);
        }

        // What your race puts on a head.
        switch (race)
        {
            case 2:
                Pair(-2, 8, new[] { "S......", "SS.....", ".SSS...", "..SSSS.", "....SS." }, _ => p.Skin);
                break;
            case 3:
                Pair(-4, 7, new[] { "SS......", "SSSS....", ".SSSSS..", "..SSSSS.", "....SSS." }, _ => p.Skin);
                break;
            case 4:
                Pair(0, -3, new[] { "..XX........", ".XWWX.......", ".XWPWX......", "XWWPPWX.....", "XWWPPPWX....", "XWWWWWWWX..." },
                    c => c switch { 'X' => Plum, 'P' => back ? p.Hair : new Vector3(0.96f, 0.63f, 0.69f), _ => p.Hair }, false);
                break;
            case 6:
                Pair(0, 7, new[] { "II...", "IIi..", ".IIi.", ".IIIi", "..IIi", "...Ii" }, c => c == 'I' ? new Vector3(0.95f, 0.94f, 0.92f) : new Vector3(0.68f, 0.69f, 0.76f));
                if (!back)
                    Both(6, 15, new Vector3(0.95f, 0.94f, 0.92f));
                break;
            case 7:
                Pair(3, -3, new[] { ".HH...", "HUUH..", "HUUUH.", ".HHHH." }, c => c == 'U' ? new Vector3(0.96f, 0.63f, 0.69f) : p.Hair);
                Pair(2, 7, new[] { "..h", "hhh", ".hh", "hhh", "hhh", ".hh", "hhh", "..h" }, _ => hairShade);
                if (!back)
                {
                    var muzzle = Vector3.Lerp(p.Skin, Vector3.One, 0.7f);
                    foreach (var (y, from, to) in new[] { (12, 10, 13), (13, 9, 14), (14, 10, 13) })
                        for (var x = from; x <= to; x++)
                            Dot(x + turn, y, muzzle);
                    Dot(11 + turn, 12, Plum);
                    Dot(12 + turn, 12, Plum);
                    Dot(11 + turn, 14, Plum);
                    Dot(12 + turn, 14, Plum);
                }

                break;
            case 8:
                Pair(4, -9, new[] { ".HH..", "HUUH.", "HUUH.", "HUUH.", "HUUH.", ".HUUH", ".HUUH", ".HHUH", "..HHH", "..HHH" },
                    c => c == 'U' ? (back ? p.Hair : new Vector3(0.96f, 0.63f, 0.69f)) : p.Hair);
                break;
        }

        if (f.View == View.Angle)
        {
            for (var y = 9; y <= 14; y++)
            {
                Dot(5, y, p.Hair);
                Dot(6, y, p.Hair);
                Dot(7, y, y < 13 ? p.Hair : hairShade);
            }

            Dot(8, 9, p.Hair);
            Dot(8, 10, hairShade);
        }

        // A dark collar right under the mouth reads as a moustache: the chin stays skin.
        if (!back)
            for (var x = 9; x <= 14; x++)
                if (cells.TryGetValue((x + (f.View == View.Angle ? 2 : 0), 15), out var chin) && chin.X + chin.Y + chin.Z < 1.1f)
                    Dot(x + (f.View == View.Angle ? 2 : 0), 15, p.Skin);

        // Hats, masks, glasses and bows go over all of it.
        if (drawing != null)
        {
            foreach (var c in drawing.Cells)
            {
                if (!c.Over || f.NoHat || (back && c.Y is >= 9 and <= 15 && c.X is >= 4 and <= 19))
                    continue;
                // Glasses and masks turn with the face.
                var shift = c.Y is >= 9 and <= 15 && c.X is >= 5 and <= 18 ? turn : 0;
                Dot(c.X + shift, c.Y, Own(c));
            }
        }

        // Legs: a step lifts a foot, flying tucks them up behind, sitting puts them out in front.
        // Only the boots move; a weapon hanging down beside them stays whole where it is.
        // A weapon and the line round it: it stays where it is, in front of the feet.
        bool Held((int X, int Y) at)
        {
            if (drawing == null)
                return false;
            if (drawing.Weapon.Contains(at))
                return true;
            var (x, y) = at;
            return cells.TryGetValue(at, out var colour) && colour == Plum && (drawing.Weapon.Contains((x - 1, y))
                || drawing.Weapon.Contains((x + 1, y)) || drawing.Weapon.Contains((x, y - 1)) || drawing.Weapon.Contains((x, y + 1)));
        }

        // One boot, row by row.
        List<((int X, int Y) At, Vector3 Colour)> Foot(bool nearer, out bool crossed)
        {
            var (from, to) = nearer ? (12, 19) : (4, 11);
            var foot = new List<((int X, int Y) At, Vector3 Colour)>();
            crossed = false;
            for (var y = 29; y <= 34; y++)
            {
                // A row that runs right across is a long coat, not a boot: it stays.
                var (first, last) = (nearer ? 12 : 11, nearer ? 12 : 11);
                while (cells.ContainsKey((first - 1, y)))
                    first--;
                while (cells.ContainsKey((last + 1, y)))
                    last++;
                if (cells.ContainsKey((nearer ? 12 : 11, y)) && last - first > 12)
                    continue;
                for (var x = from; x <= to; x++)
                    if (cells.TryGetValue((x, y), out var colour))
                    {
                        if (Held((x, y)))
                            crossed = true;
                        else
                            foot.Add(((x, y), colour));
                    }
            }

            return foot;
        }

        // Stockier legs: each gets a column on its inner side, where there's room between them.
        for (var y = 27; y <= 34; y++)
        {
            if (cells.ContainsKey((10, y)) || cells.ContainsKey((11, y)) || cells.ContainsKey((12, y)) || cells.ContainsKey((13, y)))
                continue;
            if (cells.ContainsKey((8, y)) && !Held((8, y)))
                for (var x = 10; x >= 9; x--)
                    if (cells.TryGetValue((x - 1, y), out var colour))
                        cells[(x, y)] = colour;
            if (cells.ContainsKey((15, y)) && !Held((15, y)))
                for (var x = 13; x <= 14; x++)
                    if (cells.TryGetValue((x + 1, y), out var colour))
                        cells[(x, y)] = colour;
        }

        var leftFoot = Foot(false, out var leftCrossed);
        var rightFoot = Foot(true, out var rightCrossed);

        void Boot(bool nearer, int dx, int dy)
        {
            var own = nearer ? rightFoot : leftFoot;
            var shape = own;
            // Something crosses this one, so part of it is hidden: the other boot, turned about, stands in.
            if (nearer ? rightCrossed && !leftCrossed : leftCrossed && !rightCrossed)
                shape = (nearer ? leftFoot : rightFoot).ConvertAll(c => ((23 - c.At.X, c.At.Y), c.Colour));
            var front = new List<((int X, int Y) At, Vector3 Colour)>();
            foreach (var (at, colour) in cells)
                if (at.Y >= 26 && Held(at))
                    front.Add((at, colour));
            foreach (var (at, _) in own)
                cells.Remove(at);
            foreach (var (at, colour) in shape)
                cells[(at.X + dx, at.Y + dy)] = colour;
            foreach (var (at, colour) in front)
                cells[at] = colour;
            // What the boot was covering of the weapon shows now.
            foreach (var (at, _) in own)
                if (!cells.ContainsKey(at) && drawing != null && drawing.Whole.TryGetValue(at, out var behind))
                    cells[at] = behind;
        }

        // Turned at all, forward is to the right.
        var turned = f.View is View.Angle or View.Side;
        if (f.Sit)
        {
            // The weapon comes out first, so sitting doesn't take rows out of it, and goes back whole.
            var held = new Dictionary<(int X, int Y), Vector3>();
            // Only squares still showing the weapon itself: where the head or hair has gone over it, that stays put.
            if (drawing != null)
                foreach (var c in drawing.Cells)
                    if (!c.Over && Held((c.X, c.Y)) && cells.TryGetValue((c.X, c.Y), out var shown) && shown == Own(c))
                        held[(c.X, c.Y)] = shown;
            foreach (var at in held.Keys)
                cells.Remove(at);
            // Where it crossed the doll, what's beside it fills the gap.
            foreach (var (x, y) in held.Keys)
                if (cells.TryGetValue((x - 1, y), out var beside) && (cells.ContainsKey((x + 1, y)) || cells.ContainsKey((x, y + 1))))
                    cells[(x, y)] = beside;

            // Out to each side facing you; both forward when turned.
            Boot(true, turned ? 5 : 3, 0);
            Boot(false, turned ? 3 : -3, 0);
            cells = Shorten(cells, 30, 29, 28, 27);
            SetDown(cells, drawing?.Whole, held);
        }
        else if (f.Fly)
        {
            Boot(false, turned ? -2 : 0, -2);
            Boot(true, turned ? -1 : 0, -1);
        }
        else if (f.Step > 0)
        {
            Boot(f.Step == 2, turned ? 1 : 0, -2);
        }

        if (f.View == View.Angle)
        {
            var narrowed = new Dictionary<(int X, int Y), Vector3>();
            foreach (var ((x, y), colour) in cells)
            {
                // Body columns on the far side are lost to the turn; above the neck, one behind the eye.
                var gone = y >= 16 ? new[] { 15, 17 } : new[] { 21 };
                if (Array.IndexOf(gone, x) >= 0)
                    continue;
                var shift = 0;
                foreach (var column in gone)
                    if (x > column)
                        shift++;
                narrowed[(x - shift, y)] = colour;
            }

            cells = narrowed;
        }

        var woman = f.Female;
        var tall = woman ? Taller[race - 1].Woman : Taller[race - 1].Man;
        var broad = woman ? Broader[race - 1].Woman : Broader[race - 1].Man;
        if (tall > 0)
            cells = Lengthen(cells, 29, tall);
        else if (tall < 0)
            cells = Shorten(cells, new[] { 28, 25, 21, 19, 17 }[..-tall]);
        var seams = new[] { 17, 6, 19, 4 };
        for (var i = 0; i < broad * 2; i++)
            cells = Widen(cells, seams[i]);
        // Men stand a touch wider than that again, shoulders to boots.
        if (!woman)
            cells = Widen(Widen(cells, 15), 8);

        Overhead(cells, f);

        var placed = new Dictionary<(int X, int Y), Vector3>();
        foreach (var ((x, y), colour) in cells)
        {
            var across = f.Left ? (Middle * 2) - 1 - (x + Left0) : x + Left0;
            var down = y + Top0;
            if (across >= 0 && across < Wide && down >= 0 && down < High)
                placed[(across, down)] = colour;
        }

        return placed;
    }

    // Each part of the doll, the colour it was designed in and the colour you're wearing there.
    private static List<(int Top, int Bottom, Vector3 Was, Vector3 Now)> Dyes(Drawing? drawing, Palette p)
    {
        var dyes = new List<(int, int, Vector3, Vector3)>();
        if (drawing == null)
            return dyes;

        // The commonest colour of cloth in a patch, leaving out any already spoken for.
        Vector3? Main(int top, int bottom, bool hat, params Vector3?[] taken)
        {
            var counts = new Dictionary<Vector3, int>();
            foreach (var c in drawing.Cells)
            {
                if (c.Role != '\0' || c.Y < top || c.Y > bottom || c.X < 1 || c.X > 22 || (hat && !c.Over && c.Y > 5)
                    || Vector3.Distance(c.Colour, Plum) < 0.08f || Array.Exists(taken, t => t is { } spoken && Alike(c.Colour, spoken)))
                    continue;
                counts[c.Colour] = counts.GetValueOrDefault(c.Colour) + 1;
            }

            Vector3? found = null;
            var most = 2;
            foreach (var (colour, count) in counts)
                if (count > most)
                    (found, most) = (colour, count);
            return found;
        }

        void Add(int top, int bottom, Vector3? was, Vector3? now)
        {
            if (was is { } from && now is { } to)
                dyes.Add((top, bottom, from, to));
        }

        // Boots first, then the main cloth wherever it falls (coat tails and all), its second colour, and what's left of the legs.
        var feet = Main(29, 34, false);
        Add(29, 34, feet, p.Feet);
        var body = Main(16, 30, false);
        Add(15, 34, body, p.Body);
        var trim = Main(16, 30, false, body);
        Add(15, 34, trim, p.Trim);
        Add(24, 30, Main(24, 30, false, body, trim), p.Legs);
        Add(-12, 8, Main(-12, 8, true), p.Hat);
        return dyes;
    }

    // The same cloth in light or shadow.
    private static bool Alike(Vector3 a, Vector3 b)
    {
        static Vector3 Hue(Vector3 c) => c / Math.Max(0.15f, Math.Max(c.X, Math.Max(c.Y, c.Z)));
        static float Light(Vector3 c) => (c.X + c.Y + c.Z) / 3f;
        return Vector3.Distance(Hue(a), Hue(b)) < 0.22f && Math.Abs(Light(a) - Light(b)) < 0.22f;
    }

    private static Vector3 Dyed(List<(int Top, int Bottom, Vector3 Was, Vector3 Now)> dyes, int x, int y, Vector3 colour)
    {
        // Outlines are never recoloured, however dark the gear.
        if (Outline(colour))
            return colour;

        foreach (var d in dyes)
        {
            if (y < d.Top || y > d.Bottom || x < 1 || x > 22 || !Alike(colour, d.Was))
                continue;
            // Keep its light and shade.
            var shade = Math.Clamp((colour.X + colour.Y + colour.Z + 0.05f) / (d.Was.X + d.Was.Y + d.Was.Z + 0.05f), 0.6f, 1.35f);
            return Vector3.Clamp(d.Now * shade, Vector3.Zero, Vector3.One);
        }

        return colour;
    }

    // The colour of the nearest thing in the same row that isn't hair, looking towards the middle first.
    private static Vector3? Beside(Drawing drawing, int x, int y, Func<(int X, int Y, Vector3 Colour, char Role, bool Over), Vector3> colour)
    {
        var towards = x < 12 ? 1 : -1;
        for (var step = 1; step <= 6; step++)
            foreach (var c in drawing.Cells)
                if (!c.Over && c.Y == y && c.X == x + (towards * step) && c.Role is not ('#' or '$') && Vector3.Distance(c.Colour, Plum) > 0.08f)
                    return colour(c);
        return null;
    }

    // The palest skins fade into everything and the darkest swallow the face, so both ends are drawn in.
    public static Vector3 Readable(Vector3 skin)
    {
        const float palest = 0.93f, darkest = 0.46f;
        static float Light(Vector3 c) => (c.X * 0.299f) + (c.Y * 0.587f) + (c.Z * 0.114f);
        // A touch lighter than the game's own, so the face reads at this size.
        skin = Vector3.Lerp(skin, new Vector3(1f, 0.94f, 0.9f), 0.3f);
        var light = Light(skin);
        if (light >= darkest && light <= palest)
            return skin;

        // Towards a warm skin from either end, so it never turns grey.
        var warm = light > palest ? new Vector3(0.95f, 0.76f, 0.64f) : new Vector3(0.76f, 0.54f, 0.42f);
        var goal = light > palest ? palest : darkest;
        return Vector3.Lerp(skin, warm, Math.Clamp((goal - light) / (Light(warm) - light), 0f, 1f));
    }

    // Above the head: the umbrella and the z.
    private static void Overhead(Dictionary<(int X, int Y), Vector3> cells, Figure f)
    {
        var crown = 0;
        foreach (var (_, y) in cells.Keys)
            crown = Math.Min(crown, y);
        if (f.Raining)
        {
            var dome = new Dictionary<(int X, int Y), Vector3>();
            var top = Math.Max(crown - 6, -Top0 + 1);
            string[] art = { ".........UUUUUUU.........", ".....UUUUUUUUUUUUUUU.....", "..UUUUUUUUUUUUUUUUUUUUU..", ".UUUUUUUUUUUUUUUUUUUUUUU.", "UUU.UUUUU.UUUUU.UUUUU.UUU" };
            for (var row = 0; row < art.Length; row++)
                for (var col = 0; col < art[row].Length; col++)
                    if (art[row][col] == 'U')
                        dome[(col, top + row)] = new Vector3(1f, 0.49f, 0.71f);
            for (var y = top + 5; y < 23; y++)
                dome[(21, y)] = new Vector3(0.6f, 0.38f, 0.28f);
            Edge(dome);
            foreach (var (at, colour) in dome)
                if (at.X is 20 or 21 or 22 ? !cells.ContainsKey(at) || at.Y < top + 6 : true)
                    cells[at] = colour;
        }

        if (f.Sleeping > 0)
        {
            var y = f.Sleeping == 2 ? -6 : -3;
            foreach (var (dx, dy) in new[] { (0, 0), (1, 0), (2, 0), (3, 0), (4, 0), (3, 1), (2, 2), (1, 3), (0, 4), (1, 4), (2, 4), (3, 4), (4, 4) })
                cells[(23 + dx, y + dy)] = new Vector3(1f, 0.97f, 0.93f);
        }
    }

    // How far a weapon can come down with a sitting doll before it would go through the floor.
    private static int Settle(IEnumerable<(int X, int Y)> weapon)
    {
        var bottom = 0;
        foreach (var (_, y) in weapon)
            bottom = Math.Max(bottom, y);
        return Math.Clamp(33 - bottom, 0, 4);
    }

    // A sitting doll's weapon, all of it: what was hidden goes behind, what showed goes in front.
    private static void SetDown(Dictionary<(int X, int Y), Vector3> cells, Dictionary<(int X, int Y), Vector3>? whole,
        Dictionary<(int X, int Y), Vector3> front)
    {
        var all = new List<(int X, int Y)>(front.Keys);
        if (whole != null)
            all.AddRange(whole.Keys);
        var down = Settle(all);
        if (whole != null)
            foreach (var ((x, y), colour) in whole)
                cells.TryAdd((x, y + down), colour);
        foreach (var ((x, y), colour) in front)
            cells[(x, y + down)] = colour;
    }

    private static void Drop(Dictionary<(int X, int Y), Vector3> cells, Func<int, int, bool> which)
    {
        var gone = new List<(int X, int Y)>();
        foreach (var (x, y) in cells.Keys)
            if (which(x, y))
                gone.Add((x, y));
        foreach (var at in gone)
            cells.Remove(at);
    }

    // Takes rows out and lets everything above them settle down.
    private static Dictionary<(int X, int Y), Vector3> Shorten(Dictionary<(int X, int Y), Vector3> cells, params int[] rows)
    {
        var shorter = new Dictionary<(int X, int Y), Vector3>();
        foreach (var ((x, y), colour) in cells)
        {
            if (Array.IndexOf(rows, y) >= 0)
                continue;
            var drop = 0;
            foreach (var row in rows)
                if (row > y)
                    drop++;
            shorter[(x, y + drop)] = colour;
        }

        return shorter;
    }

    // Repeats one row, pushing everything above it up.
    private static Dictionary<(int X, int Y), Vector3> Lengthen(Dictionary<(int X, int Y), Vector3> cells, int row, int times)
    {
        var longer = new Dictionary<(int X, int Y), Vector3>();
        foreach (var ((x, y), colour) in cells)
        {
            if (y < row)
                longer[(x, y - times)] = colour;
            else if (y > row)
                longer[(x, y)] = colour;
            else
                for (var i = 0; i <= times; i++)
                    longer[(x, y - i)] = colour;
        }

        return longer;
    }

    // Repeats one column, pushing everything outside it further out.
    private static Dictionary<(int X, int Y), Vector3> Widen(Dictionary<(int X, int Y), Vector3> cells, int column)
    {
        var out_ = column > 11 ? 1 : -1;
        var wider = new Dictionary<(int X, int Y), Vector3>();
        foreach (var ((x, y), colour) in cells)
        {
            var past = (x - column) * out_;
            if (past > 0)
                wider[(x + out_, y)] = colour;
            else
            {
                wider[(x, y)] = colour;
                if (past == 0)
                    wider[(x + out_, y)] = colour;
            }
        }

        return wider;
    }

    private static void Edge(Dictionary<(int X, int Y), Vector3> cells)
    {
        var edge = new List<(int X, int Y)>();
        foreach (var (x, y) in cells.Keys)
            foreach (var beside in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
                if (!cells.ContainsKey(beside))
                    edge.Add(beside);
        foreach (var at in edge)
            cells[at] = Plum;
    }
}
