using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;

namespace MapSidebar;

/// <summary>
/// The icons a mark can have instead of a dot, saved as text: "fa:" and a symbol's number, "game:" and a game icon
/// id, "file:" and the name of an image in the icons folder, or "text:" and a letter. "dot" is a plain dot.
/// </summary>
public static class Icons
{
    public static string Folder => Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "icons");

    private static bool TryTexture(string icon, out ImTextureID handle)
    {
        handle = default;
        ISharedImmediateTexture? texture = null;
        if (icon.StartsWith("game:") && uint.TryParse(icon[5..], out var id))
            Plugin.Textures.TryGetFromGameIcon(new GameIconLookup(id), out texture);
        else if (icon.StartsWith("file:"))
        {
            var path = Path.Combine(Folder, Path.GetFileName(icon[5..]));
            if (File.Exists(path))
                texture = Plugin.Textures.GetFromFile(path);
        }

        if (texture == null || !texture.TryGetWrap(out var wrap, out _))
            return false;

        handle = wrap.Handle;
        return true;
    }

    /// <summary>The icon a mark has until another is picked for it.</summary>
    public static string Default(EntityCategory category, string rank) => category switch
    {
        EntityCategory.Repair => Symbol(FontAwesomeIcon.Hammer),
        EntityCategory.Npc or EntityCategory.Vendor or EntityCategory.CardPlayer => Symbol(FontAwesomeIcon.MapMarkerAlt),
        EntityCategory.Monster => Symbol(FontAwesomeIcon.KiwiBird),
        EntityCategory.HuntMark => rank.Length > 0 ? $"text:{rank}" : Symbol(FontAwesomeIcon.Skull),
        EntityCategory.Fate => "text:F",
        EntityCategory.AetherCurrent => Symbol(FontAwesomeIcon.Hurricane),
        EntityCategory.Mining => Symbol(FontAwesomeIcon.Mountain),
        EntityCategory.Botany => Symbol(FontAwesomeIcon.Leaf),
        EntityCategory.Fishing => Symbol(FontAwesomeIcon.Fish),
        _ => string.Empty,
    };

    private static string Symbol(FontAwesomeIcon icon) => $"fa:{(int)icon}";

    /// <summary>A floating crystal in a gold ring, and the bare crystal for aethernet shards.</summary>
    public const string Aetheryte = "shape:aetheryte";
    public const string Shard = "shape:shard";

    /// <summary>The ringed crystal all in one colour, for the list's row.</summary>
    public static void RowCrystal(ImDrawListPtr list, Vector2 at, float half, uint tint) =>
        Crystal(list, at, half, tint, true, tint);

    // Drawn on a 32 by 32 grid with the middle at 16, 16.5.
    private static void Crystal(ImDrawListPtr list, Vector2 at, float half, uint tint, bool ringed, uint ring = 0)
    {
        Vector2 P(float x, float y) => at + (new Vector2(x - 16f, y - 16.5f) * (half / 14f));

        var alpha = tint & 0xFF000000u;
        var line = (ImGui.GetColorU32(new Vector4(0.05f, 0.23f, 0.32f, 1f)) & 0x00FFFFFFu) | alpha;
        var gold = (ImGui.GetColorU32(new Vector4(0.95f, 0.79f, 0.42f, 1f)) & 0x00FFFFFFu) | alpha;
        var wide = Math.Max(half * 0.1f, 1f);

        list.AddQuadFilled(P(16, 3), P(23, 13), P(16, 24), P(9, 13), tint);
        list.AddQuad(P(16, 3), P(23, 13), P(16, 24), P(9, 13), line, wide);
        list.AddQuadFilled(P(16, 26), P(19, 29), P(16, 31), P(13, 29), tint);
        if (!ringed)
            return;

        const int Steps = 24;
        for (var i = 0; i <= Steps; i++)
        {
            var angle = MathF.PI * 2f * i / Steps;
            list.PathLineTo(P(16f + (13f * MathF.Cos(angle)), 15f + (5f * MathF.Sin(angle))));
        }

        list.PathStroke(ring == 0 ? gold : ring, ImDrawFlags.None, Math.Max(half * 0.14f, 1.4f));
    }

    /// <summary>Whether something other than a dot is drawn for it.</summary>
    public static bool IsPicture(string icon) => icon.Length > 0 && icon != "dot";

    /// <summary>A list's icon: the one you chose, or else its usual symbol.</summary>
    public static void SectionIcon(ImDrawListPtr list, Vector2 at, float line, string? own, FontAwesomeIcon usual, uint tint)
    {
        if (own != null && Draw(list, at, line * 0.55f, own, tint, 0, 0f))
            return;

        // Crystals & Currents gets the ringed crystal the map uses, rather than a symbol from the icon font.
        if (usual == FontAwesomeIcon.Gem)
        {
            RowCrystal(list, at, line * 0.6f, tint);
            return;
        }

        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
        {
            var text = usual.ToIconString();
            list.AddText(at - (ImGui.CalcTextSize(text) / 2f), tint, text);
        }
    }

    /// <summary>Draws the icon centred on a spot. False when there is none to draw, so a dot is drawn instead.</summary>
    public static bool Draw(ImDrawListPtr drawList, Vector2 at, float half, string icon, uint tint, uint edge, float border)
    {
        if (!IsPicture(icon))
            return false;

        if (icon.StartsWith("shape:"))
        {
            Crystal(drawList, at, half, tint, icon == Aetheryte);
            return true;
        }

        // A boss FATE: its letter, outlined in colours that go round it.
        if (icon.StartsWith("rainbow:"))
        {
            var letter = icon[8..];
            var face = ImGui.GetFont();
            var tall = half * 2f;
            var corner = at - (ImGui.CalcTextSize(letter) * (tall / ImGui.GetFontSize()) / 2f);
            var stroke = Math.Max(half * 0.2f, 1.8f);
            var turn = (float)(ImGui.GetTime() * 0.05 % 1.0);
            const int Steps = 16;
            for (var i = 0; i < Steps; i++)
            {
                var angle = MathF.PI * 2f * i / Steps;
                float r = 0f, g = 0f, b = 0f;
                ImGui.ColorConvertHSVtoRGB((turn + ((float)i / Steps)) % 1f, 0.85f, 1f, ref r, ref g, ref b);
                drawList.AddText(face, tall, corner + (new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * stroke),
                    ImGui.GetColorU32(new Vector4(r, g, b, 1f)), letter);
            }

            drawList.AddText(face, tall, corner, tint, letter);
            return true;
        }

        if (icon.StartsWith("text:"))
        {
            var letters = icon[5..];
            var lettering = ImGui.GetFont();
            var height = half * 2f;
            var corner = at - (ImGui.CalcTextSize(letters) * (height / ImGui.GetFontSize()) / 2f);
            // Always edged, so a letter reads on the pale map.
            var outline = border > 0f ? edge : ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 1f));
            var wide = Math.Max(border, 1.5f);
            for (var x = -1; x <= 1; x++)
            {
                for (var y = -1; y <= 1; y++)
                {
                    if (x != 0 || y != 0)
                        drawList.AddText(lettering, height, corner + (new Vector2(x, y) * wide), outline, letters);
                }
            }

            drawList.AddText(lettering, height, corner, tint, letters);
            return true;
        }

        if (icon.StartsWith("fa:") && int.TryParse(icon[3..], out var symbol))
        {
            var glyph = ((FontAwesomeIcon)symbol).ToIconString();
            var font = UiBuilder.IconFont;
            var size = half * 2f;
            ImGui.PushFont(font);
            var measured = ImGui.CalcTextSize(glyph) * (size / ImGui.GetFontSize());
            ImGui.PopFont();
            var from = at - (measured / 2f);
            if (border > 0f)
            {
                for (var x = -1; x <= 1; x++)
                {
                    for (var y = -1; y <= 1; y++)
                    {
                        if (x != 0 || y != 0)
                            drawList.AddText(font, size, from + (new Vector2(x, y) * border), edge, glyph);
                    }
                }
            }

            drawList.AddText(font, size, from, tint, glyph);
            return true;
        }

        if (!TryTexture(icon, out var handle))
            return false;

        // Pictures keep their own colours, but fade with the tint.
        drawList.AddImage(handle, at - new Vector2(half), at + new Vector2(half), Vector2.Zero, Vector2.One,
            ImGui.GetColorU32(new Vector4(1f, 1f, 1f, (tint >> 24) / 255f)));
        return true;
    }

    // ---- The picker window

    private static List<string> targets = new();
    private static string search = string.Empty;
    private static string addPath = string.Empty;
    private static string addStatus = string.Empty;
    private static int gameStart = 60000;
    private static int listedFrom = -1;
    private static List<uint> gameIds = new();
    private static int page;
    private static int tab;
    private static bool allSymbols;

    private static readonly FontAwesomeIcon[] Common =
    {
        FontAwesomeIcon.Star, FontAwesomeIcon.Heart, FontAwesomeIcon.Circle, FontAwesomeIcon.Square, FontAwesomeIcon.Gem,
        FontAwesomeIcon.Crown, FontAwesomeIcon.Flag, FontAwesomeIcon.MapMarkerAlt, FontAwesomeIcon.Crosshairs, FontAwesomeIcon.Bullseye,
        FontAwesomeIcon.KiwiBird, FontAwesomeIcon.Skull, FontAwesomeIcon.SkullCrossbones, FontAwesomeIcon.Paw, FontAwesomeIcon.Dragon, FontAwesomeIcon.Spider,
        FontAwesomeIcon.Bug, FontAwesomeIcon.Ghost, FontAwesomeIcon.Cat, FontAwesomeIcon.Dog, FontAwesomeIcon.Horse,
        FontAwesomeIcon.Crow, FontAwesomeIcon.Frog, FontAwesomeIcon.Fish, FontAwesomeIcon.Feather, FontAwesomeIcon.Bone,
        FontAwesomeIcon.Leaf, FontAwesomeIcon.Tree, FontAwesomeIcon.Seedling, FontAwesomeIcon.Mountain, FontAwesomeIcon.Fire,
        FontAwesomeIcon.Bolt, FontAwesomeIcon.Snowflake, FontAwesomeIcon.Moon, FontAwesomeIcon.Sun, FontAwesomeIcon.Hammer,
        FontAwesomeIcon.Coins, FontAwesomeIcon.ShoppingBag, FontAwesomeIcon.Key, FontAwesomeIcon.Bell, FontAwesomeIcon.Eye,
    };

    // Set while one icon is being chosen for something other than a mark.
    private static System.Action<string>? into;

    public static bool PickingFor => into != null && targets.Count > 0;

    /// <summary>Set when the list beside the map asked, so it draws the picker rather than Settings.</summary>
    public static bool FromList { get; private set; }

    public static void PickFor(string title, System.Action<string> chosen, bool fromList = false)
    {
        FromList = fromList;
        targets = new List<string> { title };
        into = chosen;
        tab = 1;
    }

    public static void Pick(IEnumerable<string> keys, string current)
    {
        into = null;
        targets = keys.ToList();
        tab = current.StartsWith("fa:") ? 1 : current.StartsWith("game:") ? 2 : current.StartsWith("file:") ? 3 : 0;
    }

    /// <summary>Draws the picker while it is open. True when a choice was made and should be saved.</summary>
    public static bool DrawPicker(Configuration config, System.Func<List<string>, bool> style)
    {
        if (targets.Count == 0)
            return false;

        string? chosen = null;
        var open = true;
        using var theme = Theme.Scope();
        ImGui.SetNextWindowSize(new Vector2(330f, 440f) * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Edit Icon##MapMarkEditor", ref open))
        {
            using var plain = Fonts.Plain();
            ImGui.TextColored(Theme.AccentText, targets.Count == 1 ? targets[0].Split('|').ElementAtOrDefault(1) ?? targets[0] : $"{targets.Count} entries");
            // True while the icon's settings are showing.
            if (into != null || style(targets))
            {
                ImGui.Separator();
                foreach (var (name, index) in new[] { ("Dot", 0), ("Symbols", 1), ("Game", 2), ("Mine", 3) })
                {
                    if (into != null && index == 0)
                        continue;

                    if (Theme.Button(name, on: tab == index))
                    {
                        tab = index;
                        // The dot needs no picking from a list.
                        if (index == 0)
                            chosen = string.Empty;
                    }

                    ImGui.SameLine();
                }

                ImGui.NewLine();
                if (tab != 0)
                {
                    // The icons scroll on their own, so the settings above stay in view.
                    if (ImGui.BeginChild("##icongrid", new Vector2(0f, Math.Max(ImGui.GetContentRegionAvail().Y, 150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale))))
                        chosen = (tab switch { 1 => DrawSymbols(), 2 => DrawGame(), _ => DrawFiles() }) ?? chosen;
                    ImGui.EndChild();
                }
            }
        }

        ImGui.End();

        if (into != null)
        {
            if (chosen != null)
                into(chosen);
            if (chosen != null || !open)
            {
                targets = new();
                into = null;
            }

            return chosen != null;
        }

        if (chosen != null)
        {
            foreach (var key in targets)
            {
                // Choosing the dot is remembered too, or the category's icon would come back.
                config.EntryIcons[key] = chosen.Length == 0 ? "dot" : chosen;
            }
        }

        if (!open)
            targets = new();
        return chosen != null;
    }

    // Puts the next button on the same line while it fits.
    private static void Wrap(float width)
    {
        ImGui.SameLine();
        if (ImGui.GetContentRegionAvail().X < width)
            ImGui.NewLine();
    }

    private static string? DrawSymbols()
    {
        string? chosen = null;
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputTextWithHint("##symbolsearch", "Search: star, skull, paw, fish...", ref search, 64))
            page = 0;
        if (Theme.ClearBox(ref search))
            page = 0;

        if (search.Length == 0 && Theme.Button(allSymbols ? "Show common" : "Show all"))
        {
            allSymbols = !allSymbols;
            page = 0;
        }

        // A short list of likely choices first; a search always looks through everything.
        var all = search.Length == 0 && !allSymbols
            ? Common.ToList()
            : Enum.GetValues<FontAwesomeIcon>().Distinct()
                .Where(i => i != FontAwesomeIcon.None && i.ToString().Contains(search, StringComparison.OrdinalIgnoreCase))
                .ToList();
        const int PerPage = 120;
        var pages = Math.Max(1, (all.Count + PerPage - 1) / PerPage);
        page = Math.Clamp(page, 0, pages - 1);
        if (pages > 1)
        {
            if (Chevrons.ArrowButton("##prevsymbols", ImGuiDir.Left))
                page--;
            ImGui.SameLine();
            if (Chevrons.ArrowButton("##nextsymbols", ImGuiDir.Right))
                page++;
            ImGui.SameLine();
            ImGui.TextColored(Theme.Muted, $"Page {page + 1} of {pages}");
        }

        var size = new Vector2(ImGui.GetFrameHeight() * 1.4f);
        foreach (var icon in all.Skip(Math.Clamp(page, 0, pages - 1) * PerPage).Take(PerPage))
        {
            ImGui.PushFont(UiBuilder.IconFont);
            var clicked = Theme.Button($"{icon.ToIconString()}##{(int)icon}", size);
            ImGui.PopFont();
            if (clicked)
                chosen = $"fa:{(int)icon}";
            if (ImGui.IsItemHovered())
                Hint.Text(icon.ToString());
            Wrap(size.X);
        }

        ImGui.NewLine();
        return chosen;
    }

    private static string? DrawGame()
    {
        string? chosen = null;
        foreach (var (name, start) in new[] { ("Map markers", 60000), ("Jobs", 62000), ("Macro icons", 66000), ("Items", 20000) })
        {
            if (Theme.Button(name, on: gameStart == start))
                gameStart = start;
            Wrap(90f);
        }

        ImGui.NewLine();
        ImGui.SetNextItemWidth(120f);
        ImGui.InputInt("From icon id", ref gameStart, 100);
        gameStart = Math.Clamp(gameStart, 0, 250000);
        if (gameStart != listedFrom)
        {
            listedFrom = gameStart;
            gameIds = new();
            // Ids have gaps: take the next 80 that exist.
            for (var id = (uint)gameStart; id < gameStart + 2000 && gameIds.Count < 80; id++)
            {
                if (Plugin.Textures.TryGetFromGameIcon(new GameIconLookup(id), out _))
                    gameIds.Add(id);
            }
        }

        if (gameIds.Count > 0 && Theme.Button("Next icons"))
            gameStart = (int)gameIds[^1] + 1;

        var size = new Vector2(36f) * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        foreach (var id in gameIds)
        {
            chosen = ImageChoice($"game:{id}", size, $"Icon {id}") ?? chosen;
            Wrap(size.X);
        }

        ImGui.NewLine();
        return chosen;
    }

    private static string? DrawFiles()
    {
        string? chosen = null;
        Theme.Wrapped("Put .png or .jpg images in the icons folder, or add one by its full path.", Theme.Muted);
        ImGui.SetNextItemWidth(-60f);
        ImGui.InputTextWithHint("##addpath", "C:\\path\\to\\image.png", ref addPath, 400);
        ImGui.SameLine();
        if (Theme.Button("Add"))
            addStatus = AddImage(addPath.Trim().Trim('"'));
        if (addStatus.Length > 0)
            Theme.Wrapped(addStatus, Theme.Text);

        Directory.CreateDirectory(Folder);
        if (Theme.Button("Open icons folder"))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Folder) { UseShellExecute = true });

        var size = new Vector2(40f) * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        foreach (var path in Directory.EnumerateFiles(Folder).Where(IsImage))
        {
            var name = Path.GetFileName(path);
            chosen = ImageChoice($"file:{name}", size, name) ?? chosen;
            Wrap(size.X);
        }

        ImGui.NewLine();
        return chosen;
    }

    private static bool IsImage(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    private static string AddImage(string path)
    {
        if (!File.Exists(path) || !IsImage(path))
            return "That isn't a .png or .jpg file.";

        try
        {
            Directory.CreateDirectory(Folder);
            File.Copy(path, Path.Combine(Folder, Path.GetFileName(path)), true);
            return "Added.";
        }
        catch (Exception ex)
        {
            return "Couldn't copy it: " + ex.Message;
        }
    }

    private static string? ImageChoice(string icon, Vector2 size, string tooltip)
    {
        if (!TryTexture(icon, out var handle))
        {
            ImGui.Dummy(size);
            return null;
        }

        ImGui.Image(handle, size);
        var clicked = ImGui.IsItemClicked();
        if (ImGui.IsItemHovered())
            Hint.Text(tooltip);
        return clicked ? icon : null;
    }
}
