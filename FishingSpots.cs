using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.Json;

namespace MapSidebar;

/// <summary>
/// Fishing spot names and positions, copied from WahTools' survey data (Data/fishing_spots.json, embedded in the plugin).
/// A spot's position is its first surveyed stand, the same point WahTools uses.
/// </summary>
public static class FishingSpots
{
    private sealed record Spot(uint Id, string Name, uint Territory, Vector3 Position);

    private static List<Spot>? spots;
    private static readonly Dictionary<uint, float> headings = new();

    /// <summary>Which way to face at a spot's position to cast into the water, when surveyed.</summary>
    public static float? Heading(uint id)
    {
        spots ??= Load();
        return headings.TryGetValue(id, out var heading) ? heading : null;
    }

    /// <summary>The fishing spots on one territory.</summary>
    public static List<(uint Id, string Name, Vector3 Position)> In(uint territoryId)
    {
        spots ??= Load();
        return spots
            .Where(s => s.Territory == territoryId)
            .Select(s => (s.Id, s.Name, s.Position))
            .ToList();
    }

    private static List<Spot> Load()
    {
        var result = new List<Spot>();
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("fishing_spots.json");
        if (stream == null)
            return result;

        using var doc = JsonDocument.Parse(stream);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.TryGetProperty("heading", out var facing))
                headings[e.GetProperty("id").GetUInt32()] = (float)facing.GetDouble();

            result.Add(new Spot(
                e.GetProperty("id").GetUInt32(),
                e.GetProperty("name").GetString() ?? string.Empty,
                e.GetProperty("territory").GetUInt32(),
                new Vector3(
                    (float)e.GetProperty("x").GetDouble(),
                    (float)e.GetProperty("y").GetDouble(),
                    (float)e.GetProperty("z").GetDouble())));
        }

        return result;
    }
}
