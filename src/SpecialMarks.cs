using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>
/// What each S rank needs before it appears, and how long it takes to come back, from the Console Games Wiki's Elite
/// Marks page. Names are the English ones; FATE conditions are in <see cref="MarkFates"/>.
/// </summary>
public static class SpecialMarks
{
    public enum Work { None, Kill, Gather, Fish, Walk }

    /// <summary>What to do for one mark. <paramref name="Targets"/> are monster or item names, in English.</summary>
    public sealed record Mark(string Condition, Work Work, string[] Targets, int Count, int From, int To);

    private static Mark Do(string condition, int from = 84, int to = 132) => new(condition, Work.None, Array.Empty<string>(), 0, from, to);

    private static Mark Kill(string condition, int count, int from, int to, params string[] names) => new(condition, Work.Kill, names, count, from, to);

    private static Mark Gather(string condition, int count, int from, int to, params string[] items) => new(condition, Work.Gather, items, count, from, to);

    private static Mark Walk(string condition, int from, int to, string minion = "") =>
        new(condition, Work.Walk, minion.Length > 0 ? new[] { minion } : Array.Empty<string>(), 0, from, to);

    private static Mark Fish(string condition, string item, int from, int to) => new(condition, Work.Fish, new[] { item }, 1, from, to);

    private static readonly Dictionary<string, Mark> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        // A Realm Reborn
        ["Croque-mitaine"] = Gather("Mine Grade 3 La Noscean Topsoil (node up 7pm-10pm ET)", 50, 65, 75, "Grade 3 La Noscean Topsoil"),
        ["Croakadile"] = Walk("Walk its spawn points during a full moon", 50, 50),
        ["Bonnacon"] = Gather("Harvest La Noscean Leek (node up 8am-11am ET)", 50, 65, 75, "La Noscean Leek"),
        ["the Garlok"] = Do("Comes on its own timer; rain holds it back 3 h 20", 42, 48),
        ["Nandi"] = Walk("Walk its spawn points with a minion out", 47, 53),
        ["Chernobog"] = Do("A player dying in the zone", 65, 71),
        ["Brontes"] = Do("Eat food at its spawn points", 66, 78),
        ["Zona Seeker"] = Fish("Catch a Glimmerscale", "Glimmerscale", 57, 63),
        ["Lampalagua"] = Do("Start battle levequests in the zone", 66, 78),
        ["Nunyunuwi"] = Do("No FATE in the zone may fail for an hour", 44, 54),
        ["Minhocao"] = Kill("Kill 100 Earth Sprites", 100, 57, 63, "earth sprite"),
        ["Laideronnette"] = Do("Six minutes into a second rain period in a row", 42, 48),
        ["Mindflayer"] = Walk("Walk its spawn points at 00:00 on a new moon", 50, 50),
        ["Wulgaru"] = Do("Start battle levequests in the zone", 66, 78),
        ["Thousand-cast Theda"] = Fish("Catch a Judgeray, 5pm-9pm ET, with a Wildfowl Fly at Fallgourd Float", "Judgeray", 57, 63),
        ["Safat"] = Do("Fall to 1 HP, or die, in the zone", 60, 84),
        ["Agrippa the Mighty"] = Do("Open a treasure map coffer in Mor Dhona", 60, 84),
        // Heavensward
        ["Kaiser Behemoth"] = Walk("Fly over its spawn points with the Behemoth Heir minion", 84, 132, "Behemoth Heir"),
        ["Senmurv"] = Do("Complete Cerf's Up five times in a row"),
        ["Gandarewa"] = Gather("Gather Seventh Heaven or Aurum Regis Ore", 50, 84, 132, "Seventh Heaven", "Aurum Regis Ore"),
        ["Bird of Paradise"] = Do("A Squonk's Chirp attack may bring it out"),
        ["the Pale Rider"] = Do("Open Timeworn Wyvernskin Map coffers"),
        ["Leucrotta"] = Kill("Kill 50 each of Allagan Chimera, Meracydian Vouivre and Lesser Hydra", 50, 84, 132,
            "Allagan chimera", "Meracydian vouivre", "lesser hydra"),
        // Stormblood
        ["Udumbara"] = Kill("Kill 100 Leshy and 100 Diakka", 100, 84, 132, "leshy", "diakka"),
        ["Gamma"] = Walk("Fly over its spawn points with the Toy Alexander minion", 84, 132, "Toy Alexander"),
        ["Okina"] = Kill("Kill 100 Yumemi and 100 Naked Yumemi; comes at a full moon from noon", 100, 84, 132, "yumemi", "naked yumemi"),
        ["Orghana"] = Do("Complete Not Just a Tribute, then fly over its spawn points"),
        ["Salt and Light"] = Do("Discard items fifty times in the zone"),
        // Shadowbringers
        ["Tyger"] = Do("Discard a Rail Tenderloin"),
        ["Aglaope"] = Walk("Cross its spawn points with the Scarlet Peacock minion", 84, 132, "Scarlet Peacock"),
        ["Forgiven Pedantry"] = Gather("Gather 50 Dwarven Cotton Bolls", 50, 84, 132, "Dwarven Cotton Boll"),
        ["Tarchia"] = Do("Cast Self-destruct at its spawn points"),
        ["Ixtab"] = Kill("Kill 100 each of Cracked Ronkan Doll, Thorn and Vessel", 100, 84, 132,
            "cracked Ronkan doll", "cracked Ronkan thorn", "cracked Ronkan vessel"),
        ["Gunitt"] = Do("Lead a Clionid to three Deep-sea Leeches"),
        // Endwalker
        ["Burfurlur the Canny"] = Walk("Tiny Troll minion at its spawn points, fair daytime weather", 84, 132, "Tiny Troll"),
        ["Sphatika"] = Kill("Kill 100 each of Vajralangula, Pisaca and Asvattha", 100, 84, 132, "vajralangula", "pisaca", "asvattha"),
        ["Armstrong"] = Do("Die at its spawn points wearing the Mended Imperial helm and robe"),
        ["Ruminator"] = Kill("Kill 100 each of Thinker, Weeper and Wanderer", 100, 84, 132, "thinker", "weeper", "wanderer"),
        ["Ophioneus"] = Do("Discard a stack of five Eggs of Elpis"),
        ["Narrow-rift"] = Do("Ten players with Wee Ea minions on a spawn point"),
        // Dawntrail
        ["Ihnuxokiy"] = Walk("Use the Morpho minion at its spawn points", 84, 132, "Morpho"),
        ["Kirlirger the Abhorrent"] = Do("Stand on a spawn point in fog on a new moon"),
        ["Neyoozoteel"] = Do("Discard a stack of 50 or more Fish Meal"),
        ["Sansheya"] = Do("Complete You Are What You Drink three times in a row"),
        ["Atticus the Primogenitor"] = Do("Craft a high-quality Rroneek Steak"),
        ["the Forecaster"] = Do("Cast Northerlies at its spawn points"),
    };

    private static readonly Dictionary<uint, Mark?> found = new();

    /// <summary>The mark with this name id, or null when it isn't an S rank in the list.</summary>
    public static Mark? For(uint nameId, IDataManager data)
    {
        if (found.TryGetValue(nameId, out var mark))
            return mark;

        var english = data.GetExcelSheet<BNpcName>(ClientLanguage.English).GetRowOrDefault(nameId)?.Singular.ExtractText() ?? string.Empty;
        return found[nameId] = Known.TryGetValue(english, out var known) || Known.TryGetValue("the " + english, out known) ? known : null;
    }

    /// <summary>The ids of the monsters a kill condition asks for.</summary>
    public static HashSet<uint> Monsters(Mark mark, IDataManager data) => data.GetExcelSheet<BNpcName>(ClientLanguage.English)
        .Where(n => mark.Targets.Contains(n.Singular.ExtractText(), StringComparer.OrdinalIgnoreCase)).Select(n => n.RowId).ToHashSet();

    /// <summary>The ids of the items a gathering or fishing condition asks for.</summary>
    public static HashSet<uint> Items(Mark mark, IDataManager data) => data.GetExcelSheet<Item>(ClientLanguage.English)
        .Where(i => mark.Targets.Contains(i.Name.ExtractText(), StringComparer.OrdinalIgnoreCase)).Select(i => i.RowId).ToHashSet();
}
