using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace MapSidebar;

/// <summary>
/// How each fish bites and when, copied from WahTools' fish list (Data/fish_info.json, embedded in the plugin).
/// </summary>
public static class FishTips
{
    public sealed record Tip(string Tug, string Hookset, uint Bait, uint Mooch, string[] Window, uint[] Weather, uint[] WeatherBefore, int Intuition);

    private static Dictionary<uint, Tip>? tips;

    public static Tip? Of(uint fish)
    {
        tips ??= Load();
        return tips.GetValueOrDefault(fish);
    }

    private static Dictionary<uint, Tip> Load()
    {
        var result = new Dictionary<uint, Tip>();
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("fish_info.json");
        if (stream == null)
            return result;

        using var doc = JsonDocument.Parse(stream);
        foreach (var fish in doc.RootElement.EnumerateObject())
        {
            var e = fish.Value;
            string Text(string name) => e.TryGetProperty(name, out var value) ? value.GetString() ?? string.Empty : string.Empty;
            uint Number(string name) => e.TryGetProperty(name, out var value) ? value.GetUInt32() : 0;

            // The mooch chain lists the fish to use in order; the last one is what takes this fish.
            var mooch = 0u;
            if (e.TryGetProperty("mooch", out var chain))
            {
                foreach (var step in chain.EnumerateArray())
                    mooch = step.GetUInt32();
            }

            result[uint.Parse(fish.Name, CultureInfo.InvariantCulture)] = new Tip(Text("tug"), Text("hookset"), Number("bait"), mooch,
                List(e, "window", v => v.GetString() ?? string.Empty), List(e, "weather", v => v.GetUInt32()),
                List(e, "weatherBefore", v => v.GetUInt32()), (int)Number("intuition"));
        }

        return result;
    }

    private static T[] List<T>(JsonElement e, string name, System.Func<JsonElement, T> read)
    {
        var result = new List<T>();
        if (e.TryGetProperty(name, out var values))
        {
            foreach (var value in values.EnumerateArray())
                result.Add(read(value));
        }

        return result.ToArray();
    }
}
