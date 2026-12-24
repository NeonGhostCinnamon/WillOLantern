using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace MapSidebar;

/// <summary>Groups nearby spawn points and outlines each group, so an area can be shaded on the map.</summary>
public static class Zones
{
    // Points of one monster closer than this (in world units) belong to the same area.
    private const float Link = 60f;

    // How far the shaded area reaches past its outermost points.
    private const float Padding = 20f;

    /// <summary>Splits points into areas: a point joins every area it is close to, merging them.</summary>
    public static List<List<Vector2>> Cluster(IEnumerable<Vector2> points)
    {
        var areas = new List<List<Vector2>>();
        foreach (var point in points)
        {
            var near = areas.Where(a => a.Any(p => Vector2.DistanceSquared(p, point) <= Link * Link)).ToList();
            var area = new List<Vector2> { point };
            foreach (var other in near)
            {
                area.AddRange(other);
                areas.Remove(other);
            }

            areas.Add(area);
        }

        return areas;
    }

    /// <summary>A rounded convex outline around an area's points.</summary>
    public static List<Vector2> Outline(IReadOnlyList<Vector2> area)
    {
        var ring = new List<Vector2>();
        foreach (var point in area)
        {
            for (var i = 0; i < 12; i++)
            {
                var angle = MathF.Tau * i / 12f;
                ring.Add(point + (new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * Padding));
            }
        }

        // Monotone chain convex hull.
        ring = ring.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        var hull = new List<Vector2>();
        for (var pass = 0; pass < 2; pass++)
        {
            var start = hull.Count;
            foreach (var p in ring)
            {
                while (hull.Count >= start + 2 && Turn(hull[^2], hull[^1], p) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }

            hull.RemoveAt(hull.Count - 1);
            ring.Reverse();
        }

        return hull;
    }

    private static float Turn(Vector2 o, Vector2 a, Vector2 b) => ((a.X - o.X) * (b.Y - o.Y)) - ((a.Y - o.Y) * (b.X - o.X));
}
