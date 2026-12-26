using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>Eorzea time, weather and moon, worked out from the clock the way the game does, for the S ranks that wait on them.</summary>
public static class Sky
{
    // One Eorzea hour in real seconds.
    private const long Hour = 175;
    private static readonly Dictionary<(uint, string), (DateTime At, string Note)> cache = new();

    private static int HourOfDay(long hour) => (int)(hour % 24);

    // Days 1 to 32 of the Eorzea month: new moon on the first four, full on days 17 to 20.
    private static int Day(long hour) => (int)(hour / 24 % 32) + 1;

    private static bool FullMoon(long hour) => Day(hour) is >= 17 and <= 20;

    private static bool NewMoon(long hour) => Day(hour) <= 4;

    public static string Weather(long hour, uint territory, IDataManager data)
    {
        var unix = hour * Hour;
        var bell = unix / Hour;
        var step = (uint)((bell + 8 - (bell % 8)) % 24);
        var days = (uint)(unix / 4200);
        var seed = (days * 100) + step;
        var first = (seed << 11) ^ seed;
        var roll = ((first >> 8) ^ first) % 100;

        var rate = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory) is { } zone ? zone.WeatherRate.RowId : 0;
        var row = data.GetExcelSheet<WeatherRate>().GetRowOrDefault(rate);
        if (row == null)
            return string.Empty;

        var total = 0;
        for (var i = 0; i < row.Value.Rate.Count; i++)
        {
            total += row.Value.Rate[i];
            if (roll < total)
                return data.GetExcelSheet<Weather>(ClientLanguage.English).GetRowOrDefault(row.Value.Weather[i].RowId)?.Name.ExtractText() ?? string.Empty;
        }

        return string.Empty;
    }

    private static readonly Dictionary<(int, int, string, uint), (DateTime At, TimeSpan? Wait)> windows = new();

    /// <summary>
    /// How long until the Eorzea hours and weather both fit: zero for now, null if not in sight. Hours run from
    /// <paramref name="from"/> to <paramref name="to"/>, both included, over midnight if need be.
    /// </summary>
    public static TimeSpan? Until(int from, int to, string[] weathers, uint territory, IDataManager data)
    {
        var key = (from, to, string.Join(',', weathers), territory);
        var real = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var now = real / Hour;
        if (windows.TryGetValue(key, out var known) && DateTime.UtcNow - known.At < TimeSpan.FromSeconds(5))
            return known.Wait;

        bool Fits(long h) => (from <= to ? HourOfDay(h) >= from && HourOfDay(h) <= to : HourOfDay(h) >= from || HourOfDay(h) <= to)
            && (weathers.Length == 0 || weathers.Contains(Weather(h, territory, data)));

        TimeSpan? wait = null;
        for (var h = now; h < now + (24 * 96); h++)
        {
            if (!Fits(h))
                continue;

            wait = h == now ? TimeSpan.Zero : TimeSpan.FromSeconds((h * Hour) - real);
            break;
        }

        windows[key] = (DateTime.UtcNow, wait);
        return wait;
    }

    /// <summary>"now", or how long until it, for a mark that waits on time, weather or moon. Empty for the rest.</summary>
    public static string Note(uint nameId, uint territory, IDataManager data)
    {
        var english = data.GetExcelSheet<BNpcName>(ClientLanguage.English).GetRowOrDefault(nameId)?.Singular.ExtractText() ?? string.Empty;
        if (cache.TryGetValue((territory, english), out var known) && DateTime.UtcNow - known.At < TimeSpan.FromSeconds(10))
            return known.Note;

        bool Rain(long h) => Weather(h, territory, data) is "Rain" or "Showers";
        Func<long, bool>? when = english.ToLowerInvariant() switch
        {
            "croakadile" => FullMoon,
            "mindflayer" => h => NewMoon(h) && HourOfDay(h) == 0,
            "okina" => h => FullMoon(h) && HourOfDay(h) >= 12,
            "kirlirger the abhorrent" => h => NewMoon(h) && Weather(h, territory, data) == "Fog",
            "laideronnette" => h => Rain(h) && Rain(h - 8),
            "burfurlur the canny" => h => HourOfDay(h) is >= 6 and < 18 && Weather(h, territory, data) is "Clear Skies" or "Fair Skies",
            "croque-mitaine" => h => HourOfDay(h) is >= 19 and < 22,
            "bonnacon" => h => HourOfDay(h) is >= 8 and < 11,
            "thousand-cast theda" => h => HourOfDay(h) is >= 17 and < 21,
            _ => null,
        };

        var note = string.Empty;
        if (when != null)
        {
            var real = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var now = real / Hour;
            var ahead = Enumerable.Range(0, 24 * 96).Select(i => now + i).Where(when).Select(h => (long?)h).FirstOrDefault();
            if (ahead == now)
                note = "conditions right now";
            else if (ahead is { } next)
            {
                var wait = TimeSpan.FromSeconds((next * Hour) - real);
                note = wait.TotalHours >= 1 ? $"next in {(int)wait.TotalHours} h {wait.Minutes:00}" : $"next in {Math.Max(wait.Minutes, 1)} min";
            }
        }

        cache[(territory, english)] = (DateTime.UtcNow, note);
        return note;
    }
}
