using System.Linq;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace MapSidebar;

// Side on: a head, body and legs of its own, dressed from the front's drawing, with the weapon whole.
public static partial class SelfSprite
{
    // A head seen from the side, facing right.
    private static readonly string[] SideHead =
    {
        "........HHHHHHH.........", "......HHHHHHHHHHH.......", ".....HHHHHHHHHHHHH......", "....HHHHHHHHHHHHHHH.....", "...HHHHHHHHHHHHHHHHH....",
        "...HHHHHHHHHHHHHHHHHH...", "..HHHHHHHHHHHHHHHHHHH...", "..HHHHHHHHHHHHHHHHHHH...", "..HHHHHHHHHHHHHHHHHHH...", "..hHHHHHHHHHHHHHHHHHH...",
        "..hHHHHHHHHLHHSHHHSHH...", "..hHHHHHHHLSSSSSSSSSS...", "..hhHHHHHHLSSSSSSSSSS...", "...hHHHHHHLSSSSSSSSS....", "....hHHHHHLLSSSSSSS.....",
    };


    private static void Stamp(Dictionary<(int X, int Y), Vector3> onto, Dictionary<(int X, int Y), Vector3> part, bool edged = true)
    {
        if (edged)
            Edge(part);
        foreach (var (at, colour) in part)
            onto[at] = colour;
    }

    // The separate things in a picture, each with its middle across.
    private static List<(Dictionary<(int X, int Y), Vector3> Cells, double Middle)> Pieces(Dictionary<(int X, int Y), Vector3> all)
    {
        var left = new HashSet<(int X, int Y)>(all.Keys);
        var pieces = new List<(Dictionary<(int X, int Y), Vector3>, double)>();
        var queue = new Queue<(int X, int Y)>();
        while (left.Count > 0)
        {
            var piece = new Dictionary<(int X, int Y), Vector3>();
            using (var any = left.GetEnumerator())
            {
                any.MoveNext();
                queue.Enqueue(any.Current);
            }

            left.Remove(queue.Peek());
            var sum = 0.0;
            while (queue.Count > 0)
            {
                var (x, y) = queue.Dequeue();
                piece[(x, y)] = all[(x, y)];
                sum += x;
                for (var dx = -1; dx <= 1; dx++)
                    for (var dy = -1; dy <= 1; dy++)
                        if (left.Remove((x + dx, y + dy)))
                            queue.Enqueue((x + dx, y + dy));
            }

            pieces.Add((piece, sum / piece.Count));
        }

        return pieces;
    }

    private static Dictionary<(int X, int Y), Vector3> Profile(Figure f, Palette p)
    {
        var race = Math.Clamp(f.Race, 1, 8);
        var drawing = Find(f.Job, f.Female, f.Armed);
        var plain = Find(f.Job, f.Female, false);
        var cells = new Dictionary<(int X, int Y), Vector3>();
        if (drawing == null || plain == null)
            return cells;

        var skinShade = Vector3.Lerp(p.Skin, new Vector3(0.9f, 0.45f, 0.5f), 0.22f);
        var hairShade = Vector3.Lerp(p.Hair * 0.82f, Plum, 0.08f);
        var dyes = Dyes(plain, p);
        Vector3 Own((int X, int Y, Vector3 Colour, char Role, bool Over) c) => c.Role switch
        {
            '!' => p.Skin, '"' => skinShade, '#' => p.Hair, '$' => hairShade, _ => Dyed(dyes, c.X, c.Y, c.Colour),
        };

        // What's worn, without weapon, hat, hair or outline.
        var worn = new Dictionary<(int X, int Y), Vector3>();
        var any = new Dictionary<(int X, int Y), Vector3>();
        foreach (var c in plain.Cells)
        {
            if (c.Over || plain.Weapon.Contains((c.X, c.Y)))
                continue;
            var colour = Own(c);
            any[(c.X, c.Y)] = colour;
            if (c.Role is not ('#' or '$') && Vector3.Distance(c.Colour, Plum) > 0.08f && !Outline(colour))
                worn[(c.X, c.Y)] = colour;
        }

        // The weapon whole, piece by piece, so nothing a hand or coat covered from the front is missing here.
        var pieces = Pieces(drawing.Whole);

        // Kept apart from the doll, so sitting can't take rows out of them.
        var behind = new Dictionary<(int X, int Y), Vector3>();
        var front = new Dictionary<(int X, int Y), Vector3>();

        // Put away it rides on your back, so it shows behind.
        if (!f.Armed)
            foreach (var (piece, middle) in pieces)
                foreach (var ((x, y), colour) in piece)
                    behind[(middle >= 12 ? 25 - x : x + 2, y)] = colour;
        else
            foreach (var (piece, middle) in pieces)
                if (middle < 12)
                    foreach (var ((x, y), colour) in piece)
                        behind[(16 - x, y - 2)] = colour;

        // Tail, out behind.
        if (race is 4 or 6 or 7)
        {
            var fur = race == 4 ? p.Hair : p.Hair * 0.92f;
            var tail = new Dictionary<(int X, int Y), Vector3>();
            string[] art = { "..WWW.....", "WWWWWW....", "WWWWWWW...", ".WWWWWWW..", "..WWWWWWW.", "...WWWWWWW", ".....WWWWW", ".......WWW" };
            for (var row = 0; row < art.Length; row++)
                for (var col = 0; col < art[row].Length; col++)
                    if (art[row][col] == 'W')
                        tail[(col, 19 + row)] = fur;
            Stamp(cells, tail);
        }

        // Side on it is simple: a skirt or coat hanging behind, the leggings and boots clear in front of it.
        Vector3? Common(int top, int bottom, int left, int right)
        {
            var counts = new Dictionary<Vector3, int>();
            for (var y = top; y <= bottom; y++)
                for (var x = left; x <= right; x++)
                    if (worn.TryGetValue((x, y), out var found))
                        counts[found] = counts.GetValueOrDefault(found) + 1;
            return counts.Count == 0 ? null : counts.MaxBy(c => c.Value).Key;
        }

        // Near-black cloth is lifted a little, or it vanishes into its own outline.
        static Vector3 Lifted(Vector3 c) => c.X + c.Y + c.Z < 0.4f ? Vector3.Lerp(c, new Vector3(0.4f, 0.38f, 0.42f), 0.25f) : c;

        var boot = Common(31, 33, 7, 16) ?? Plum;
        var legging = Common(28, 30, 8, 15) ?? Common(25, 27, 8, 15) ?? boot;

        // Something flares past the legs seen from the front: a skirt, a coat or a cape.
        var flare = Common(26, 30, 0, 6) ?? Common(26, 30, 17, 23) ?? (Common(25, 26, 7, 8) is { } skirt && Common(25, 26, 15, 16) != null ? skirt : null);
        if (flare != null && (Common(17, 25, 7, 16) ?? flare) is { } cloth)
        {
            var flap = new Dictionary<(int X, int Y), Vector3>();
            for (var y = 23; y <= 31; y++)
            {
                var back = 9 - ((y - 23) * 2 / 3);
                for (var x = back; x <= 11; x++)
                    flap[(x, y)] = Lifted(cloth) * (x <= back + 1 ? 0.82f : 1f);
            }
            Stamp(cells, flap);
        }

        // Legs: a step apart, the far one darker, each toe the way it faces. Flying, they trail back and up.
        var (farAt, nearAt) = f.Fly ? (7, 11) : f.Step == 1 ? (8, 14) : f.Step == 2 ? (13, 9) : (10, 12);
        var tuck = f.Fly ? 2 : 0;
        foreach (var (at, shade) in new[] { (farAt, 0.8f), (nearAt, 1f) })
        {
            var leg = new Dictionary<(int X, int Y), Vector3>();
            for (var y = 25; y <= 33; y++)
                for (var x = 0; x < (y >= 32 ? 3 : 2); x++)
                    leg[(at + x, y - tuck)] = Lifted(y >= 30 ? boot : legging) * shade;
            Stamp(cells, leg);
        }

        // The body down to the hips, a band to a row in its commonest colour: the front's inner lines would stack up as bars.
        var body = new Dictionary<(int X, int Y), Vector3>();
        for (var y = 15; y <= 25; y++)
        {
            if (Common(y, y, 7, 16) is not { } band)
                continue;
            var (from, to) = y == 15 ? (10, 14) : (9, 14);
            for (var x = from; x <= to; x++)
                body[(x, y)] = x <= from + 1 ? band * 0.82f : band;
            // What runs down the middle of the front (a shirt, a sash) shows as an edge in front.
            if (worn.TryGetValue((11, y), out var middle) && middle != band)
                body[(to, y)] = middle;
        }

        Stamp(cells, body);

        // The head.
        var head = new Dictionary<(int X, int Y), Vector3>();
        var short_ = f.Hair == 1 || (f.Hair == 0 && !f.Female);
        // The edge of the hair is drawn in, so it never runs into the face, however alike the colours.
        var line = Vector3.Lerp(hairShade, Plum, 0.6f);
        for (var y = 0; y < SideHead.Length; y++)
            for (var x = 0; x < 24; x++)
            {
                var what = SideHead[y][x];
                if (what != '.')
                    head[(x, y)] = what switch { 'H' => p.Hair, 'h' => hairShade, 'S' => p.Skin, 'L' => line, _ => Plum };
            }

        // A few strands, and a shine across the top.
        foreach (var (x, from, to) in new[] { (5, 6, 12), (8, 9, 14), (13, 3, 8) })
            for (var y = from; y < to; y++)
                head[(x, y)] = hairShade;
        for (var x = 8; x <= 13; x++)
            head[(x, x is 8 or 13 ? 3 : 2)] = Vector3.Lerp(p.Hair, Vector3.One, 0.45f);

        if (!short_ && f.Hair != 3)
            for (var y = 14; y < (f.Hair == 2 ? 23 : 18); y++)
                for (var x = 3; x < (y > 19 ? 7 : 10); x++)
                    head[(x, y)] = x is 3 or 9 ? hairShade : p.Hair;
        if (f.Hair is 3 or 4)
            for (var y = 8; y < 21; y++)
                for (var x = y < 11 ? 1 : 0; x < (y > 17 ? 3 : 4); x++)
                    head[(x, y)] = y > 17 || x == 0 ? hairShade : p.Hair;
        Stamp(cells, head);

        // Face.
        var eyes = Vector3.Lerp(p.Eyes * 0.6f, Plum, 0.45f);
        if (f.Shut || f.Content)
        {
            foreach (var at in new[] { (15, 12), (16, 13), (17, 13), (18, 12) })
                cells[at] = eyes;
        }
        else if (f.Happy)
        {
            foreach (var at in new[] { (15, 13), (16, 12), (17, 12), (18, 13) })
                cells[at] = eyes;
        }
        else
        {
            for (var y = 11; y < (f.Female ? 14 : 13); y++)
            {
                cells[(16, y)] = eyes;
                cells[(17, y)] = eyes;
            }

            cells[(17, 11)] = Glint;
        }

        cells[(14, 14)] = cells[(15, 14)] = new Vector3(0.96f, 0.59f, 0.63f);
        cells[(18, 13)] = new Vector3(0.75f, 0.31f, 0.39f);

        // Race, seen from the side.
        var extra = new Dictionary<(int X, int Y), Vector3>();
        var pink = new Vector3(0.96f, 0.63f, 0.69f);
        void Art(int x, int y, string[] art, Func<char, Vector3> ink)
        {
            for (var row = 0; row < art.Length; row++)
                for (var col = 0; col < art[row].Length; col++)
                    if (art[row][col] != '.')
                        extra[(x + col, y + row)] = ink(art[row][col]);
        }

        switch (race)
        {
            case 2: Art(5, 9, new[] { "S.......", "SSS.....", ".SSSSS..", "...SSSSS", ".....SS." }, _ => p.Skin); break;
            case 3: Art(3, 8, new[] { "SS........", "SSSS......", ".SSSSSS...", "..SSSSSSS.", ".....SSSS." }, _ => p.Skin); break;
            case 4: Art(6, -3, new[] { "..HH.......", ".HPPH......", ".HPPPH..H..", "HHPPPH.HPH.", "HHHHHHHHHHH" }, c => c == 'P' ? pink : p.Hair); break;
            case 6: Art(6, 7, new[] { "IIII..", "..IIi.", "...IIi", "..IIi.", ".IIi..", "IIi..." }, c => c == 'I' ? new Vector3(0.95f, 0.94f, 0.92f) : new Vector3(0.68f, 0.69f, 0.76f)); break;
            case 7:
                Art(8, -3, new[] { ".HHH..", "HPPHH.", "HPPPH.", "HHHHH." }, c => c == 'P' ? pink : p.Hair);
                Art(16, 12, new[] { "MMMMMM.", "MMMMMMK", ".MMMM.." }, c => c == 'K' ? Plum : Vector3.Lerp(p.Skin, Vector3.One, 0.6f));
                break;
            case 8: Art(7, -9, new[] { "HH.....", "HPH....", "HPPH...", "HPPH.HH", ".HPPHHH", ".HPPHPH", "..HPPHH", "..HPPHH", "...HHHH", "...HHHH" }, c => c == 'P' ? pink : p.Hair); break;
        }

        if (extra.Count > 0)
            Stamp(cells, extra);

        // Hat, crown or mask, moved round with the face.
        var hat = new Dictionary<(int X, int Y), Vector3>();
        if (!f.NoHat)
            foreach (var c in plain.Cells)
                if (c.Over)
                    hat[(c.X >= 4 && c.X <= 19 && c.Y >= 9 ? c.X + 4 : c.X, c.Y)] = Own(c);
        foreach (var (at, colour) in hat)
            if (!(at.Y is >= 10 and <= 15 && at.X is >= 6 and <= 13))
                cells[at] = colour;

        // The near arm over the body: sleeve, then hand, swung out a little when something's in it.
        var sleeve = worn.GetValueOrDefault((4, 18), worn.GetValueOrDefault((5, 19), p.Skin));
        var glove = any.GetValueOrDefault((4, 24), worn.GetValueOrDefault((4, 23), p.Skin));
        var arm = new Dictionary<(int X, int Y), Vector3>();
        for (var y = 17; y <= 19; y++)
        {
            var lean = f.Armed ? Math.Max(0, y - 19) : (y - 17) / 4;
            for (var x = 10; x <= 11; x++)
                arm[(x + lean, y)] = x == 10 ? sleeve * 0.85f : sleeve;
        }

        var handOut = f.Armed ? 3 : 1;
        foreach (var (x, y) in new[] { (10, 23), (11, 23), (10, 24), (11, 24) })
            arm[(x + handOut, y - 3)] = glove;
        Stamp(cells, arm);

        // Drawn, it's out in front, with the hand over its grip.
        if (f.Armed)
        {
            var two = false;
            foreach (var (piece, middle) in pieces)
                if (middle >= 12)
                {
                    two = true;
                    // Only the outline that touches the thing itself: a second ring makes a black slab of a blade.
                    foreach (var ((x, y), colour) in piece)
                        if (!Outline(colour) || new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) }
                                .Any(n => piece.TryGetValue(n, out var beside) && !Outline(beside)))
                            front[(x - 4, y - 3)] = colour;
                }

            if (two)
            {
                // The Samurai's hand is bare; what the front view has there is the sleeve.
                var hand = f.Job == 34 ? p.Skin : worn.GetValueOrDefault((4, 24), p.Skin);
                var fist = new Dictionary<(int X, int Y), Vector3>();
                foreach (var at in new[] { (17, 19), (18, 19), (17, 20), (18, 20) })
                    fist[at] = hand;
                Stamp(front, fist);
            }
        }

        return Finish(cells, behind, front, f, race);
    }

    // Sitting, race height and placing in the room, the same as the front.
    private static Dictionary<(int X, int Y), Vector3> Finish(Dictionary<(int X, int Y), Vector3> cells,
        Dictionary<(int X, int Y), Vector3> behind, Dictionary<(int X, int Y), Vector3> front, Figure f, int race)
    {
        var (low, high) = (0, 0);
        if (f.Sit)
        {
            cells = Shorten(cells, 30, 29, 28, 27);
            (low, high) = (Settle(behind.Keys), Settle(front.Keys));
        }

        foreach (var ((x, y), colour) in behind)
            cells.TryAdd((x, y + low), colour);
        foreach (var ((x, y), colour) in front)
            cells[(x, y + high)] = colour;
        var tall = f.Female ? Taller[race - 1].Woman : Taller[race - 1].Man;
        if (tall > 0)
            cells = Lengthen(cells, 29, tall);
        else if (tall < 0)
            cells = Shorten(cells, new[] { 28, 25, 21, 19, 17 }[..-tall]);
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
}
