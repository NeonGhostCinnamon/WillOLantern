using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace MapSidebar;

/// <summary>What was ticked, as kept between sessions.</summary>
public sealed class SavedSelection
{
    public List<string> Ticked { get; set; } = new();
    public Dictionary<string, SavedWant> Wants { get; set; } = new();
    public Dictionary<uint, int> Amounts { get; set; } = new();
    public List<string> MarkedByItem { get; set; } = new();
}

public sealed class SavedWant
{
    public List<uint> Items { get; set; } = new();
    public int Amount { get; set; }
}

// The ticks come back after a reload or a crash. They are saved as they change, since a crash gives no warning.
// Nothing is started by it.
public sealed partial class MapSidebarWindow
{
    private readonly Stopwatch sinceSelectionCheck = Stopwatch.StartNew();
    private string savedSelection = string.Empty;

    private void RestoreSelection()
    {
        var saved = config.Selection;
        selectedGroups.UnionWith(saved.Ticked);
        tickOrder.AddRange(saved.Ticked);
        foreach (var (key, want) in saved.Wants)
            wants[key] = (want.Items.ToHashSet(), want.Amount);
        foreach (var (item, amount) in saved.Amounts)
            itemAmounts[item] = amount;
        markedByItem.UnionWith(saved.MarkedByItem);
        savedSelection = Signature(saved);
        if (saved.Ticked.Count > 0)
            log.Information("[Lists] {0} ticked entries brought back.", saved.Ticked.Count);
    }

    private void SaveSelection()
    {
        if (sinceSelectionCheck.ElapsedMilliseconds < 2000)
            return;

        sinceSelectionCheck.Restart();
        var now = new SavedSelection
        {
            Ticked = InOrder().ToList(),
            Wants = wants.Where(w => w.Value.Items.Count > 0).OrderBy(w => w.Key, StringComparer.Ordinal)
                .ToDictionary(w => w.Key, w => new SavedWant { Items = w.Value.Items.Order().ToList(), Amount = w.Value.Amount }),
            Amounts = itemAmounts.OrderBy(a => a.Key).ToDictionary(a => a.Key, a => a.Value),
            MarkedByItem = markedByItem.Order(StringComparer.Ordinal).ToList(),
        };
        var signature = Signature(now);
        if (signature == savedSelection)
            return;

        savedSelection = signature;
        config.Selection = now;
        saveConfig();
    }

    private static string Signature(SavedSelection s) => System.Text.Json.JsonSerializer.Serialize(s);
}
