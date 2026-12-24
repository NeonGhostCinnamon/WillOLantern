using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>
/// Whether a timed fish can be caught now. Eorzea's clock and weather both follow from the real time, so the next
/// opening can be worked out. Fisher's Intuition can't: it depends on what you catch.
/// </summary>
public sealed class FishTimes
{
    public readonly record struct State(bool Up, System.TimeSpan? Change);

    // Real seconds in an Eorzea hour, one weather period (8 hours) and one day.
    private const double Hour = 175;
    private const long Period = 1400, Day = 4200;

    private readonly IDataManager data;
    private readonly Dictionary<uint, List<(uint Weather, int Upto)>> rates = new();
    // When each answer stops being true (or is worth another look), and what it was.
    private readonly Dictionary<(uint, uint), (long Until, bool Up, bool Changes)> cache = new();

    public FishTimes(IDataManager data) => this.data = data;

    public State Of(uint fish, uint territory, FishTips.Tip tip)
    {
        var now = System.DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (cache.TryGetValue((fish, territory), out var known) && now < known.Until)
            return new State(known.Up, known.Changes ? System.TimeSpan.FromSeconds(known.Until - now) : null);

        var up = IsUp(now, territory, tip);
        System.TimeSpan? change = null;
        // Looks up to two days ahead, a quarter of an Eorzea hour at a time.
        for (var step = 1; step <= 4000; step++)
        {
            var at = ((long)(now / (Hour / 4)) + step) * (Hour / 4);
            if (IsUp((long)System.Math.Ceiling(at), territory, tip) == up)
                continue;

            change = System.TimeSpan.FromSeconds(at - now);
            break;
        }

        // With no change in sight it is looked at again in ten minutes.
        cache[(fish, territory)] = (now + (change is { } ahead ? System.Math.Max((long)ahead.TotalSeconds, 1) : 600), up, change != null);
        return new State(up, change);
    }

    private bool IsUp(long time, uint territory, FishTips.Tip tip)
    {
        if (tip.Window.Length == 2)
        {
            var hour = time / Hour % 24;
            var from = Parse(tip.Window[0]);
            var to = Parse(tip.Window[1]);
            if (from <= to ? hour < from || hour >= to : hour < from && hour >= to)
                return false;
        }

        return (tip.Weather.Length == 0 || tip.Weather.Contains(Weather(time, territory)))
            && (tip.WeatherBefore.Length == 0 || tip.WeatherBefore.Contains(Weather(time - Period, territory)));
    }

    private static double Parse(string clock)
    {
        var parts = clock.Split(':');
        return int.Parse(parts[0]) + (parts.Length > 1 ? int.Parse(parts[1]) / 60.0 : 0);
    }

    private uint Weather(long time, uint territory)
    {
        if (!rates.TryGetValue(territory, out var list))
        {
            list = new List<(uint, int)>();
            var row = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory);
            if (row != null && data.GetExcelSheet<WeatherRate>().GetRowOrDefault(row.Value.WeatherRate.RowId) is { } rate)
            {
                var sum = 0;
                for (var i = 0; i < rate.Rate.Count; i++)
                {
                    if (rate.Rate[i] == 0)
                        continue;

                    sum += rate.Rate[i];
                    list.Add((rate.Weather[i].RowId, sum));
                }
            }

            rates[territory] = list;
        }

        // The game's own roll for the period: a number from 0 to 99.
        var increment = (uint)((time / (long)Hour) + 8 - ((time / (long)Hour) % 8)) % 24;
        var seed = (uint)(time / Day * 100) + increment;
        var mixed = (seed << 11) ^ seed;
        var roll = (int)(((mixed >> 8) ^ mixed) % 100);
        return list.FirstOrDefault(w => roll < w.Upto).Weather;
    }
}
