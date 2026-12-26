using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>Walks a mark's spawn points in turn, with a minion out where the mark asks for one.</summary>
public sealed class Patrol
{
    private readonly Navigation navigation;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly IClientState clientState;
    private uint territory;
    private readonly List<Vector3> left = new();
    private readonly System.Diagnostics.Stopwatch timer = System.Diagnostics.Stopwatch.StartNew();

    public Patrol(Navigation navigation, IObjectTable objects, IDataManager data, IClientState clientState, IPluginLog log)
    {
        this.clientState = clientState;
        this.navigation = navigation;
        this.objects = objects;
        this.data = data;
        this.log = log;
    }

    public bool Active => left.Count > 0;
    public int Left => left.Count;

    /// <summary>The minion is named in English; empty for none.</summary>
    public unsafe void Start(IEnumerable<Vector3> spots, string minion)
    {
        left.Clear();
        left.AddRange(spots);
        territory = clientState.TerritoryType;
        var actions = ActionManager.Instance();
        if (minion.Length > 0 && actions != null)
        {
            var row = data.GetExcelSheet<Companion>(ClientLanguage.English)
                .FirstOrDefault(c => string.Equals(c.Singular.ExtractText(), minion, System.StringComparison.OrdinalIgnoreCase));
            if (row.RowId != 0)
                actions->UseAction(ActionType.Companion, row.RowId);
            log.Information("[Hunt] Patrol with {0} ({1}).", minion, row.RowId);
        }

        log.Information("[Hunt] Patrolling {0} spawn points.", left.Count);
    }

    public void Stop()
    {
        if (left.Count == 0)
            return;

        left.Clear();
        navigation.Stop();
    }

    public void Tick()
    {
        if (!Active || timer.ElapsedMilliseconds < 1000 || objects.LocalPlayer is not { } player)
            return;

        timer.Restart();
        // The spots belong to the zone it started in.
        if (clientState.TerritoryType != territory)
        {
            Stop();
            return;
        }

        var here = player.Position;
        var next = left.OrderBy(s => Vector2.DistanceSquared(new Vector2(s.X, s.Z), new Vector2(here.X, here.Z))).First();
        if (Vector2.Distance(new Vector2(next.X, next.Z), new Vector2(here.X, here.Z)) < 8f || navigation.Stuck)
        {
            left.Remove(next);
            navigation.ClearStuck();
            if (left.Count == 0)
                navigation.Stop();
            return;
        }

        if (!navigation.Busy)
            navigation.MoveNear(next);
    }
}
