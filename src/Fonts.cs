using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;

namespace MapSidebar;

/// <summary>The fonts you can pick, built at the size asked for and kept until the plugin unloads.</summary>
public static class Fonts
{
    // The number is what's saved, so it stays the same whatever else is added. 0 is Dalamud's usual font.
    private static readonly (int Id, string Name, GameFontFamily? Game, string File)[] All =
    {
        (0, "Usual", null, ""),
        (1, "Axis", GameFontFamily.Axis, ""),
        (2, "Jupiter", GameFontFamily.Jupiter, ""),
        (3, "Miedinger", GameFontFamily.MiedingerMid, ""),
        (10, "Nunito (Lantern's own)", null, "Nunito-Black.ttf"),
        (11, "Segoe UI", null, "segoeui.ttf"),
        (12, "Segoe Print", null, "segoepr.ttf"),
        (13, "Segoe Script", null, "segoesc.ttf"),
        (14, "Ink Free", null, "Inkfree.ttf"),
        (15, "Gabriola", null, "Gabriola.ttf"),
        (16, "Comic Sans", null, "comic.ttf"),
        (17, "Candara", null, "Candara.ttf"),
        (18, "Corbel", null, "corbel.ttf"),
        (19, "Calibri", null, "calibri.ttf"),
        (20, "Verdana", null, "verdana.ttf"),
        (21, "Tahoma", null, "tahoma.ttf"),
        (22, "Trebuchet", null, "trebuc.ttf"),
        (23, "Arial", null, "arial.ttf"),
        (24, "Bahnschrift", null, "bahnschrift.ttf"),
        (25, "Georgia", null, "georgia.ttf"),
        (26, "Palatino", null, "pala.ttf"),
        (27, "Constantia", null, "constan.ttf"),
        (28, "Cambria", null, "cambria.ttc"),
        (29, "Times New Roman", null, "times.ttf"),
        (30, "Impact", null, "impact.ttf"),
        (31, "Consolas", null, "consola.ttf"),
        (32, "Courier New", null, "cour.ttf"),
    };

    public const int Nunito = 10;

    private static readonly Dictionary<(int Font, int Pixels), IFontHandle> made = new();
    private static List<(int Id, string Name)>? offered;

    // Lantern's own font ships beside the plugin; the others are the ones Windows has.
    private static string PathOf(string file) => file.StartsWith("Nunito", StringComparison.Ordinal)
        ? Path.Combine(Plugin.PluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, file)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file);

    /// <summary>A drop-down of the fonts this computer has. True when another was picked.</summary>
    public static bool Combo(string label, ref int value, string firstName = "Usual")
    {
        offered ??= All.Where(f => f.File.Length == 0 || File.Exists(PathOf(f.File))).Select(f => (f.Id, f.Name)).ToList();
        var chosen = value;
        var shown = offered.FirstOrDefault(f => f.Id == chosen).Name;
        if (chosen == 0 || shown == null)
            shown = firstName;

        if (!Chevrons.BeginCombo(label, shown))
            return false;

        var changed = false;
        foreach (var (id, name) in offered)
        {
            if (ImGui.Selectable(id == 0 ? firstName : name, id == chosen))
            {
                value = id;
                changed = true;
            }
        }

        ImGui.EndCombo();
        return changed;
    }

    /// <summary>The font at a percentage of the usual size; null when that is just the usual font.</summary>
    public static IFontHandle? Get(int font, int percent = 100)
    {
        var entry = All.FirstOrDefault(f => f.Id == font);
        if (entry.Name == null)
            entry = All[0];
        if (entry.Id == 0 && percent == 100)
            return null;

        var builder = Plugin.PluginInterface.UiBuilder;
        var pixels = (int)Math.Round(builder.DefaultFontSpec.SizePx * percent / 100f);
        if (made.TryGetValue((entry.Id, pixels), out var known))
            return known;

        var path = entry.File.Length > 0 ? PathOf(entry.File) : string.Empty;
        return made[(entry.Id, pixels)] = entry.Game is { } game
            ? builder.FontAtlas.NewGameFontHandle(new GameFontStyle(game, pixels))
            : builder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
            {
                if (path.Length > 0 && File.Exists(path))
                    tk.AddFontFromFile(path, new SafeFontConfig { SizePx = pixels });
                else
                    tk.AddDalamudDefaultFont(pixels);
            }));
    }

    /// <summary>Uses the font until disposed; does nothing for the usual one or while it is still being built.</summary>
    public static IDisposable? Push(int font, int percent = 100) =>
        Get(font, percent) is { Available: true } handle ? handle.Push() : null;

    /// <summary>Back to the usual font for a menu or options window, whatever Lantern itself is in.</summary>
    // In a menu, let it go before EndPopup: ImGui checks the fonts are as it found them. Safe to dispose twice.
    public static IDisposable? Plain() =>
        Plugin.PluginInterface.UiBuilder.DefaultFontHandle is { Available: true } usual ? new Once(usual.Push()) : null;

    private sealed class Once(IDisposable inner) : IDisposable
    {
        private IDisposable? held = inner;

        public void Dispose()
        {
            held?.Dispose();
            held = null;
        }
    }

    public static void Clear()
    {
        foreach (var font in made.Values)
            font.Dispose();
        made.Clear();
        offered = null;
    }
}
