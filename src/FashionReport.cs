using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace MapSidebar;

/// <summary>
/// The weekly Fashion Report: each item with its score (0-100). The player can paste it into the settings,
/// one item per line, e.g. "Item Name - 100". Lines without a score (headings, notes) are ignored.
/// </summary>
public static class FashionReport
{
    /// <summary>One item in the report, resolved to its item id.</summary>
    public sealed record Entry(uint ItemId, string Name, int Score);

    /// <summary>The scores the tab can buy in one go (one button each).</summary>
    public static readonly int[] BuyScores = { 100, 80 };

    // "Name - 100", "Name: 80", "- Name (100)", "1. Name | 100", "Name 100 pts", "Name 100 score".
    // The name is everything before the score; an optional bullet or number in front is dropped.
    private static readonly Regex LineShape = new(
        @"^\s*(?:[-*•]+\s+|\d+[.)]\s+)?(?<name>.*?\S)(?:\s*[-–—:|(\[]+\s*|\s+)(?<score>\d{1,3})\s*(?:pts?|points?|score)?\s*[)\]]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Reads a pasted report. <paramref name="itemIdByName"/> returns 0 for a name that isn't an item; those names
    /// come back in <c>Unknown</c> so the player can fix the spelling.
    /// </summary>
    public static (List<Entry> Entries, List<string> Unknown) Parse(string text, Func<string, uint> itemIdByName)
    {
        var entries = new List<Entry>();
        var unknown = new List<string>();
        var seen = new HashSet<uint>();
        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            var m = LineShape.Match(line);
            if (!m.Success || !int.TryParse(m.Groups["score"].Value, out var score) || score > 100)
                continue;
            var name = m.Groups["name"].Value.Trim().Trim('*', '_', '`', '"', '\'', '“', '”', '‘', '’').Trim();
            if (name.Length == 0)
                continue;
            var id = itemIdByName(name);
            if (id == 0)
            {
                unknown.Add(name);
                continue;
            }
            // An item listed twice keeps its first score.
            if (seen.Add(id))
                entries.Add(new Entry(id, name, score));
        }
        return (entries, unknown);
    }

    // ---------------------------------------------------------------- judging window

    /// <summary>
    /// Judging is open from Friday 9 a.m. until the following Tuesday 9 a.m. (the game's "Earth time"; taken here as 08:00 UTC,
    /// which is 9 a.m. in Central Europe in winter). Returns whether it's open now, how long until it closes (open) or
    /// opens (closed), and the time of that change.
    /// </summary>
    public static (bool Open, TimeSpan Left, DateTime ChangeUtc) Judging(DateTime utcNow)
    {
        var sinceFriday = ((int)utcNow.DayOfWeek - (int)DayOfWeek.Friday + 7) % 7;
        var opened = utcNow.Date.AddDays(-sinceFriday).AddHours(8);
        if (opened > utcNow)
            opened = opened.AddDays(-7);
        var closes = opened.AddDays(4);
        if (utcNow < closes)
            return (true, closes - utcNow, closes);
        var next = opened.AddDays(7);
        return (false, next - utcNow, next);
    }

    /// <summary>When the latest judging window opened (Friday 08:00 UTC): a "done" tick from before it belongs to an older week.</summary>
    public static DateTime WindowStart(DateTime utcNow)
    {
        var sinceFriday = ((int)utcNow.DayOfWeek - (int)DayOfWeek.Friday + 7) % 7;
        var opened = utcNow.Date.AddDays(-sinceFriday).AddHours(8);
        return opened > utcNow ? opened.AddDays(-7) : opened;
    }

    // ---------------------------------------------------------------- fashionreportxiv.com feed

    /// <summary>The community site's own data feed (the one its web page reads): this week's report and its Easy 100 / Easy 80 items.</summary>
    public const string FeedUrl = "https://www.fashionreportxiv.com/api/report-state";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WillOLantern");
        return http;
    }

    /// <summary>
    /// What the site says about the current report. A tier's items only count once the site marks them fresh (updated
    /// for this week); until then they're last week's.
    /// </summary>
    public sealed record Feed(string Week, string Title, bool Fresh100, bool Fresh80, List<string> Easy100, List<string> Easy80, List<HintList> Hints, List<Box> Boxes);

    /// <summary>One row of a box on the site: an item (or a dye) and the slot it goes in.</summary>
    public sealed class BoxRow
    {
        public string Slot { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Dye { get; set; }
    }

    /// <summary>
    /// A box like the site's: "Easy 100" (gear and dyes worth 100), "Easy 80", or "Dyes" (the week's hint dyes; Score 0).
    /// </summary>
    public sealed class Box
    {
        public string Key { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Note { get; set; } = string.Empty;
        public int Score { get; set; }
        public List<BoxRow> Rows { get; set; } = new();
    }

    private static readonly string[] SlotOrder = { "weapon", "head", "body", "hands", "legs", "feet", "ears", "neck", "wrists", "ring" };

    private static int SlotRank(string slot)
    {
        var i = Array.IndexOf(SlotOrder, slot.ToLowerInvariant());
        return i < 0 ? 99 : i;
    }

    private static string DyeName(string name)
        => name.EndsWith(" Dye", StringComparison.OrdinalIgnoreCase) ? name : name + " Dye";

    /// <summary>One of the week's four hints (like "Ronkan Robes" for the body slot) and every item that satisfies it.</summary>
    public sealed class HintList
    {
        public string Hint { get; set; } = string.Empty;
        public string Slot { get; set; } = string.Empty;
        public List<string> Items { get; set; } = new();
    }

    /// <summary>Reads the site's feed. Returns null when it can't be reached or isn't in the shape expected.</summary>
    public static async Task<Feed?> FetchAsync()
    {
        try
        {
            using var stream = await Http.GetStreamAsync(FeedUrl).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            var root = doc.RootElement;
            var last = root.GetProperty("lastOptions");
            static string Text(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString() ?? string.Empty : e.GetRawText();
            List<string> Names(string tier)
            {
                var names = new List<string>();
                if (root.TryGetProperty(tier, out var t) && t.TryGetProperty("itemPairs", out var pairs) && pairs.ValueKind == JsonValueKind.Array)
                    foreach (var pair in pairs.EnumerateArray())
                        if (pair.TryGetProperty("name", out var n) && Text(n) is { Length: > 0 } name)
                            names.Add(name);
                return names;
            }
            var hints = new List<HintList>();
            if (last.TryGetProperty("hints", out var hintArray) && hintArray.ValueKind == JsonValueKind.Array)
                foreach (var h in hintArray.EnumerateArray())
                {
                    var hint = h.TryGetProperty("hint", out var hv) ? Text(hv) : string.Empty;
                    var slot = h.TryGetProperty("slot", out var sv) ? Text(sv) : string.Empty;
                    if (hint.Length == 0 || slot.Length == 0)
                        continue;
                    var list = await FetchHintAsync(hint, slot).ConfigureAwait(false);
                    if (list != null)
                        hints.Add(list);
                }
            bool Flag(string key) => root.TryGetProperty(key, out var f) && f.ValueKind == JsonValueKind.True;

            // The site's boxes, in its order: Easy 100 and Easy 80 (gear and dyes, by slot), then the week's hint dyes.
            // A tier only counts once the site marks it fresh.
            Box? Tier(string tier, string title, string note, int score, bool fresh)
            {
                if (!fresh || !root.TryGetProperty(tier, out var t))
                    return null;
                var rows = new List<BoxRow>();
                if (t.TryGetProperty("itemPairs", out var pairs) && pairs.ValueKind == JsonValueKind.Array)
                    foreach (var pair in pairs.EnumerateArray())
                        if (pair.TryGetProperty("name", out var n) && Text(n) is { Length: > 0 } name)
                            rows.Add(new BoxRow { Slot = pair.TryGetProperty("slot", out var sl) ? Text(sl) : string.Empty, Name = name });
                if (t.TryGetProperty("dyes", out var dyes) && dyes.ValueKind == JsonValueKind.Object)
                    foreach (var d in dyes.EnumerateObject())
                        if (d.Value.ValueKind == JsonValueKind.String && d.Value.GetString() is { Length: > 0 } dn)
                            rows.Add(new BoxRow { Slot = d.Name, Name = DyeName(dn), Dye = true });
                var ordered = rows.Select((r, i) => (r, i)).OrderBy(x => SlotRank(x.r.Slot)).ThenBy(x => x.r.Dye ? 1 : 0).ThenBy(x => x.i)
                    .Select(x => x.r).ToList();
                return ordered.Count == 0 ? null : new Box { Key = tier, Title = title, Note = note, Score = score, Rows = ordered };
            }
            var boxes = new List<Box>();
            if (Tier("easy100", "Easy 100", "60,000 MGP & \u201cFashion Leader\u201d Title", 100, Flag("easy100Fresh")) is { } b100)
                boxes.Add(b100);
            if (Tier("easy80", "Easy 80", "60,000 MGP", 80, Flag("easy80Fresh")) is { } b80)
                boxes.Add(b80);
            if (Flag("dyesFresh") && root.TryGetProperty("dyeData", out var dyeData) && dyeData.ValueKind == JsonValueKind.Object)
            {
                var rows = new List<BoxRow>();
                foreach (var d in dyeData.EnumerateObject())
                    if (d.Value.ValueKind == JsonValueKind.Object && d.Value.TryGetProperty("plus2", out var p2) && Text(p2) is { Length: > 0 } dn)
                        rows.Add(new BoxRow { Slot = d.Name, Name = DyeName(dn), Dye = true });
                rows = rows.OrderBy(r => SlotRank(r.Slot)).ToList();
                if (rows.Count > 0)
                    boxes.Add(new Box { Key = "dyes", Title = "Dyes", Note = "This week's dyes for the hints", Score = 0, Rows = rows });
            }
            return new Feed(
                last.TryGetProperty("week", out var w) ? Text(w) : string.Empty,
                last.TryGetProperty("reportTitle", out var title) ? Text(title) : string.Empty,
                Flag("easy100Fresh"), Flag("easy80Fresh"), Names("easy100"), Names("easy80"), hints, boxes);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Every item the site lists for one hint, or null when it has none.</summary>
    private static async Task<HintList?> FetchHintAsync(string hint, string slot)
    {
        try
        {
            var url = $"https://www.fashionreportxiv.com/api/hint?hint={Uri.EscapeDataString(hint)}&slot={Uri.EscapeDataString(slot)}";
            using var stream = await Http.GetStreamAsync(url).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return null;
            var list = new HintList { Hint = hint, Slot = slot };
            foreach (var item in items.EnumerateArray())
                if (item.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } name)
                    list.Items.Add(name);
            return list.Items.Count > 0 ? list : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The feed's fresh tiers as report lines ("Name - 100"), the same text the paste box takes.</summary>
    public static string ToText(Feed feed)
    {
        var lines = new List<string>();
        // Gear and dyes alike: both are items with a score.
        foreach (var box in feed.Boxes.Where(b => b.Score > 0))
            lines.AddRange(box.Rows.Select(r => $"{r.Name} - {box.Score}"));
        return string.Join("\n", lines);
    }
}
