using System;
using System.Collections.Generic;
using System.Numerics;

namespace MapSidebar;

/// <summary>A holiday of the player's own: when it comes round each year, and what drifts past while it lasts.</summary>
public sealed class CustomHoliday
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "My holiday";
    public bool Enabled { get; set; } = true;

    public int StartMonth { get; set; } = 1;
    public int StartDay { get; set; } = 1;
    public int StartHour { get; set; }
    public int StartMinute { get; set; }
    public int EndMonth { get; set; } = 1;
    public int EndDay { get; set; } = 1;
    public int EndHour { get; set; } = 23;
    public int EndMinute { get; set; } = 59;

    public List<Vector4> Colours { get; set; } = new();

    // Written the way mark icons are: a symbol, a game icon or an image of your own.
    public List<string> Icons { get; set; } = new();

    public bool Falls { get; set; } = true;
    public bool Garland { get; set; } = true;

    /// <summary>Whether it is on at this moment; one that ends before it starts runs over the new year.</summary>
    public bool Covers(DateTime now)
    {
        var at = (now.Month, now.Day, now.Hour, now.Minute);
        var from = (StartMonth, StartDay, StartHour, StartMinute);
        var to = (EndMonth, EndDay, EndHour, EndMinute);
        return from.CompareTo(to) <= 0
            ? at.CompareTo(from) >= 0 && at.CompareTo(to) <= 0
            : at.CompareTo(from) >= 0 || at.CompareTo(to) <= 0;
    }
}
