using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// The week's Fashion Report in the Toolbox: the site's lists, the reminder, and putting the gear on.
public sealed partial class MapSidebarWindow
{
    private Task<FashionReport.Feed?>? fashionFetch;
    private long fashionNextCheck = Environment.TickCount64 + 20_000;
    private long fashionNextSay = Environment.TickCount64 + 30_000;
    private Dictionary<string, uint>? englishItems;
    private (string Text, List<FashionReport.Box> Boxes)? fashionPasted;

    /// <summary>What the last look at the site found.</summary>
    public string FashionStatus { get; private set; } = string.Empty;

    public void CheckFashionNow()
    {
        if (fashionFetch != null)
            return;

        FashionStatus = "Checking fashionreportxiv.com...";
        fashionFetch = FashionReport.FetchAsync();
        fashionNextCheck = Environment.TickCount64 + (30 * 60 * 1000);
    }

    // Changes when a new week is out, and again when its point lists go up.
    private string FashionKey => config.FashionWeek.Length == 0 ? string.Empty
        : $"{config.FashionWeek}|{config.FashionBoxes.Any(b => b.Score > 0)}";

    private bool FashionNew => FashionKey.Length > 0 && config.FashionSeen != FashionKey;

    private bool FashionDone => config.FashionDoneWeek.Length > 0 && config.FashionDoneWeek == config.FashionWeek
        && config.FashionDoneAt >= FashionReport.WindowStart(DateTime.UtcNow);

    private void FashionTick()
    {
        if (fashionFetch is { IsCompleted: true } done)
        {
            fashionFetch = null;
            TakeFashion(done.IsCompletedSuccessfully ? done.Result : null);
        }

        if (config.FashionCheck && fashionFetch == null && Environment.TickCount64 >= fashionNextCheck)
            CheckFashionNow();

        if (!config.FashionRemind || Environment.TickCount64 < fashionNextSay || !clientState.IsLoggedIn)
            return;

        // Only while it can be done, and not yet ticked off.
        if (config.FashionWeek.Length == 0 || FashionDone || !FashionReport.Judging(DateTime.UtcNow).Open || !config.FashionBoxes.Any(b => b.Score > 0))
            return;

        fashionNextSay = Environment.TickCount64 + (Math.Clamp(config.FashionRemindMinutes, 1, 1440) * 60_000L);
        var ready = string.Join(" and ", config.FashionBoxes.Where(b => b.Score > 0).Select(b => b.Title));
        switcher.Say?.Invoke($"Fashion Report week {config.FashionWeek} is available, {ready} ready. Tick \"Done this week\" in its window to stop these reminders.");
    }

    private void TakeFashion(FashionReport.Feed? feed)
    {
        var at = DateTime.Now.ToString("HH:mm");
        if (feed == null)
        {
            FashionStatus = $"Couldn't reach fashionreportxiv.com ({at}).";
            return;
        }

        // A new week's lists replace the old; within a week, a list the site takes down is kept.
        if (config.FashionWeek != feed.Week)
        {
            config.FashionWeek = feed.Week;
            config.FashionBoxes = new();
            config.FashionHints = new();
        }

        config.FashionTitle = feed.Title;
        if (feed.Hints.Count > 0)
            config.FashionHints = feed.Hints;
        if (feed.Boxes.Count > 0)
            config.FashionBoxes = feed.Boxes;
        saveConfig();
        FashionStatus = feed.Boxes.Any(b => b.Score > 0) ? $"Checked {at}: week {feed.Week} is loaded."
            : $"Checked {at}: week {feed.Week} is out, but its Easy 100 and Easy 80 lists aren't posted yet.";
        log.Information("[Lists] Fashion Report: {0}", FashionStatus);
    }

    private uint FashionItem(string name)
    {
        if (englishItems == null)
        {
            // The site names items in English, whatever language the game is in.
            englishItems = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in dataManager.GetExcelSheet<Item>(ClientLanguage.English))
            {
                var english = item.Name.ExtractText();
                if (english.Length > 0)
                    englishItems.TryAdd(english, item.RowId);
            }
        }

        return englishItems.GetValueOrDefault(name.Trim());
    }

    // In your bags, your armoury or on you.
    private static unsafe int FashionCount(uint item)
    {
        var inventory = InventoryManager.Instance();
        return inventory == null ? 0 : inventory->GetInventoryItemCount(item, false, true, true) + inventory->GetInventoryItemCount(item, true, true, true);
    }

    private static bool FashionOwned(uint item) => FashionCount(item) > 0;

    // The site's boxes, or else what was pasted in the settings.
    private List<FashionReport.Box> FashionLists()
    {
        if (config.FashionText.Trim().Length == 0)
            return config.FashionBoxes;

        if (fashionPasted?.Text != config.FashionText)
        {
            var (entries, _) = FashionReport.Parse(config.FashionText, FashionItem);
            fashionPasted = (config.FashionText, entries.GroupBy(e => e.Score).OrderByDescending(g => g.Key)
                .Select(g => new FashionReport.Box
                {
                    Key = $"score{g.Key}", Title = $"Score {g.Key}", Score = g.Key,
                    Rows = g.Select(e => new FashionReport.BoxRow { Name = e.Name }).ToList(),
                }).ToList());
        }

        return fashionPasted.Value.Boxes;
    }

    private bool fashionWindow;
    private bool fashionFocus;

    // One row in the Toolbox, which opens and closes the window.
    private void DrawFashionSection()
    {
        // A 1 while there's one to hand in, like the other rows' counts, and nothing otherwise.
        var waiting = !FashionDone && FashionReport.Judging(DateTime.UtcNow).Open;

        ImGui.SetNextItemOpen(false);
        headerMenu = FashionMenu;
        flashCount = waiting && config.FlashFashion;
        Header(waiting ? "Fashion report (1)###fashion" : "Fashion report###fashion", "fashion");
        headerMenu = null;
        flashCount = false;
        if (!waiting && ImGui.IsItemHovered() && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            ImGui.SetTooltip("Left click opens Fashion Report window\nRight click for information");

        // Let go on the row without having dragged it to another place.
        if (ImGui.IsItemDeactivated() && ImGui.IsItemHovered() && ImGui.GetMouseDragDelta(ImGuiMouseButton.Left).Length() < 6f)
        {
            fashionWindow = !fashionWindow;
            fashionFocus = fashionWindow;
            log.Information("[Lists] Fashion report window {0}.", fashionWindow ? "opened" : "closed");
        }
    }

    // When judging opens or closes, and when the next report comes with the weekly reset.
    private static void DrawFashionTimers()
    {
        var (open, _, change) = FashionReport.Judging(DateTime.UtcNow);
        // It closes with the reset on Tuesday and opens on the Friday, three days later.
        var reset = open ? change : change.AddDays(4);
        var opens = open ? change.AddDays(3) : change;

        if (open)
            Countdown("Judging open, ends", change, Theme.Text);
        else
            Countdown("Judging opens", opens, Theme.Muted);
        Countdown("Weekly reset, new report", reset, Theme.Text);
        if (open)
            Countdown("Next judging opens", opens, Theme.Muted);
    }

    private static void Countdown(string what, DateTime at, Vector4 color)
    {
        var left = at - DateTime.UtcNow;
        var span = left.Days > 0 ? $"{left.Days}d {left.Hours}h" : left.Hours > 0 ? $"{left.Hours}h {left.Minutes}m" : $"{Math.Max(0, left.Minutes)}m";
        ImGui.TextColored(color, $"{what} in {span}");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"{at.ToLocalTime():dddd HH:mm} your time.");
    }

    // In the row's right-click menu.
    private void FashionMenu()
    {
        MenuPart("Times");
        DrawFashionTimers();
        MenuPart("Chat");
        if (MenuRow(config.FashionRemind ? FontAwesomeIcon.CheckSquare : FontAwesomeIcon.Square,
                "Tell me when it's available with 100/80 lists", selected: config.FashionRemind))
        {
            config.FashionRemind = !config.FashionRemind;
            // Turned on: said straight away if there's something to say.
            fashionNextSay = Environment.TickCount64;
            saveConfig();
        }

        if (!config.FashionRemind)
            return;

        var minutes = config.FashionRemindMinutes;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Repeat every");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 4f);
        if (ImGui.InputInt("minutes##fashionevery", ref minutes, 0))
        {
            config.FashionRemindMinutes = Math.Clamp(minutes, 1, 1440);
            fashionNextSay = Environment.TickCount64 + (config.FashionRemindMinutes * 60_000L);
            saveConfig();
        }
    }

    /// <summary>The popout window. Drawn on its own, so it stays up with the list closed.</summary>
    public void DrawFashionWindow()
    {
        if (!fashionWindow)
            return;

        using var theme = Theme.Scope();
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowSize(new Vector2(520f, 440f) * scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.FirstUseEver, new Vector2(0.5f));
        // In front when it's opened, not behind the list or another window.
        if (fashionFocus)
            ImGui.SetNextWindowFocus();
        fashionFocus = false;
        if (ImGui.Begin("Fashion report##lanternfashion", ref fashionWindow))
            DrawFashionContents(scale);
        ImGui.End();
    }

    private int fashionTab;

    // One gear slot of a list: the piece to wear and the colour to dye it, either of which can be missing.
    private sealed record Wear(string Slot, string Name, uint Item, string Colour, uint Dye, Vector4 Swatch);

    private Dictionary<string, (uint Item, Vector4 Colour)>? stains;

    // The site names a colour ("Soot Black Dye"); the game says which item puts that colour on.
    private (uint Item, Vector4 Colour) DyeFor(string name)
    {
        if (stains == null)
        {
            stains = new Dictionary<string, (uint, Vector4)>(StringComparer.OrdinalIgnoreCase);
            foreach (var stain in dataManager.GetExcelSheet<Stain>(ClientLanguage.English))
            {
                var colour = stain.Name.ExtractText();
                var items = stain.Item.Select(i => i.RowId).Where(i => i > 0).ToList();
                if (colour.Length == 0 || items.Count == 0)
                    continue;

                // One a gil shop sells, if there is one.
                var item = items.FirstOrDefault(SoldForGil);
                var rgb = stain.Color;
                stains.TryAdd(colour, (item > 0 ? item : items[^1],
                    new Vector4(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f)));
            }
        }

        var plain = name.EndsWith(" Dye", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return stains.TryGetValue(plain, out var found) ? found : (FashionItem(name), Theme.Muted);
    }

    // Each piece with its slot's colour on the same line; a slot with only a colour takes any piece.
    private List<Wear> Wears(FashionReport.Box box)
    {
        var wears = new List<Wear>();
        foreach (var slot in box.Rows.GroupBy(r => r.Slot.Length > 0 ? r.Slot.ToLowerInvariant() : r.Name))
        {
            var dye = slot.FirstOrDefault(r => r.Dye);
            var (dyeItem, swatch) = dye == null ? (0u, Theme.Muted) : DyeFor(dye.Name);
            var colour = dye == null ? string.Empty : dye.Name.EndsWith(" Dye", StringComparison.OrdinalIgnoreCase) ? dye.Name[..^4] : dye.Name;
            var where = slot.First().Slot.ToLowerInvariant();
            var pieces = slot.Where(r => !r.Dye).ToList();
            if (pieces.Count == 0)
            {
                var any = where switch { "head" => "Any headpiece", "body" => "Any chestpiece", "hands" => "Any gloves", "legs" => "Any legwear", "feet" => "Any footwear", "weapon" => "Any weapon", _ => "Any piece" };
                wears.Add(new Wear(where, any, 0, colour, dyeItem, swatch));
            }

            foreach (var piece in pieces)
            {
                var id = FashionItem(piece.Name);
                wears.Add(new Wear(where, id > 0 ? ItemName(id) : piece.Name, id, colour, dyeItem, swatch));
            }
        }

        return wears;
    }

    private Wear HintWear(string name)
    {
        var id = FashionItem(name);
        return new Wear(string.Empty, id > 0 ? ItemName(id) : name, id, string.Empty, 0, default);
    }

    // How many of each dye item a list takes: one for every slot it colours.
    private static Dictionary<uint, int> DyesNeeded(List<Wear> wears) =>
        wears.Where(w => w.Dye > 0).GroupBy(w => w.Slot).Select(g => g.First().Dye).GroupBy(d => d).ToDictionary(g => g.Key, g => g.Count());

    // What a gil vendor could still supply for these slots.
    private List<(uint Item, int Want)> Buyable(IEnumerable<Wear> wears, Dictionary<uint, int> dyes)
    {
        var list = new List<(uint, int)>();
        foreach (var wear in wears)
        {
            if (wear.Item > 0 && !FashionOwned(wear.Item) && VendorsOf(wear.Item).Count > 0)
                list.Add((wear.Item, 1));
            if (wear.Dye > 0 && FashionCount(wear.Dye) < dyes[wear.Dye] && VendorsOf(wear.Dye).Count > 0)
                list.Add((wear.Dye, dyes[wear.Dye]));
        }

        return list.Distinct().ToList();
    }

    private void DrawFashionContents(float scale)
    {
        if (FashionNew)
        {
            config.FashionSeen = FashionKey;
            saveConfig();
        }

        if (config.FashionWeek.Length > 0)
        {
            ImGui.TextColored(Theme.AccentText, config.FashionTitle);
            ImGui.SameLine();
            ImGui.TextColored(Theme.Muted, $"week {config.FashionWeek}");
        }

        DrawFashionTimers();
        if (config.FashionWeek.Length > 0)
        {
            var ticked = FashionDone;
            if (ImGui.Checkbox("Done this week##fashiondone", ref ticked))
            {
                config.FashionDoneWeek = ticked ? config.FashionWeek : string.Empty;
                config.FashionDoneAt = ticked ? DateTime.UtcNow : DateTime.MinValue;
                saveConfig();
            }
        }

        ImGui.Separator();
        var boxes = FashionLists();
        var scored = boxes.Where(b => b.Score > 0).ToList();
        if (scored.Count == 0)
            Theme.Wrapped(FashionStatus.Length > 0 ? FashionStatus : "Nothing loaded yet.", Theme.Muted);
        else
            DrawFashionList(scored);

        if (BuyingFashion)
        {
            Theme.Wrapped(navStatus, Theme.AccentText);
            if (Theme.SmallButton("Stop buying##fashionstop"))
                StopAll();
        }

        ImGui.Separator();
        var hintDyes = boxes.Where(b => b.Score == 0).ToList();
        if ((config.FashionHints.Count > 0 || hintDyes.Count > 0) && Chevrons.Tree("Hints##fashionhints"))
        {
            foreach (var hint in config.FashionHints)
            {
                if (!Chevrons.Tree($"{hint.Slot}: {hint.Hint} ({hint.Items.Count})###fashionhint{hint.Slot}"))
                    continue;

                DrawFashionRows($"hint{hint.Slot}", hint.Items.Select(HintWear).ToList());
                ImGui.TreePop();
            }

            foreach (var box in hintDyes)
            {
                if (!Chevrons.Tree($"This week's dyes##fashionbox{box.Key}"))
                    continue;

                DrawFashionRows(box.Key, Wears(box));
                ImGui.TreePop();
            }

            ImGui.TreePop();
        }

        ImGui.TextColored(Theme.Muted, "Lists from fashionreportxiv.com");
        ImGui.SameLine();
        if (Theme.SmallButton("Check now##fashioncheck"))
            CheckFashionNow();
    }

    private void DrawFashionList(List<FashionReport.Box> scored)
    {
        fashionTab = Math.Clamp(fashionTab, 0, scored.Count - 1);
        for (var i = 0; i < scored.Count; i++)
        {
            if (i > 0)
                ImGui.SameLine();
            if (Theme.Button($"{scored[i].Title}##fashiontab{i}", default, fashionTab == i))
                fashionTab = i;
        }

        var box = scored[fashionTab];
        if (box.Note.Length > 0)
            Theme.Wrapped(box.Note, Theme.Muted);

        var wears = Wears(box);
        DrawFashionRows(box.Key, wears);
        ImGui.Spacing();

        // Buying and dressing are done for you, so both wait for automation to be on.
        var missing = Buyable(wears, DyesNeeded(wears));
        ImGui.BeginDisabled(Manual || BuyingFashion || missing.Count == 0);
        if (Theme.Button($"Buy missing ({missing.Count})##fashionbuy"))
            BuyFashion(missing);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(Manual ? "Turn on automation in Settings to use this."
                : missing.Count == 0 ? "Nothing to buy: you have them, or no vendor sells them for gil."
                : "For gil, from vendors:\n" + string.Join("\n", missing.Select(m => m.Want > 1 ? $"{m.Want} x {ItemName(m.Item)}" : ItemName(m.Item))));

        ImGui.SameLine();
        ImGui.BeginDisabled(Manual);
        if (Theme.Button("Equip gear##fashionequip"))
            EquipFashion(box);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(Manual ? "Turn on automation in Settings to use this."
                : "Puts on each piece from this list that's in your bags or armoury. Dyeing is done by hand.");
    }

    private readonly Dictionary<uint, List<string>> fashionSources = new();

    // Where the game's own lists say an item comes from.
    private List<string> SourcesOf(uint item)
    {
        var vendorsNow = VendorsOf(item);
        // Forgotten again once every vendor's place has been read.
        if (fashionSources.TryGetValue(item, out var known))
            return known;

        var found = new List<string>();
        var row = dataManager.GetExcelSheet<Item>().GetRowOrDefault(item);
        if (SoldForGil(item))
        {
            var price = row is { PriceMid: > 0 } priced ? $", {priced.PriceMid:N0} gil" : string.Empty;
            if (vendorsNow.Count == 0)
                found.Add($"Sold for gil{price}");
            foreach (var vendor in vendorsNow.OrderByDescending(v => v.Territory == clientState.TerritoryType).Take(3))
                found.Add($"{vendor.Name}, {ZoneName(vendor.Territory)}{price}");
        }

        foreach (var recipe in dataManager.GetExcelSheet<Recipe>().Where(r => r.ItemResult.RowId == item).Take(2))
            found.Add($"Crafted: {recipe.CraftType.ValueNullable?.Name.ExtractText()} level {recipe.RecipeLevelTable.ValueNullable?.ClassJobLevel}");

        if (dataManager.GetExcelSheet<GatheringItem>().Any(g => g.Item.RowId == item))
            found.Add("Gathered by a Miner or Botanist");

        var shops = dataManager.GetExcelSheet<SpecialShop>()
            .Where(shop => shop.Item.Any(entry => entry.ReceiveItems.Any(r => r.Item.RowId == item)))
            .Select(shop => shop.Name.ExtractText()).ToList();
        if (shops.Count > 0)
        {
            var named = shops.Where(n => n.Length > 0).Distinct().Take(3).ToList();
            found.Add(named.Count > 0 ? $"Exchange shop: {string.Join(", ", named)}" : "Traded for at an exchange shop");
        }

        if (dataManager.GetSubrowExcelSheet<GCScripShopItem>().Any(shelf => shelf.Any(e => e.Item.RowId == item)))
            found.Add("Grand Company seals");
        if (row is { IsUntradable: false } sellable && sellable.ItemSearchCategory.RowId > 0)
            found.Add("Market board");
        if (found.Count == 0)
            found.Add("No shop or recipe: it may come from a duty, quest or event");

        return fashionSources[item] = found;
    }

    // Where to get a piece, and what else can go in its slot.
    private string WearTip(Wear wear)
    {
        var lines = new List<string>();
        if (wear.Item > 0)
        {
            lines.Add(FashionOwned(wear.Item) ? $"{wear.Name} (you have it)" : wear.Name);
            lines.AddRange(SourcesOf(wear.Item).Select(l => $"  {l}"));
        }
        else
        {
            lines.Add($"{wear.Name}: the colour is what's listed for this slot.");
        }

        string Named(uint id) => FashionOwned(id) ? $"  {ItemName(id)} (have it)" : $"  {ItemName(id)}";
        if (wear.Slot.Length == 0)
            return string.Join("\n", lines);

        var listed = new HashSet<uint> { wear.Item };
        foreach (var box in FashionLists().Where(b => b.Score > 0))
        {
            foreach (var row in box.Rows.Where(r => !r.Dye && r.Slot.Equals(wear.Slot, StringComparison.OrdinalIgnoreCase)))
            {
                var id = FashionItem(row.Name);
                if (id > 0 && listed.Add(id))
                    lines.Add($"Or, from {box.Title}:\n{Named(id)}");
            }
        }

        if (config.FashionHints.FirstOrDefault(h => h.Slot.Equals(wear.Slot, StringComparison.OrdinalIgnoreCase)) is { } hint)
        {
            // Ones you already have go first.
            var fits = hint.Items.Select(FashionItem).Where(id => id > 0 && !listed.Contains(id))
                .OrderByDescending(FashionOwned).ToList();
            if (fits.Count > 0)
            {
                lines.Add($"Also fits the hint \"{hint.Hint}\" (may score less):");
                lines.AddRange(fits.Take(10).Select(Named));
                if (fits.Count > 10)
                    lines.Add($"  and {fits.Count - 10} more, under Hints");
            }
        }

        return string.Join("\n", lines);
    }

    // A ruled table: the slot, the colour to dye it, then the piece with where it comes from.
    private void DrawFashionRows(string id, List<Wear> wears)
    {
        // A hint's list has neither slot nor colour, so only the pieces are shown.
        var full = wears.Any(w => w.Slot.Length > 0);
        if (!ImGui.BeginTable($"##fashionrows{id}{full}", full ? 3 : 1, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
            return;

        var size = ImGui.GetFontSize();
        if (full)
        {
            ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthFixed, size * 3.5f);
            ImGui.TableSetupColumn("Dye", ImGuiTableColumnFlags.WidthFixed, size * 9f);
        }

        ImGui.TableSetupColumn("Info", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableHeadersRow();
        var dyes = DyesNeeded(wears);
        var row = 0;
        foreach (var wear in wears)
        {
            ImGui.PushID(row++);
            ImGui.TableNextRow();
            if (full)
            {
                ImGui.TableNextColumn();
                if (wear.Slot.Length > 0)
                    ImGui.TextUnformatted($"{char.ToUpperInvariant(wear.Slot[0])}{wear.Slot[1..]}");

                ImGui.TableNextColumn();
                DrawFashionDye(wear);
            }

            ImGui.TableNextColumn();
            DrawFashionInfo(wear, dyes);
            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private void DrawFashionDye(Wear wear)
    {
        if (wear.Colour.Length == 0)
        {
            ImGui.TextColored(Theme.Muted, "none");
            return;
        }

        var at = ImGui.GetCursorScreenPos();
        var line = ImGui.GetTextLineHeight();
        var centre = at + new Vector2(line / 2f, line / 2f);
        ImGui.GetWindowDrawList().AddCircleFilled(centre, line * 0.36f, ImGui.GetColorU32(wear.Swatch));
        ImGui.GetWindowDrawList().AddCircle(centre, line * 0.36f, ImGui.GetColorU32(Theme.Muted));
        ImGui.Dummy(new Vector2(line, line));
        ImGui.SameLine();
        Theme.Wrapped(wear.Colour, Theme.Text);
        if (ImGui.IsItemHovered() && wear.Dye > 0)
            ImGui.SetTooltip($"Dyed with {ItemName(wear.Dye)}\n  {string.Join("\n  ", SourcesOf(wear.Dye))}");
    }

    // The piece and where it comes from on the left, its button or "have it" on the right.
    private void DrawFashionInfo(Wear wear, Dictionary<uint, int> dyes)
    {
        var needsItem = wear.Item > 0 && !FashionOwned(wear.Item);
        var needsDye = wear.Dye > 0 && FashionCount(wear.Dye) < dyes[wear.Dye];
        var buy = needsItem || needsDye ? Buyable(new[] { wear }, dyes) : new();
        var label = buy.Count > 0 ? needsItem && buy.Any(b => b.Item == wear.Item) ? "Buy" : "Buy dye"
            : !needsItem && !needsDye ? wear.Item > 0 || wear.Dye > 0 ? "have it" : string.Empty
            : !needsItem ? "need dye" : string.Empty;

        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var start = ImGui.GetCursorPosX();
        var wide = ImGui.GetContentRegionAvail().X;
        var side = label.Length == 0 ? 0f : ImGui.CalcTextSize(label).X + (28f * scale);

        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(start + Math.Max(wide - side, ImGui.GetFontSize() * 4f));
        ImGui.TextUnformatted(wear.Name);
        if (needsItem)
            ImGui.TextColored(Theme.Muted, SourcesOf(wear.Item)[0]);
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(WearTip(wear));

        if (label.Length == 0)
            return;

        ImGui.SameLine(start + wide - side + (4f * scale));
        if (buy.Count == 0)
        {
            ImGui.TextColored(label == "have it" ? Theme.AccentText : Theme.Muted, label);
            return;
        }

        ImGui.BeginDisabled(Manual || BuyingFashion);
        if (Theme.SmallButton($"{label}##fashionone"))
            BuyFashion(buy);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(Manual ? "Turn on automation in Settings to use this."
                : "For gil: " + string.Join(", ", buy.Select(b => b.Want > 1 ? $"{b.Want} x {ItemName(b.Item)}" : ItemName(b.Item))));
    }

    // ---- wearing the gear

    private readonly Queue<(uint Item, int Slot)> equipQueue = new();
    private long equipNext;

    private void EquipFashion(FashionReport.Box box)
    {
        equipQueue.Clear();
        var items = dataManager.GetExcelSheet<Item>();
        foreach (var row in box.Rows.Where(r => !r.Dye))
        {
            var id = FashionItem(row.Name);
            if (id == 0 || !FashionOwned(id) || items.GetRowOrDefault(id)?.EquipSlotCategory.ValueNullable is not { } fits)
                continue;

            // The game's number for each place on you.
            var slot = fits.MainHand == 1 ? 0 : fits.OffHand == 1 ? 1 : fits.Head == 1 ? 2 : fits.Body == 1 ? 3 : fits.Gloves == 1 ? 4
                : fits.Legs == 1 ? 6 : fits.Feet == 1 ? 7 : fits.Ears == 1 ? 8 : fits.Neck == 1 ? 9 : fits.Wrists == 1 ? 10
                : fits.FingerR == 1 || fits.FingerL == 1 ? 11 : -1;
            if (slot >= 0)
                equipQueue.Enqueue((id, slot));
        }

        navStatus = equipQueue.Count == 0 ? "None of that list's gear is with you." : $"Putting on {equipQueue.Count} pieces...";
    }

    private unsafe void EquipTick()
    {
        if (equipQueue.Count == 0 || Environment.TickCount64 < equipNext)
            return;

        if (Manual || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat])
        {
            equipQueue.Clear();
            return;
        }

        equipNext = Environment.TickCount64 + 600;
        var (item, slot) = equipQueue.Dequeue();
        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return;

        var from = new[]
        {
            InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
            InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
            InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar,
            InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
        };
        var worn = inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (worn != null && slot < worn->Size && worn->GetInventorySlot(slot)->ItemId % 1_000_000 == item)
            return;

        foreach (var type in from)
        {
            var container = inventory->GetInventoryContainer(type);
            if (container == null)
                continue;

            for (var i = 0; i < container->Size; i++)
            {
                if (container->GetInventorySlot(i)->ItemId != item)
                    continue;

                if (inventory->MoveItemSlot(type, (ushort)i, InventoryType.EquippedItems, (ushort)slot, true) != 0)
                    navStatus = $"Couldn't put on {ItemName(item)}: wrong job or level?";
                return;
            }
        }
    }
}
