using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// Pixel art made from the game's own pictures: your gear's colours and the mount under you. The picture's
// coloured tile is cut away and what's left is shrunk to a few big pixels.
public sealed partial class MapSidebarWindow
{
    private const int TileSide = 40;

    // The plain tile behind items of each rarity, worked out once from many items.
    private readonly Dictionary<byte, Vector3[]?> tiles = new();

    private Vector3[]? IconPixels(uint icon)
    {
        var file = dataManager.GetFile<Lumina.Data.Files.TexFile>($"ui/icon/{icon / 1000 * 1000:D6}/{icon:D6}.tex");
        if (file == null || file.Header.Width != TileSide || file.Header.Height != TileSide)
            return null;

        // Blue, green, red, see-through.
        var data = file.ImageData;
        var pixels = new Vector3[TileSide * TileSide];
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = new Vector3(data[(i * 4) + 2], data[(i * 4) + 1], data[i * 4]) / 255f;
        return pixels;
    }

    // Items of many shapes, so the middle value at each spot is the tile showing through.
    private Vector3[]? Tile(byte rarity)
    {
        if (tiles.TryGetValue(rarity, out var known))
            return known;

        var kinds = new HashSet<uint>();
        var pictures = new List<Vector3[]>();
        foreach (var item in dataManager.GetExcelSheet<Item>())
        {
            if (item.Rarity != rarity || item.Icon == 0 || !kinds.Add(item.ItemUICategory.RowId) || IconPixels(item.Icon) is not { } picture)
                continue;
            pictures.Add(picture);
            if (pictures.Count == 21)
                break;
        }

        Vector3[]? tile = null;
        if (pictures.Count >= 5)
        {
            static float Middle(IEnumerable<float> values) => values.Order().ElementAt(values.Count() / 2);
            tile = new Vector3[TileSide * TileSide];
            for (var i = 0; i < tile.Length; i++)
                tile[i] = new Vector3(Middle(pictures.Select(p => p[i].X)), Middle(pictures.Select(p => p[i].Y)), Middle(pictures.Select(p => p[i].Z)));
        }

        return tiles[rarity] = tile;
    }

    // Everything joined to the edge that looks like background goes; what's enclosed stays.
    private static bool[] Cut(Func<int, bool> background)
    {
        var gone = new bool[TileSide * TileSide];
        var todo = new Stack<(int X, int Y)>();
        void Try(int x, int y)
        {
            if (x < 2 || y < 2 || x >= TileSide - 2 || y >= TileSide - 2 || gone[(y * TileSide) + x] || !background((y * TileSide) + x))
                return;
            gone[(y * TileSide) + x] = true;
            todo.Push((x, y));
        }

        for (var i = 2; i < TileSide - 2; i++)
        {
            Try(i, 2);
            Try(i, TileSide - 3);
            Try(2, i);
            Try(TileSide - 3, i);
        }

        while (todo.TryPop(out var at))
        {
            Try(at.X + 1, at.Y);
            Try(at.X - 1, at.Y);
            Try(at.X, at.Y + 1);
            Try(at.X, at.Y - 1);
        }

        var kept = new bool[TileSide * TileSide];
        for (var y = 2; y < TileSide - 2; y++)
            for (var x = 2; x < TileSide - 2; x++)
                kept[(y * TileSide) + x] = !gone[(y * TileSide) + x];
        return kept;
    }

    // An item's picture without its tile; the tile's own shade or a shadow on it counts as tile.
    private (Vector3[] Pixels, bool[] Kept)? ItemCut(uint icon, byte rarity)
    {
        if (IconPixels(icon) is not { } pixels || Tile(rarity) is not { } tile)
            return null;

        return (pixels, Cut(i =>
        {
            var (p, q) = (pixels[i], tile[i]);
            if (Vector3.Distance(p, q) <= 26f / 255f)
                return true;
            var shade = Vector3.Dot(p, q) / Math.Max(q.LengthSquared(), 0.001f);
            var tint = Vector3.Distance(p / Math.Max(p.X + p.Y + p.Z, 0.001f), q / Math.Max(q.X + q.Y + q.Z, 0.001f));
            return shade is >= 0.5f and <= 1.3f && tint < 0.02f;
        }));
    }

    // Shrunk so its longer side is this many pixels.
    private static Vector3?[,]? Shrink(Vector3[] pixels, bool[] kept, int longest)
    {
        var (left, top, right, bottom) = (TileSide, TileSide, -1, -1);
        for (var i = 0; i < kept.Length; i++)
        {
            if (!kept[i])
                continue;
            (left, top) = (Math.Min(left, i % TileSide), Math.Min(top, i / TileSide));
            (right, bottom) = (Math.Max(right, i % TileSide), Math.Max(bottom, i / TileSide));
        }

        if (right < left)
            return null;

        var cell = Math.Max(right - left + 1, bottom - top + 1) / (float)longest;
        var wide = Math.Max(1, (int)MathF.Ceiling((right - left + 1) / cell));
        var high = Math.Max(1, (int)MathF.Ceiling((bottom - top + 1) / cell));
        var art = new Vector3?[wide, high];
        for (var x = 0; x < wide; x++)
        {
            for (var y = 0; y < high; y++)
            {
                var (sum, count, all) = (Vector3.Zero, 0, 0);
                for (var j = top + (int)(y * cell); j < Math.Min(top + (int)MathF.Ceiling((y + 1) * cell), bottom + 1); j++)
                {
                    for (var i = left + (int)(x * cell); i < Math.Min(left + (int)MathF.Ceiling((x + 1) * cell), right + 1); i++)
                    {
                        all++;
                        if (!kept[(j * TileSide) + i])
                            continue;
                        sum += pixels[(j * TileSide) + i];
                        count++;
                    }
                }

                if (all > 0 && count >= all * 0.34f)
                    art[x, y] = sum / count;
            }
        }

        return art;
    }

    // Loose pixels with the same dark outline as the rest. corner is where cell (0, 0) goes.
    private static void DrawCells(ImDrawListPtr draw, Vector2 corner, float pixel, Dictionary<(int, int), Vector3> cells, float alpha)
    {
        uint Of(Vector3 c) => ImGui.GetColorU32(new Vector4(c, alpha));
        Vector2 At(int x, int y) => new(corner.X + MathF.Floor(x * pixel), corner.Y + MathF.Floor(y * pixel));
        var edge = new HashSet<(int X, int Y)>();
        foreach (var (x, y) in cells.Keys)
            foreach (var beside in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
                if (!cells.ContainsKey(beside))
                    edge.Add(beside);

        var dark = Of(SelfSprite.Plum);
        foreach (var (x, y) in edge)
            draw.AddRectFilled(At(x, y), At(x + 1, y + 1), dark);
        foreach (var ((x, y), colour) in cells)
            draw.AddRectFilled(At(x, y), At(x + 1, y + 1), Of(colour));
    }
}
