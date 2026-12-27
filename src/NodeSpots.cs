using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>Where each node stands. The game data only has the middle of an area; these are GatherBuddy Reborn's
/// recorded positions, by GatheringPoint row (see THIRD-PARTY-NOTICES.md).</summary>
public static class NodeSpots
{
    private static Dictionary<uint, List<Vector3>>? byBase;

    public static IReadOnlyList<Vector3> Of(IDataManager data, uint nodeBase, IPluginLog log)
    {
        byBase ??= Load(data, log);
        return byBase.TryGetValue(nodeBase, out var spots) ? spots : Array.Empty<Vector3>();
    }

    private static Dictionary<uint, List<Vector3>> Load(IDataManager data, IPluginLog log)
    {
        var found = new Dictionary<uint, List<Vector3>>();
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("node_positions.json")!;
            var file = System.Text.Json.JsonSerializer.Deserialize<Dictionary<uint, List<Spot>>>(stream)!;
            var points = data.GetExcelSheet<GatheringPoint>();
            foreach (var (row, spots) in file)
            {
                if (points.GetRowOrDefault(row) is not { } point)
                    continue;

                var nodeBase = point.GatheringPointBase.RowId;
                if (!found.TryGetValue(nodeBase, out var list))
                    found[nodeBase] = list = new List<Vector3>();
                list.AddRange(spots.Select(s => new Vector3(s.X, s.Y, s.Z)));
            }
        }
        catch (Exception ex)
        {
            // Without them the areas are searched instead.
            log.Warning(ex, "[Gather] Couldn't read the node positions.");
        }

        return found;
    }

    private sealed record Spot(float X, float Y, float Z);
}
