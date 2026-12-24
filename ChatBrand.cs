using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace MapSidebar;

/// <summary>Chat lines with the plugin's name in front, its "o" pink like the title.</summary>
internal static class ChatBrand
{
    private static ushort? pink;

    /// <summary>Set at load: the game's chat colour closest to the website pink, as Will-o-Patchwisp picks it.</summary>
    public static IDataManager? Data { get; set; }

    public static void Say(this IChatGui chat, string message) => chat.Print(new SeStringBuilder()
        .AddText("[Will-")
        .AddUiForeground("o", Pink())
        .AddText($"-Lantern] {message}")
        .Build());

    private static ushort Pink()
    {
        if (pink is { } known)
            return known;

        ushort best = 0;
        var closest = double.MaxValue;
        foreach (var row in Data!.GetExcelSheet<UIColor>())
        {
            var c = row.Dark; // 0xRRGGBBAA
            if (c == 0 || row.RowId > ushort.MaxValue)
                continue;

            double r = (c >> 24) & 0xFF, g = (c >> 16) & 0xFF, b = (c >> 8) & 0xFF;
            var off = ((r - 255) * (r - 255)) + ((g - 126) * (g - 126)) + ((b - 182) * (b - 182));
            if (off < closest)
                (closest, best) = (off, (ushort)row.RowId);
        }

        pink = best;
        return best;
    }
}
