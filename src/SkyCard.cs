using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;

namespace MapSidebar;

// The little card under the title: a sun by day and a moon by night, the Eorzea time and weather, and where you are.
public sealed partial class MapSidebarWindow
{
    private unsafe void DrawWhereAndWhen(bool sample = false)
    {
        if (!config.SkyCard || objectTable.LocalPlayer is not { } player)
            return;

        // An Eorzea hour is 175 real seconds.
        var seconds = skyPreview ? previewMinute * 60L : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 144 / 7 / 1000;
        var hour = seconds / 3600 % 24;
        var day = hour is >= 6 and < 18;
        var weathers = FFXIVClientStructs.FFXIV.Client.Game.WeatherManager.Instance();
        uint weatherId = skyPreview ? previewWeather : weathers == null ? 0u : weathers->GetCurrentWeather();
        var weather = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Weather>().GetRowOrDefault(weatherId)?.Name.ExtractText() ?? string.Empty;
        var spot = Dalamud.Utility.MapUtil.GetMapCoordinates(player);
        var zone = ZoneName(clientState.TerritoryType);

        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var font = CardFontHandle();
        var pushed = font is { Available: true } ? font.Push() : null;
        var line = ImGui.GetTextLineHeight();
        var pad = 8f * scale;
        var template = Math.Clamp(config.CardTemplate, 0, SkyTemplates.Count - 1);
        var tall = template == SkyTemplates.Own ? Math.Clamp(config.CardHeight, 2f, 8f) : SkyTemplates.Lines(template, config.CardSunMoon);
        // The preview in a menu is the size the card really is.
        var width = sample ? Math.Min(cardSize.X > 0f ? cardSize.X : 230f * scale, 310f * scale) : ImGui.GetContentRegionAvail().X;
        var where = $"X {spot.X:0.0}   Y {spot.Y:0.0}";
        var stacked = template == SkyTemplates.Path && !config.CardSunMoon;
        // A travelling sun needs the words round the edges; your own card can have one too.
        var around = (template == SkyTemplates.Path && !stacked)
            || (template == SkyTemplates.Own && config.CardSunMoon && config.CardSunStyle == SkyTemplates.SunPath);

        string Fit(string text, float room)
        {
            if (ImGui.CalcTextSize(text).X <= room)
                return text;
            while (text.Length > 1 && ImGui.CalcTextSize($"{text}\u2026").X > room)
                text = text[..^1];
            return $"{text}\u2026";
        }

        // The card's shape comes from the usual text size, whatever yours is set to: words that would not
        // fit inside it are drawn smaller instead.
        var shapeLine = line * new Configuration().CardTextPercent / Math.Max(config.CardTextPercent, 1);
        var size = new Vector2(width, (shapeLine * tall) + (pad * 2f));
        var zoneScale = Math.Clamp(config.CardZoneSize, 60, 150) / 100f;
        var timeScale = Math.Clamp(config.CardTimeSize, 60, 220) / 100f * (template == SkyTemplates.BigTime ? 2f : 1f);
        var whereScale = Math.Clamp(config.CardCoordsSize, 60, 180) / 100f;
        var needed = line * ((config.CardTime ? timeScale : 0f) + (config.CardZone ? zoneScale : 0f)
            + (config.CardCoords && template != SkyTemplates.Slim ? whereScale : 0f));
        var squeeze = needed > 0f ? Math.Min(1f, (size.Y - (pad * 2f)) / needed) : 1f;
        (zoneScale, timeScale, whereScale) = (zoneScale * squeeze, timeScale * squeeze, whereScale * squeeze);
        var row = line * squeeze;

        // How far in from the left the words start.
        var indent = template switch
        {
            SkyTemplates.Hills or SkyTemplates.Burst => width * 0.34f,
            SkyTemplates.Ring when config.CardSunMoon => pad + (shapeLine * 3.6f),
            SkyTemplates.Own when config.CardSunMoon && !around => pad + (shapeLine * 3.6f),
            SkyTemplates.Slim when config.CardSunMoon => pad + (shapeLine * 2.4f),
            SkyTemplates.BigTime => pad + (6f * scale),
            _ => pad,
        };
        var zoneRoom = template switch
        {
            _ when around && config.CardCoords => width - (pad * 2f) - ImGui.CalcTextSize(where).X - (10f * scale),
            SkyTemplates.Slim => width - indent - pad - (shapeLine + (6f * scale)),
            _ => width - indent - pad,
        };
        // Bigger letters fit fewer of them, so the breaking works to a narrower room.
        zoneRoom /= zoneScale;

        // A name too long for one line is broken between words onto as many lines as you allow.
        var zoneText = string.Empty;
        var rest = zone;
        var words = zone.Split(' ');
        // A break you chose for this zone wins, whatever the number of lines allowed.
        var chosen = config.ZoneBreaks.GetValueOrDefault(clientState.TerritoryType);
        if (chosen > 0 && chosen < words.Length)
            zoneText = $"{Fit(string.Join(' ', words[..chosen]), zoneRoom)}\n{Fit(string.Join(' ', words[chosen..]), zoneRoom)}";

        for (var left_ = Math.Clamp(config.CardZoneLines, 1, 3); chosen <= 0 || chosen >= words.Length; left_--)
        {
            if (left_ == 1 || ImGui.CalcTextSize(rest).X <= zoneRoom)
            {
                zoneText += Fit(rest, zoneRoom);
                break;
            }

            var cut = rest.Length - 1;
            while (cut > 1 && ImGui.CalcTextSize(rest[..cut]).X > zoneRoom)
                cut--;
            var space = rest.LastIndexOf(' ', cut);
            if (space > 0)
                cut = space;
            zoneText += $"{rest[..cut].TrimEnd()}\n";
            rest = rest[cut..].TrimStart();
        }

        var timeHigh = template == SkyTemplates.BigTime ? row : line * timeScale;
        // More lines for the zone never make the card taller: its letters shrink to fit the room there is.
        var zoneLines = 1 + zoneText.Count(c => c == '\n');
        var zoneRoomHigh = size.Y - (pad * 2f) - (config.CardTime ? timeHigh : 0f)
            - (config.CardCoords && template != SkyTemplates.Slim ? line * whereScale : 0f);
        var zoneShrink = zoneLines > 1 ? Math.Clamp(MathF.Floor(zoneRoomHigh / (line * zoneScale * zoneLines) * 20f) / 20f, 0.55f, 1f) : 1f;
        var extra = config.CardZone ? (line * zoneLines * zoneShrink * zoneScale) - row : 0f;
        // The strip of timers: worked out first, as room is kept for it when it goes above the card.
        // With the strip set to Nowhere, the card's bell can still bring it up, under the card.
        var place = config.StripPlace == StripNowhere && config.StripPinned ? StripUnder : config.StripPlace;
        var rows_ = place is StripUnder or StripAbove ? StripRows() : new();
        var stripPercent = (int)(config.CardTextPercent * Math.Clamp(config.StripSize, 60, 180) / 100f);
        var stripFont = config.Look("sky.strip").Font is var sf && sf != 0 ? sf : config.CardFont == 0 ? Fonts.Nunito : config.CardFont;
        var stripLine = line;
        using (Fonts.Push(stripFont, stripPercent))
            stripLine = line * (config.StripSize / 100f);
        var stripHigh = (stripLine * rows_.Count) + pad;
        var aboveAt = ImGui.GetCursorScreenPos();
        if (place == StripAbove && rows_.Count > 0)
            ImGui.Dummy(new Vector2(width, stripHigh));

        // The timers join the card as one, with no gap between.
        if (place == StripAbove && rows_.Count > 0)
            ImGui.SetCursorScreenPos(aboveAt + new Vector2(0f, stripHigh));
        var min = ImGui.GetCursorScreenPos();
        var max = min + size;
        var wholeMin = rows_.Count > 0 && place == StripAbove ? min - new Vector2(0f, stripHigh) : min;
        var wholeMax = rows_.Count > 0 && place == StripUnder ? max + new Vector2(0f, stripHigh) : max;
        if (sample)
            ImGui.Dummy(size);
        else
            ImGui.InvisibleButton("##skycard", size);
        var hovered = !sample && ImGui.IsItemHovered();
        var held = !sample && ImGui.IsItemActive();
        var pressed = !sample && ImGui.IsItemActivated();
        if (!sample)
            DrawSkyCardMenu();

        var alpha = ImGui.GetStyle().Alpha;
        uint Of(Vector4 colour) => ImGui.GetColorU32(colour with { W = colour.W * alpha });
        // How much daylight there is: it comes up over the hour around 06:00 and goes down over the one around 18:00.
        var minute = seconds % 86400 / 60f;
        var light = Math.Clamp(minute < 720f ? (minute - 330f) / 60f : (1110f - minute) / 60f, 0f, 1f);
        light = light * light * (3f - (2f * light));
        // Held on day or night if asked; the debug preview shows what it's told.
        var fixedSky = skyPreview ? 0 : config.CardSky;
        if (fixedSky != 0)
            light = fixedSky == 1 ? 1f : 0f;
        // What the card is painted with; hovering still tells you the real weather.
        var painted = !skyPreview && config.CardFixedWeather != 0 ? config.CardFixedWeather : weatherId;
        var dayBack = config.CardDay ?? CardDayColour;
        var nightBack = config.CardNight ?? CardNightColour;
        var back = Of(Vector4.Lerp(nightBack, dayBack, light));
        // White words with a dark outline, day and night: at sunrise and sunset a fade from dark to light
        // text met the fading sky halfway and vanished into it. Settings from before the outline get it once.
        if (!config.CardOutlined)
        {
            config.CardOutlined = true;
            if (config.CardTextEdgeWidth <= 0f)
                config.CardTextEdgeWidth = 1f;
            saveConfig();
        }

        var dayInk = config.CardDayText ?? DayWords;
        var nightInk = config.CardNightText ?? new Vector4(0.95f, 0.93f, 1f, 1f);
        var daySoft = config.CardDayText is { } own ? own with { W = own.W * 0.75f } : DayWords;
        var nightSoft = config.CardNightText is { } own2 ? own2 with { W = own2.W * 0.75f } : new Vector4(0.82f, 0.79f, 0.96f, 1f);
        var ink = Of(Vector4.Lerp(nightInk, dayInk, light));
        var soft = Of(Vector4.Lerp(nightSoft, daySoft, light));

        var draw = ImGui.GetWindowDrawList();
        var round = config.CardRounding * scale;
        draw.AddRectFilled(wholeMin, wholeMax, back, round);

        // Text with its own outline when that's on: the same letters in the outline colour, nudged all round.
        void Words(Vector2 at, uint colour, string text, Vector4? edge = null, float? edgeWidth = null, string part = "sky")
        {
            var stroke = edgeWidth ?? config.CardTextEdgeWidth;
            var thickness = config.Look(part).Weight ?? config.CardTextWeight;
            // A see-through patch of the card's colour under each line, so clouds, rain and snow don't run through the words.
            var patch = (back & 0x00FFFFFFu) | ((uint)(170 * alpha) << 24);
            var room = new Vector2(4f, 0f) * scale;
            if (config.CardShade)
                draw.AddRectFilled(at - room, at + ImGui.CalcTextSize(text) + room, patch, 4f * scale);

            if (stroke > 0f)
            {
                var outline = Of(edge ?? config.CardTextEdge ?? WarmStroke);
                var nudge = stroke * scale;
                for (var i = 0; i < 8; i++)
                    draw.AddText(at + (new Vector2(MathF.Cos(i * MathF.PI / 4f), MathF.Sin(i * MathF.PI / 4f)) * nudge), outline, text);
            }

            else
            {
                // A soft edge in the card's own colour keeps the words clear of the sun and clouds behind them.
                var halo = (back & 0x00FFFFFFu) | ((uint)(220 * alpha) << 24);
                var spread = 1.4f * scale;
                for (var i = 0; i < 8; i++)
                    draw.AddText(at + (new Vector2(MathF.Cos(i * MathF.PI / 4f), MathF.Sin(i * MathF.PI / 4f)) * spread), halo, text);
            }

            draw.AddText(at, colour, text);
            // Heavier letters: the same ones again, shifted a little along.
            for (var extra = 0.5f; extra <= thickness + 0.01f; extra += 0.5f)
                draw.AddText(at + new Vector2(extra * scale, 0f), colour, text);
        }

        var past = seconds % 86400;
        // How far through its own half: day is 06:00 to 18:00, night the other twelve hours.
        static float Through(double gone) => gone > 1.5 ? 0f : (float)Math.Clamp(gone, 0, 1);
        SkyTemplates.Sky Scene(bool daytime, float strength, Vector2? from = null, Vector2? to = null) => new()
        {
            Draw = draw, Min = from ?? min, Max = to ?? max, Scale = scale, Alpha = alpha * strength, Line = shapeLine, Pad = pad, Round = round,
            Time = (float)ImGui.GetTime(), Day = daytime, Art = config.CardArt, SunStyle = config.CardSunStyle,
            Back = (back & 0x00FFFFFFu) | ((uint)((back >> 24) * strength) << 24),
            // Held on the other half of the day, the sun or moon waits in the middle of the sky.
            Gone = fixedSky != 0 && daytime != day ? 0.5f : Through(daytime ? (past - 21600) / 43200.0 : (past + 86400 - 64800) % 86400 / 43200.0),
        };

        // Where a part has been dragged to, as a share of the card, so it stays put when the card resizes.
        Vector2 Moved(string part) => config.CardMoves.TryGetValue($"{template}:{part}", out var share) ? share * size : Vector2.Zero;
        Vector2 Inside(Vector2 at, Vector2 wide) => new(
            Math.Clamp(at.X, min.X + (2f * scale), Math.Max(min.X + (2f * scale), max.X - wide.X - (2f * scale))),
            Math.Clamp(at.Y, min.Y + (2f * scale), Math.Max(min.Y + (2f * scale), max.Y - wide.Y - (2f * scale))));

        // Night underneath and day faded in over it, so sunrise and sunset cross from one to the other.
        var centre = Vector2.Zero;
        var radius = 0f;
        foreach (var (daytime, strength) in new[] { (false, 1f - light), (true, light) })
        {
            if (strength <= 0.01f)
                continue;

            var sky = Scene(daytime, strength);
            var (home, size_) = SkyTemplates.Sun(template, sky);
            var shift = Inside(home + Moved("sun") - new Vector2(size_), new Vector2(size_ * 2f)) + new Vector2(size_) - home;
            SkyTemplates.Draw(template, sky, shift, config.CardSunMoon);
            if (!sample && (strength >= 0.5f || radius <= 0f))
                partSpots["sun"] = (home - new Vector2(size_), home + shift - new Vector2(size_), new Vector2(size_ * 2f));
            // Clicks and hovers go to whichever of the two shows more.
            if (strength >= 0.5f || radius <= 0f)
                (centre, radius) = (home + shift, size_);
        }

        // The weather plays over the card, faint enough to read through; the English name says which one it is.
        var kind = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Weather>(Dalamud.Game.ClientLanguage.English)
            .GetRowOrDefault(painted)?.Name.ExtractText() ?? string.Empty;
        // One sky and one weather over the card and its timers, so the two read as a single card.
        var (skyMin, skyMax) = config.StripWeather ? (wholeMin, wholeMax) : (min, max);
        draw.PushClipRect(skyMin + new Vector2(2f * scale), skyMax - new Vector2(2f * scale), true);
        if (config.CardAnimation)
            SkyWeather.Draw(draw, kind, skyMin, skyMax - skyMin, scale, alpha);
        draw.PopClipRect();

        // The timers' rows are painted here with the card, so your pixel self can stand over them.
        var stripAt = place == StripAbove ? wholeMin : new Vector2(min.X, max.Y);
        if (rows_.Count > 0)
        {
            // Its own colour if you gave it one, square where it meets the card.
            if (config.StripBack is { } own3)
                draw.AddRectFilled(stripAt, stripAt + new Vector2(width, stripHigh), Of(own3), round,
                    place == StripAbove ? ImDrawFlags.RoundCornersTop : ImDrawFlags.RoundCornersBottom);
            // At night the stars carry on down there too.
            if (config.StripWeather && config.StripBack == null && light < 0.99f)
            {
                var below = Scene(false, 1f - light, stripAt, stripAt + new Vector2(width, stripHigh));
                SkyTemplates.Stars(below);
            }
        }

        // A row that's nearly due flashes or shines behind its words.
        var warnSize = new Vector2(width - pad, stripLine);
        for (var i = 0; i < rows_.Count; i++)
            WarnRowUnder(i, stripAt + new Vector2(pad / 2f, (pad / 2f) + (i * stripLine)), warnSize);

        // Two layers from here, so your pixel self can be put behind the writing: the sky so far, then the rest.
        draw.ChannelsSplit(2);
        draw.ChannelsSetCurrent(1);
        if (rows_.Count > 0)
        {
            using (Fonts.Push(stripFont, stripPercent))
            {
                var at = stripAt + new Vector2(pad, pad / 2f);
                foreach (var (name, value) in rows_)
                {
                    var wide = ImGui.CalcTextSize(value).X;
                    var strip = config.Look("sky.strip");
                    var row_ = (int)MathF.Round((at.Y - stripAt.Y - (pad / 2f)) / stripLine);
                    var first = draw.VtxBuffer.Size;
                    Words(at, config.StripNameColour is { } named ? Of(named) : soft, Fit(name, width - (pad * 3f) - wide), strip.Stroke, strip.StrokeWidth, "sky.strip");
                    WarnRowWords(row_, first, config.StripNameColour is { } nameInk ? Of(nameInk) : soft);
                    first = draw.VtxBuffer.Size;
                    Words(new Vector2(stripAt.X + width - pad - wide, at.Y), config.StripValueColour is { } timed ? Of(timed) : ink, value, strip.Stroke, strip.StrokeWidth, "sky.strip");
                    WarnRowWords(row_, first, config.StripValueColour is { } valueInk ? Of(valueInk) : ink);
                    at.Y += stripLine;
                }
            }

            for (var i = 0; i < rows_.Count; i++)
            {
                var from = stripAt + new Vector2(pad / 2f, (pad / 2f) + (i * stripLine));
                WarnRowOver(i, from, warnSize);
                var valueWide = 0f;
                using (Fonts.Push(stripFont, stripPercent))
                    valueWide = ImGui.CalcTextSize(rows_[i].Value).X;
                WarnRowBell(i, new Vector2(stripAt.X + width - pad - valueWide - (pad / 2f), from.Y), alpha);
            }
        }
        if (config.CardBorder)
        {
            draw.AddRect(wholeMin, wholeMax, Of(config.CardEdge ?? Theme.Pink), round, ImDrawFlags.None, config.CardEdgeWidth * scale);
            var framed = config.Look("skyborder");
            if (framed.StrokeWidth is > 0f)
            {
                var wide = framed.StrokeWidth.Value * scale;
                var in_ = new Vector2(((config.CardEdgeWidth * scale) + wide) / 2f);
                draw.AddRect(wholeMin + in_, wholeMax - in_, Of(framed.Stroke ?? WarmStroke), round, ImDrawFlags.None, wide);
            }
        }

        // One clock or several side by side; more than one are always named, and shrink to stay on the line.
        var picked = ClocksShown();
        var clocks = Enumerable.Range(0, 3).Where(i => (picked & (1 << i)) != 0).Select(which =>
        {
            var at = which == 0 ? EorzeaNow(seconds) : which == 1 ? DateTime.Now : DateTime.UtcNow;
            var named = picked != (1 << which) || (config.CardClockName && template != SkyTemplates.BigTime);
            return (named ? which == 0 ? "ET " : which == 1 ? "LT " : "ST " : string.Empty) + ClockText(at);
        }).ToList();
        var timeText = string.Join(" \u00b7 ", clocks);

        // The big-time card writes the time twice as large.
        var cardFont = config.CardFont == 0 ? Fonts.Nunito : config.CardFont;
        var fit = 1f;
        int Face(string part) => config.Look(part).Font is var chosen && chosen != 0 ? chosen : cardFont;
        IDisposable? Large() => Math.Abs((timeScale * fit) - 1f) > 0.01f || Face("sky.time") != cardFont ? Fonts.Push(Face("sky.time"), (int)(config.CardTextPercent * timeScale * fit)) : null;
        Vector2 timeSize;
        using (Large())
            timeSize = ImGui.CalcTextSize(timeText);
        var timeRoom = width - (around || template == SkyTemplates.Sea ? pad : indent) - pad - (24f * scale);
        if (timeSize.X > timeRoom)
        {
            fit = Math.Max(timeRoom / timeSize.X, 0.3f);
            using (Large())
                timeSize = ImGui.CalcTextSize(timeText);
        }

        var iconSize = line + (6f * scale);
        var icon = config.CardWeather ? dataManager.GetExcelSheet<Lumina.Excel.Sheets.Weather>().GetRowOrDefault(painted)?.Icon ?? 0 : 0;
        Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap? picture = null;
        if (icon > 0 && Plugin.Textures.GetFromGameIcon(new Dalamud.Interface.Textures.GameIconLookup((uint)icon)).TryGetWrap(out var wrap, out _))
        {
            picture = wrap;
            // Exactly half the picture's own size: the game has no smaller copies to shrink through,
            // so any other amount comes out jagged.
            iconSize = wrap.Width / 2f;
        }

        iconSize = MathF.Round(iconSize * Math.Clamp(config.CardIconSize, 50, 200) / 100f);

        // Where each line goes before any dragging.
        var full = size.X - (pad * 2f);
        var left = min.X + pad;
        var bottom = max.Y - pad - row;
        var column = min.X + indent;
        var room = max.X - pad - column;
        IDisposable? Coords() => Math.Abs(whereScale - 1f) > 0.01f || Face("sky.coords") != cardFont ? Fonts.Push(Face("sky.coords"), (int)(config.CardTextPercent * whereScale)) : null;
        Vector2 whereSize;
        using (Coords())
            whereSize = ImGui.CalcTextSize(where);
        if (whereSize.X > full)
        {
            whereScale *= full / whereSize.X;
            using (Coords())
                whereSize = ImGui.CalcTextSize(where);
        }

        var whereWide = whereSize.X;
        IDisposable? Small() => Math.Abs((zoneShrink * zoneScale) - 1f) > 0.01f || Face("sky.zone") != cardFont ? Fonts.Push(Face("sky.zone"), (int)(config.CardTextPercent * zoneShrink * zoneScale)) : null;
        Vector2 zoneSize;
        using (Small())
            zoneSize = ImGui.CalcTextSize(zoneText);
        Vector2 timeAt, zoneAt, whereAt;
        var iconAt = new Vector2(max.X - iconSize - (5f * scale), min.Y + (5f * scale));
        switch (template)
        {
            case var _ when around:
                timeAt = new Vector2(left, min.Y + pad);
                zoneAt = new Vector2(left, bottom - extra);
                whereAt = new Vector2(max.X - pad - whereWide, bottom);
                break;
            case SkyTemplates.Sea:
                timeAt = new Vector2(left, min.Y + pad);
                zoneAt = timeAt + new Vector2(0, timeHigh);
                whereAt = new Vector2(left, bottom);
                break;
            case SkyTemplates.BigTime:
                timeAt = new Vector2(column, min.Y + pad);
                zoneAt = new Vector2(column, bottom - row - extra);
                whereAt = new Vector2(column, bottom);
                break;
            case SkyTemplates.Slim:
                timeAt = new Vector2(column, min.Y + pad);
                zoneAt = new Vector2(column, min.Y + pad + timeHigh);
                whereAt = new Vector2(column + timeSize.X + (10f * scale), min.Y + pad);
                iconAt = new Vector2(max.X - iconSize - pad, min.Y + ((size.Y - iconSize) / 2f));
                break;
            default:
            {
                // Time along the top, coordinates along the bottom, the zone halfway between the two, so the
                // gaps match. With one of them off, what's left is centred in the room there is.
                var zoneHigh = row + extra;
                if (config.CardTime && config.CardZone && config.CardCoords)
                {
                    timeAt = new Vector2(column, min.Y + pad);
                    zoneAt = new Vector2(column, (timeAt.Y + timeHigh + bottom - zoneHigh) / 2f);
                }
                else
                {
                    var used = (config.CardTime ? timeHigh : 0f) + (config.CardZone ? zoneHigh : 0f);
                    var above = size.Y - (config.CardCoords ? row + pad : 0f);
                    var next = min.Y + Math.Max((above - used) / 2f, 2f * scale);
                    timeAt = new Vector2(column, next);
                    zoneAt = new Vector2(column, next + (config.CardTime ? timeHigh : 0f));
                }

                whereAt = new Vector2(column, bottom);
                break;
            }
        }

        var lineSize = zoneSize;
        // A bigger or smaller line along the bottom keeps to the same edge.
        if (whereAt.Y == bottom)
            whereAt.Y += row - whereSize.Y;
        // Where each part would be if nothing had moved it, for the arrow buttons to measure from.
        var (timeBase, zoneBase, whereBase, iconBase) = (timeAt, zoneAt, whereAt, iconAt);
        timeAt = Inside(timeAt + Moved("time"), timeSize);
        zoneAt = Inside(zoneAt + Moved("zone"), lineSize);
        whereAt = Inside(whereAt + Moved("where"), whereSize);
        iconAt = Inside(iconAt + Moved("icon"), new Vector2(iconSize));
        // Whole pixels, or small pictures and letters blur.
        iconAt = new Vector2(MathF.Floor(iconAt.X), MathF.Floor(iconAt.Y));

        if (picture != null)
            DrawWeatherIcon(draw, picture, iconAt, iconSize, alpha, Of);
        if (config.CardTime)
        {
            using var large = Large();
            Words(timeAt, config.CardTimeColour is { } tinted ? Of(tinted) : ink, timeText, config.CardTimeEdge, config.CardTimeEdgeWidth, "sky.time");
        }

        if (config.CardZone)
        {
            using var small = Small();
            Words(zoneAt, config.CardZoneColour is { } dyed ? Of(dyed) : soft, zoneText, config.CardZoneEdge, config.CardZoneEdgeWidth, "sky.zone");
        }
        if (config.CardCoords)
        {
            using var coords = Coords();
            Words(whereAt, config.CardCoordsColour is { } placed ? Of(placed) : soft, where, config.CardCoordsEdge, config.CardCoordsEdgeWidth, "sky.coords");
        }


        // You, under the writing and cut off by the card's bottom edge unless moved.
        // As big as asked, up to the card's own height.
        var mePixel = Math.Max(1f, Math.Min(config.CardMeZoom * scale, (size.Y - (4f * scale)) / SelfHigh));
        var meSize = new Vector2(SelfWide, SelfHigh) * mePixel;
        var meBase = new Vector2(max.X - (5f * scale) - iconSize - meSize.X - (4f * scale), max.Y - meSize.Y - (4f * scale));
        // It is nearly as tall as the card, so it may sit partly past an edge (cut off there when kept inside),
        // as long as some of it still shows.
        // With timers under it and without, the card is a different shape, so each remembers its own spot. Until
        // moved it stands by the right edge, near the top.
        var alone = rows_.Count == 0;
        meKey = $"{template}:{(alone ? "mealone" : "me")}";
        var meUsual = new Vector2(max.X - meSize.X - (6f * scale), min.Y + (21f * scale)) - meBase;
        var meAt = Vector2.Clamp(meBase + (config.CardMoves.TryGetValue(meKey, out var meSaved) ? meSaved * size : meUsual),
            wholeMin - (meSize * 0.4f), wholeMax - (meSize * 0.35f));
        meShare = (meAt - meBase) / size;
        var meShown = meAt;
        var meHere = config.CardMe && !config.CardMeFree;
        if (meHere)
        {
            var wet = kind.Contains("Rain", StringComparison.OrdinalIgnoreCase) || kind.Contains("Shower", StringComparison.OrdinalIgnoreCase);
            draw.ChannelsSetCurrent(config.CardMeBehind ? 0 : 1);
            // Ears, hats and weapons may stand above the card, unless it's kept inside.
            if (config.CardMeInside)
            {
                draw.PushClipRect(wholeMin, wholeMax, true);
                selfWithin = (wholeMin, wholeMax, round);
            }
            else
            {
                draw.PushClipRectFullScreen();
            }

            // It stays put while parts are being dragged about.
            if (sample)
                DrawSelf(draw, meAt, mePixel, new SelfPose(SelfDoing.Stand, ImGui.GetTime(), 0f, false, false, false), wet, alpha);
            else
                meShown = DrawPet(draw, player, meAt, mePixel, meAt.X - min.X - (4f * scale), wet, alpha, cardMoving);
            selfWithin = null;
            draw.PopClipRect();
        }

        draw.ChannelsMerge();

        if (sample)
        {
            if (rows_.Count > 0 && place == StripUnder)
                ImGui.Dummy(new Vector2(width, stripHigh));
            pushed?.Dispose();
            return;
        }

        (cardMin, cardSize, cardKey) = (min, size, template);
        (cardWholeMin, cardWholeMax) = (wholeMin, wholeMax);
        partSpots["me"] = (meBase, meAt, meSize);
        partSpots["time"] = (timeBase, timeAt, timeSize);
        partSpots["zone"] = (zoneBase, zoneAt, lineSize);
        partSpots["where"] = (whereBase, whereAt, whereSize);
        partSpots["icon"] = (iconBase, iconAt, new Vector2(iconSize));

        var mouse = ImGui.GetMousePos();

        bool Over(bool shown, Vector2 at, Vector2 wide) =>
            shown && mouse.X >= at.X && mouse.X < at.X + wide.X && mouse.Y >= at.Y && mouse.Y < at.Y + wide.Y;

        var parts = new (string Key, bool Shown, Vector2 At, Vector2 Size)[]
        {
            ("me", meHere, meShown, meSize),
            ("icon", picture != null, iconAt, new Vector2(iconSize)),
            ("time", config.CardTime, timeAt, timeSize),
            ("zone", config.CardZone, zoneAt, lineSize),
            ("where", config.CardCoords, whereAt, whereSize),
            ("sun", config.CardSunMoon, centre - new Vector2(radius * 1.3f), new Vector2(radius * 2.6f)),
        };
        // The first of these under the mouse wins where two overlap.
        var under = string.Empty;
        foreach (var part in parts)
        {
            if (Over(part.Shown, part.At, part.Size))
            {
                under = part.Key;
                break;
            }
        }

        // A click gets a reaction out of it; dragging takes it off the card.
        if (pressed && under == "me" && !cardMoving)
            PetGrab(meShown);

        // Clicking the time steps through the clocks: Eorzea, yours, the server's, all three.
        if (pressed && under == "time" && !cardMoving)
        {
            config.CardClocks = ClocksShown() switch { 1 => 2, 2 => 4, 4 => 7, _ => 1 };
            saveConfig();
        }

        if (cardMoving)
        {
            if (pressed)
                cardDragged = under;
            foreach (var part in parts)
            {
                if (part.Shown)
                    draw.AddRect(part.At - new Vector2(2f * scale), part.At + part.Size + new Vector2(2f * scale),
                        Of(part.Key == (held ? cardDragged : under) ? Theme.Pink : Theme.Pink with { W = 0.45f }), 3f * scale);
            }

            if (held && cardDragged.Length > 0)
            {
                // Your pixel self has a spot of its own for each card shape, and starts from where it stands.
                var key = cardDragged == "me" ? meKey : $"{template}:{cardDragged}";
                if (cardDragged == "me")
                    PetOnCard(partSpots["me"].At + ImGui.GetIO().MouseDelta);
                else
                    config.CardMoves[key] = config.CardMoves.GetValueOrDefault(key) + (ImGui.GetIO().MouseDelta / size);
            }
            else if (cardDragged.Length > 0)
            {
                cardDragged = string.Empty;
                saveConfig();
            }

            hovered = false;
        }

        var onIcon = under == "icon";
        var onTime = under == "time";
        var onZone = under == "zone";
        var onCoords = under == "where";
        var onSky = under == "sun";

        // Only the card is in its font; tooltips and menus keep the usual one.
        if (rows_.Count > 0)
        {
            var after = ImGui.GetCursorScreenPos();
            if (place == StripAbove)
                ImGui.SetCursorScreenPos(aboveAt);
            else
                ImGui.SetCursorScreenPos(new Vector2(min.X, max.Y));
            var strip = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##skytimers", new Vector2(width, stripHigh));
            var overStrip = ImGui.IsItemHovered();
            if (ImGui.IsItemActivated() && meHere && !cardMoving && Over(true, meShown, meSize))
                PetGrab(meShown);
            // A click on a timer goes to what it counts down to (your pixel self, standing on a row, comes first).
            var rowUnder = (int)MathF.Floor((ImGui.GetMousePos().Y - strip.Y - (pad / 2f)) / stripLine);
            var placed = rowUnder >= 0 && rowUnder < stripKeys.Count ? PlaceFor(stripKeys[rowUnder]) : string.Empty;
            var goes = config.StripClickGoes && !cardMoving && GoesSomewhere(placed);
            if (goes && ImGui.IsItemActivated() && !(meHere && Over(true, meShown, meSize)))
                GoToTimer(placed);
            // The row under the mouse is the one its menu can rename.
            if (overStrip && ImGui.IsMouseReleased(ImGuiMouseButton.Right))
            {
                var row_ = (int)MathF.Floor((ImGui.GetMousePos().Y - strip.Y - (pad / 2f)) / stripLine);
                stripPicked = row_ >= 0 && row_ < stripKeys.Count ? stripKeys[row_] : string.Empty;
            }

            pushed?.Dispose();
            if (overStrip)
            {
                var rowAt = (int)MathF.Floor((ImGui.GetMousePos().Y - strip.Y - (pad / 2f)) / stripLine);
                Hint.Text(rowAt >= 0 && rowAt < stripKeys.Count
                    ? $"{UsualName(stripKeys[rowAt])}\n{(goes ? "Click to go there, right-click to change it" : "Right-click to change it")}"
                    : "Right-click to change the timers");
            }
            MenuDock.Next();
            if (ImGui.BeginPopupContextItem("##skytimermenu"))
            {
                using var usual = Fonts.Plain();
                DrawStripMenu();
                usual?.Dispose();
                Hint.MenuRow();
                ImGui.EndPopup();
            }

            if (place == StripAbove)
                ImGui.SetCursorScreenPos(after);
        }
        else
        {
            pushed?.Dispose();
        }

        // Which menu a right-click opens depends on what was under the mouse.
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Right) && hovered)
            menuPart = under;

        if (hovered)
        {
            if (onIcon)
                DrawForecast(weather, icon);
            else if (onTime)
                Hint.Text($"{string.Join('\n', AllTimers())}\n\nClick to set alarms\nRight-click to change the time");
            else if (onZone)
                Hint.Text($"{zone}\nClick to open its map\nRight-click for its lines");
            else if (onCoords)
                Hint.Text($"You're at {where}\nClick to copy");
            else if (onSky)
            {
                // An Eorzea hour is 175 real seconds.
                var turn = day ? 64800 - past : past < 21600 ? 21600 - past : 108000 - past;
                Hint.Text($"{(day ? "Day: night falls" : "Night: the sun rises")} in {Wait(TimeSpan.FromSeconds(turn * 7 / 144))}");
            }
            else
                Hint.Text("Right-click for options");
        }

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (onTime)
                ImGui.OpenPopup("##skyalarms");
            else if (onZone)
                OpenOwnMap();
            else if (onCoords)
                ImGui.SetClipboardText($"{zone} {where}");
        }

        if (ImGui.BeginPopup("##skyalarms"))
        {
            using var plain = Fonts.Plain();
            ImGui.TextColored(Theme.AccentText, "Alarms");
            DrawAlarms();
            plain?.Dispose();
            Hint.MenuRow();
            ImGui.EndPopup();
        }
    }

    // Everything about how the card looks: the settings whose names start with "Card".
    private static IEnumerable<System.Reflection.PropertyInfo> LookSettings() =>
        typeof(Configuration).GetProperties().Where(p => p.Name.StartsWith("Card", StringComparison.Ordinal) && p.Name != nameof(Configuration.CardLooks));

    private string lookName = string.Empty;

    /// <summary>A card look handed to someone else: its name and its settings.</summary>
    private sealed record SharedLook(string Name, string Data);

    private string lookStatus = string.Empty;

    private string LookNow()
    {
        var now = new Newtonsoft.Json.Linq.JObject();
        foreach (var setting in LookSettings())
            now[setting.Name] = setting.GetValue(config) is { } value ? Newtonsoft.Json.Linq.JToken.FromObject(value) : Newtonsoft.Json.Linq.JValue.CreateNull();
        return now.ToString(Newtonsoft.Json.Formatting.None);
    }

    // False, with nothing changed, when the text isn't a look. Numbers are held to what the card can draw.
    private bool UseLook(string saved)
    {
        var values = new List<(System.Reflection.PropertyInfo Setting, object? Value)>();
        try
        {
            var look = Newtonsoft.Json.Linq.JObject.Parse(saved);
            foreach (var setting in LookSettings())
            {
                if (look.TryGetValue(setting.Name, out var token))
                    values.Add((setting, token.ToObject(setting.PropertyType)));
            }
        }
        catch (Exception e) when (e is Newtonsoft.Json.JsonException or ArgumentException or FormatException or OverflowException)
        {
            return false;
        }

        foreach (var (setting, value) in values)
            setting.SetValue(config, value);

        static float Held(float v, float min, float max) => float.IsFinite(v) ? Math.Clamp(v, min, max) : min;
        config.CardTemplate = Math.Clamp(config.CardTemplate, 0, SkyTemplates.Count - 1);
        config.CardTextPercent = Math.Clamp(config.CardTextPercent, 70, 320);
        config.CardTextWeight = Held(config.CardTextWeight, 0f, 2f);
        config.CardTextEdgeWidth = Held(config.CardTextEdgeWidth, 0f, 3f);
        config.CardEdgeWidth = Held(config.CardEdgeWidth, 0.5f, 5f);
        config.CardRounding = Held(config.CardRounding, 0f, 24f);
        config.CardHeight = Held(config.CardHeight, 2f, 8f);
        config.CardArt = Math.Clamp(config.CardArt, 0, 4);
        config.CardSunStyle = Math.Clamp(config.CardSunStyle, 0, 3);
        config.CardMoves = (config.CardMoves ?? new()).Take(100)
            .ToDictionary(m => m.Key, m => new Vector2(Held(m.Value.X, -1f, 1f), Held(m.Value.Y, -1f, 1f)));
        return true;
    }

    private void DrawCardLooks(float bar)
    {
        if (Theme.SmallButton("Copy code##look"))
        {
            var name = lookName.Trim().Length > 0 ? lookName.Trim() : "Shared card";
            ImGui.SetClipboardText(ShareCodes.Make("card", new SharedLook(name, LookNow())));
            lookStatus = "Copied this card's code.";
        }

        ImGui.SameLine();
        if (Theme.SmallButton("Paste code##look"))
        {
            var shared = ShareCodes.Read<SharedLook>(ImGui.GetClipboardText(), "card");
            if (shared?.Data is { } data && UseLook(data))
            {
                var title = string.IsNullOrWhiteSpace(shared.Name) ? "Shared card" : shared.Name.Trim()[..Math.Min(shared.Name.Trim().Length, 40)];
                var name = title;
                for (var n = 2; config.CardLooks.ContainsKey(name); n++)
                    name = $"{title} {n}";
                config.CardLooks[name] = LookNow();
                saveConfig();
                lookStatus = $"Using and saved '{name}'.";
            }
            else
            {
                lookStatus = "The clipboard doesn't hold a card code.";
            }
        }

        if (lookStatus.Length > 0)
            ImGui.TextDisabled(lookStatus);

        ImGui.SetNextItemWidth(bar);
        ImGui.InputTextWithHint("##lookname", "Name for this appearance", ref lookName, 40);
        ImGui.SameLine();
        if (Theme.SmallButton("Save##look"))
        {
            var name = lookName.Trim();
            if (name.Length == 0)
                name = $"Appearance {config.CardLooks.Count + 1}";
            // The same name again replaces that look.
            config.CardLooks[name] = LookNow();
            lookName = string.Empty;
            saveConfig();
            log.Information("[Settings] Saved card appearance '{0}'.", name);
        }

        if (config.CardLooks.Count == 0)
            ImGui.TextDisabled("Nothing saved yet.");

        foreach (var (name, saved) in config.CardLooks.ToList())
        {
            if (ImGui.SmallButton($"x##dellook{name}"))
            {
                config.CardLooks.Remove(name);
                saveConfig();
                continue;
            }

            ImGui.SameLine();
            if (!ImGui.Selectable($"{name}##look", false, ImGuiSelectableFlags.DontClosePopups))
                continue;

            UseLook(saved);
            saveConfig();
            log.Information("[Settings] Using card appearance '{0}'.", name);
        }
    }

    // Set from the card's menu: parts are dragged instead of clicked while this is on.
    private bool cardMoving;
    private string cardDragged = string.Empty;

    private static readonly Vector4 DayWords = new(1f, 1f, 1f, 1f);
    private static readonly Vector4 WarmStroke = new(75f / 255f, 51f / 255f, 34f / 255f, 1f);   // #4B3322
    private static readonly Vector4 CardDayColour = new(1f, 0.94f, 0.84f, 1f), CardNightColour = new(0.16f, 0.14f, 0.30f, 1f);

    // The card's own font: Nunito unless another is picked.
    private Dalamud.Interface.ManagedFontAtlas.IFontHandle? CardFontHandle() =>
        Fonts.Get(config.CardFont == 0 ? Fonts.Nunito : config.CardFont, config.CardTextPercent);

    private string menuPart = string.Empty;

    // The card as last drawn, and each part's unmoved place, place and size.
    private Vector2 cardMin, cardSize;
    private int cardKey;
    private readonly Dictionary<string, (Vector2 Base, Vector2 At, Vector2 Size)> partSpots = new();

    // Arrows that nudge one part of the card a step at a time; held down they keep going.
    // The pixel self's saved spot for the card as it is now, and where it stands, as shares of the card.
    private string meKey = string.Empty;
    private Vector2 meShare;

    private void DrawMoveButtons(string part)
    {
        if (!partSpots.TryGetValue(part, out var spot) || cardSize.X <= 0f || cardSize.Y <= 0f)
            return;

        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var key = part == "me" ? meKey : $"{cardKey}:{part}";
        // Where its top left corner is, counted from the card's.
        var from = (spot.At - cardMin) / scale;

        // Counted from where it shows, so pressing against an edge stores nothing extra to undo.
        var low = part == "me" ? cardWholeMin - (spot.Size * 0.4f) : cardMin + new Vector2(2f * scale);
        var high = Vector2.Max(low, part == "me" ? cardWholeMax - (spot.Size * 0.35f) : cardMin + cardSize - spot.Size - new Vector2(2f * scale));
        void Put(Vector2 to)
        {
            to = Vector2.Clamp(to, low, high);
            config.CardMoves[key] = (to - spot.Base) / cardSize;
            partSpots[part] = (spot.Base, to, spot.Size);
        }

        Looks.Section("Position", "move it with the arrows or bars", "dot", true);
        // Shift makes the arrows step by 10.
        var (least, most) = ((low - cardMin) / scale, (high - cardMin) / scale);
        var (x, y) = ((int)MathF.Round(from.X), (int)MathF.Round(from.Y));
        if (Sliders.Pad("cardmove", ref x, ref y, (int)MathF.Ceiling(least.X), (int)most.X, (int)MathF.Ceiling(least.Y), (int)most.Y,
                ImGui.GetIO().KeyShift ? 10 : 1, out var done))
            Put(cardMin + (new Vector2(x, y) * scale));
        if (done)
            saveConfig();

        if (config.CardMoves.ContainsKey(key))
        {
            if (Theme.SmallButton("Put back##cardmove"))
            {
                config.CardMoves.Remove(key);
                saveConfig();
            }
        }

        Looks.End();
    }

    private void DrawCoordsOptions()
    {
        var width = ImGui.GetFontSize() * 9f;
        TabRow("coords", "Appearance");
        Looks.Next = new()
        {
            Size = config.CardCoordsSize, Colour = config.CardCoordsColour ?? config.CardDayText ?? DayWords,
            Stroke = config.CardCoordsEdge ?? config.CardTextEdge ?? WarmStroke, StrokeWidth = config.CardCoordsEdgeWidth ?? config.CardTextEdgeWidth,
            Font = config.Look("sky.coords").Font,
        };
        var show = Looks.Section("Coordinates", "where you are, on the card", "X Y", false, config.CardCoords, out var toggled);
        if (toggled)
        {
            config.CardCoords = show;
            saveConfig();
        }

        if (show)
        {
            var size = config.CardCoordsSize;
            if (Sliders.Int("Size %##coords", ref size, 60, 180, "%d", width + ImGui.GetFrameHeight(), out var sized, 100))
                config.CardCoordsSize = size;
            if (sized)
                saveConfig();

            var colour = config.CardCoordsColour ?? config.CardDayText ?? DayWords;
            if (Looks.Colour("Colour##coords", ref colour, ImGuiColorEditFlags.NoInputs))
            {
                config.CardCoordsColour = colour;
                saveConfig();
            }

            if (config.CardCoordsColour != null)
            {
                ImGui.SameLine();
                if (Theme.SmallButton("Usual##coordscolour"))
                {
                    config.CardCoordsColour = null;
                    saveConfig();
                }
            }
        }

        Looks.End();
        if (show)
        {
            DrawPartStroke("coords", config.CardCoordsEdge, config.CardCoordsEdgeWidth,
                (edge, thick) => (config.CardCoordsEdge, config.CardCoordsEdgeWidth) = (edge, thick));
        }
    }

    // One part's own stroke. Untouched, it follows the card's.
    private void DrawPartStroke(string id, Vector4? colour, float? own, Action<Vector4?, float?> set)
    {
        var thick = own ?? config.CardTextEdgeWidth;
        var picture = id == "coords" ? "X Y" : id == "cardtime" ? "1:27" : "Aa";
        Looks.Next = new() { Colour = Theme.Field, Stroke = colour ?? config.CardTextEdge ?? WarmStroke, StrokeWidth = Math.Max(thick, 0f) };
        var stroked = Looks.Section($"Outline##{id}".Split('#')[0], "the edge around those letters", picture, true, thick > 0f, out var toggled);
        if (toggled)
        {
            set(colour, stroked ? Math.Max(config.CardTextEdgeWidth, 1f) : 0f);
            saveConfig();
        }

        if (stroked)
        {
            var edge = colour ?? config.CardTextEdge ?? WarmStroke;
            if (Looks.Colour($"Colour##{id}edge", ref edge, ImGuiColorEditFlags.NoInputs))
            {
                set(edge, own);
                saveConfig();
            }

            var bar = (ImGui.GetFontSize() * 9f) + ImGui.GetFrameHeight();
            if (Sliders.Float($"Thickness##{id}edge", ref thick, 0.5f, 3f, "%.1f", bar, out var done, new Configuration().CardTextEdgeWidth))
                set(colour, thick);
            if (done)
                saveConfig();
        }

        Looks.End();
        if ((colour != null || own != null) && Theme.SmallButton($"Same as the card##{id}stroke"))
        {
            set(null, null);
            saveConfig();
        }
    }

    private void DrawZoneLook()
    {
        var width = ImGui.GetFontSize() * 9f;
        Looks.Next = new()
        {
            Size = config.CardZoneSize, Colour = config.CardZoneColour ?? config.CardDayText ?? DayWords,
            Stroke = config.CardZoneEdge ?? config.CardTextEdge ?? WarmStroke, StrokeWidth = config.CardZoneEdgeWidth ?? config.CardTextEdgeWidth,
            Font = config.Look("sky.zone").Font,
        };
        var show = Looks.Section("Zone name", "the place, on the card", "Aa", false, config.CardZone, out var toggled);
        if (toggled)
        {
            config.CardZone = show;
            saveConfig();
        }

        if (show)
        {
            var size = config.CardZoneSize;
            if (Sliders.Int("Size %##zonelook", ref size, 60, 150, "%d", width + ImGui.GetFrameHeight(), out var sized, 100))
                config.CardZoneSize = size;
            if (sized)
                saveConfig();

            var colour = config.CardZoneColour ?? config.CardDayText ?? DayWords;
            if (Looks.Colour("Colour##zonelook", ref colour, ImGuiColorEditFlags.NoInputs))
            {
                config.CardZoneColour = colour;
                saveConfig();
            }

            if (config.CardZoneColour != null)
            {
                ImGui.SameLine();
                if (Theme.SmallButton("Usual##zonecolour"))
                {
                    config.CardZoneColour = null;
                    saveConfig();
                }
            }
        }

        Looks.End();
        if (show)
        {
            DrawPartStroke("zonelook", config.CardZoneEdge, config.CardZoneEdgeWidth,
                (edge, thick) => (config.CardZoneEdge, config.CardZoneEdgeWidth) = (edge, thick));
        }
    }

    private void DrawZoneOptions()
    {
        var words = ZoneName(clientState.TerritoryType).Split(' ');
        var tab = TabRow("zone", "Appearance", "Lines");
        var lines = Math.Clamp(config.CardZoneLines, 1, 3);
        if (tab == 1)
        {
            Looks.Section("Lines", "how the zone's name is split", "Aa");
            foreach (var (count, label) in new[] { (1, "One"), (2, "Two"), (3, "Three") })
            {
                if (count > 1)
                    ImGui.SameLine(0f, 4f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
                if (!Theme.Button($"{label}##zonelines", default, on: lines == count))
                    continue;

                config.CardZoneLines = count;
                config.ZoneBreaks.Remove(clientState.TerritoryType);
                saveConfig();
            }

            // A one-word name has nowhere to break.
            if (words.Length > 1)
            {
                ImGui.Spacing();
                ImGui.TextColored(Theme.Muted, "Where this name breaks");
                var now = config.ZoneBreaks.GetValueOrDefault(clientState.TerritoryType);
                for (var at = 0; at < words.Length; at++)
                {
                    var label = at == 0 ? "Wherever it fits" : $"{string.Join(' ', words[..at])} / {string.Join(' ', words[at..])}";
                    if (!ImGui.Selectable($"{label}##zonebreak{at}", now == at, ImGuiSelectableFlags.DontClosePopups))
                        continue;

                    if (at == 0)
                        config.ZoneBreaks.Remove(clientState.TerritoryType);
                    else
                        config.ZoneBreaks[clientState.TerritoryType] = at;
                    saveConfig();
                }
            }

            Looks.End();
        }
        else
        {
            DrawZoneLook();
        }
    }

    private void DrawSkyCardMenu()
    {
        MenuDock.Next();
        if (!ImGui.BeginPopupContextItem("##skycardmenu"))
            return;

        using var plain = Fonts.Plain();

        if (menuPart is "time" or "zone" or "where" or "icon")
        {
            // Says what's being changed.
            ImGui.TextColored(Theme.AccentText, menuPart switch { "time" => "Editing: The time", "zone" => "Editing: Zone name", "icon" => "Editing: Weather icon", _ => "Editing: Coordinates" });
            ImGui.Separator();
            SkyPreview();
            DrawMoveButtons(menuPart);
            ImGui.Separator();
            if (menuPart == "time")
                DrawTimeOptions();
            else if (menuPart == "icon")
                DrawIconOptions();
            else if (menuPart == "where")
                DrawCoordsOptions();
            else
                DrawZoneOptions();
            if (MenuFoot("Puts this part of the card back as it started"))
                UsualCardPart(menuPart);
            plain?.Dispose();
            Hint.MenuRow();
            ImGui.EndPopup();
            return;
        }


        if (menuPart == "me" && config.CardMe)
        {
            MenuTitle("Editing: Your pixel self");
            SelfPreview();
            DrawSelfOptions();
            ImGui.Separator();
            if (MenuRow(Dalamud.Interface.FontAwesomeIcon.EyeSlash, "Hide your pixel self", danger: true))
            {
                config.CardMe = false;
                saveConfig();
            }

            if (MenuFoot("Puts your pixel self's choices back as they started"))
                UsualSelf();
            plain?.Dispose();
            Hint.MenuRow();
            ImGui.EndPopup();
            return;
        }

        if (menuPart == "sun" && config.CardSunMoon)
        {
            MenuTitle("Editing: Sun or moon");
            DrawMoveButtons("sun");
            ImGui.Separator();
        }
        else
        {
            MenuTitle("Editing: The card");
        }

        SkyPreview();
        DrawSkyCardOptions(true);
        ImGui.Separator();
        if (MenuRow(Dalamud.Interface.FontAwesomeIcon.EyeSlash, "Hide this card", danger: true))
        {
            // Settings, under Appearance, brings it back.
            config.SkyCard = false;
            saveConfig();
        }

        if (MenuFoot("Puts the card's look back as it started"))
            ResetCardLook();
        plain?.Dispose();
        Hint.MenuRow();
        ImGui.EndPopup();
    }

    /// <summary>What the card shows and how it looks; in its right-click menu and in Settings.</summary>
    public void DrawSkyCardOptions(bool inMenu = false)
    {
        void Toggle(string label, bool value, Action<bool> set)
        {
            if (!ImGui.Checkbox(label, ref value))
                return;
            set(value);
            saveConfig();
        }

        void Colour(string label, Vector4? value, Vector4 normal, Action<Vector4?> set)
        {
            var colour = value ?? normal;
            if (Looks.Colour(label, ref colour, ImGuiColorEditFlags.NoInputs))
            {
                set(colour);
                saveConfig();
            }

            if (Sliders.Reset(label))
            {
                set(null);
                saveConfig();
            }
        }

        var tab = TabRow("card", "Card", "Text", "Box", "Sky");
        var bar = 150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var fresh = new Configuration();
        // Shown as it's dragged, saved when let go.
        void Slide(string label, float value, float usual, float min, float max, string format, Action<float> set)
        {
            if (Sliders.Float(label, ref value, min, max, format, bar + ImGui.GetFrameHeight(), out var done, usual))
                set(value);
            if (done)
                saveConfig();
        }

        if (tab == 0)
        {
            Looks.Section("Layout", "where everything sits on the card", "box", true);
            ImGui.SetNextItemWidth(bar);
            var look = Math.Clamp(config.CardTemplate, 0, SkyTemplates.Count - 1);
            if (Chevrons.Combo("Template##card", ref look, SkyTemplates.Names))
            {
                config.CardTemplate = look;
                saveConfig();
            }

            if (look == SkyTemplates.Own)
            {
                ImGui.SetNextItemWidth(bar);
                var art = Math.Clamp(config.CardArt, 0, 4);
                if (Chevrons.Combo("Background##cardown", ref art, SkyTemplates.ArtNames))
                {
                    config.CardArt = art;
                    saveConfig();
                }

                if (config.CardSunMoon)
                {
                    ImGui.SetNextItemWidth(bar);
                    var style = Math.Clamp(config.CardSunStyle, 0, 3);
                    if (Chevrons.Combo("Sun style##cardown", ref style, SkyTemplates.SunNames))
                    {
                        config.CardSunStyle = style;
                        saveConfig();
                    }
                }

                Slide("Height##cardown", config.CardHeight, fresh.CardHeight, 2f, 8f, "%.1f", v => config.CardHeight = v);
            }

            ImGui.Checkbox("Move parts (drag them on the card)##card", ref cardMoving);
            if (config.CardMoves.Keys.Any(k => k.StartsWith($"{look}:", StringComparison.Ordinal))
                && ImGui.Selectable("Put the parts back##card", false, ImGuiSelectableFlags.DontClosePopups))
            {
                foreach (var key in config.CardMoves.Keys.Where(k => k.StartsWith($"{look}:", StringComparison.Ordinal)).ToList())
                    config.CardMoves.Remove(key);
                saveConfig();
            }

            Looks.End();
            if (Theme.Group("Saved appearances##cardlooks"))
            {
                DrawCardLooks(bar);
                Theme.EndGroup();
            }

            if (Theme.Group("Show##cardshow"))
            {
                Toggle("Sun and moon##card", config.CardSunMoon, v => config.CardSunMoon = v);
                Toggle("Your pixel self##card", config.CardMe, v => config.CardMe = v);
                Toggle("Weather animation##card", config.CardAnimation, v => config.CardAnimation = v);
                Toggle("Eorzea time##card", config.CardTime, v => config.CardTime = v);
                Toggle("Weather icon##card", config.CardWeather, v => config.CardWeather = v);
                Toggle("Zone name##card", config.CardZone, v => config.CardZone = v);
                Toggle("Coordinates##card", config.CardCoords, v => config.CardCoords = v);
                Theme.EndGroup();
            }

            if (config.CardWeather && Theme.Group("The weather icon"))
            {
                DrawIconOptions();
                Theme.EndGroup();
            }

            if (config.CardCoords && Theme.Group("The coordinates"))
            {
                DrawCoordsOptions();
                Theme.EndGroup();
            }

            if (config.CardZone && Theme.Group("The zone name"))
            {
                DrawZoneOptions();
                Theme.EndGroup();
            }

            if (Theme.Group("The time and timers"))
            {
                DrawTimeOptions();
                Theme.EndGroup();
            }
        }

        if (tab == 1)
        {
            Looks.Next = new()
            {
                Size = config.CardTextPercent * 100 / 125, Colour = config.CardDayText ?? DayWords, Stroke = config.CardTextEdge ?? WarmStroke,
                StrokeWidth = config.CardTextEdgeWidth, Font = config.CardFont, Weight = config.CardTextWeight,
            };
            Looks.Section("Words", "all the writing on the card", "Aa");
            ImGui.SetNextItemWidth(bar);
            var face = config.CardFont;
            if (Fonts.Combo("Font##card", ref face, "Nunito"))
            {
                config.CardFont = face;
                saveConfig();
            }

            // In pixels: type it or step it. Saved as a share of the usual size, so it follows your interface scale.
            var usual = Plugin.PluginInterface.UiBuilder.DefaultFontSpec.SizePx;
            var pixels = (int)Math.Round(usual * config.CardTextPercent / 100f);
            ImGui.SetNextItemWidth(bar);
            if (ImGui.InputInt("Size (px)##cardtext", ref pixels, 1, 4, default, ImGuiInputTextFlags.EnterReturnsTrue))
            {
                config.CardTextPercent = (int)Math.Round(Math.Clamp(pixels, 10, 40) * 100f / usual);
                saveConfig();
            }

            if (Sliders.Reset("cardtextsize"))
            {
                config.CardTextPercent = new Configuration().CardTextPercent;
                saveConfig();
            }

            Toggle("Easier to read (shade behind text)##card", config.CardShade, v => config.CardShade = v);
            Slide("Weight##cardtext", config.CardTextWeight, fresh.CardTextWeight, 0f, 2f, config.CardTextWeight <= 0f ? "Normal" : "+%.1f", v => config.CardTextWeight = v);

            Looks.End();

            Looks.Next = new() { Colour = Theme.Field, Stroke = config.CardTextEdge ?? WarmStroke, StrokeWidth = config.CardTextEdgeWidth };
            var lined = Looks.Section("Text outline", "the edge around the writing", "Aa", true, config.CardTextEdgeWidth > 0f, out var flipped);
            if (flipped)
            {
                config.CardTextEdgeWidth = lined ? 1f : 0f;
                saveConfig();
            }

            if (lined)
            {
                Colour("Colour##cardstroke", config.CardTextEdge, WarmStroke, v => config.CardTextEdge = v);
                Slide("Thickness##cardtext", config.CardTextEdgeWidth, fresh.CardTextEdgeWidth, 0.5f, 3f, "%.1f", v => config.CardTextEdgeWidth = v);
            }

            Looks.End();

            Looks.Next = new() { Colour = config.CardDayText ?? DayWords, Stroke = config.CardNightText, StrokeWidth = 1f };
            Looks.Section("Word colours", "the writing, by day and by night", "Aa");
            Colour("Day text##card", config.CardDayText, DayWords, v => config.CardDayText = v);
            Colour("Night text##card", config.CardNightText, new Vector4(0.95f, 0.93f, 1f, 1f), v => config.CardNightText = v);
            Looks.End();
        }

        if (tab == 2)
        {
            Looks.Next = new() { Colour = config.CardDay ?? CardDayColour, Rounding = config.CardRounding };
            Looks.Section("Background", "behind everything on the card", "box");
            Colour("Day##card", config.CardDay, CardDayColour, v => config.CardDay = v);
            Colour("Night##card", config.CardNight, CardNightColour, v => config.CardNight = v);
            Looks.End();

            Looks.Next = new() { Colour = config.CardEdge ?? Theme.Pink, Thickness = config.CardEdgeWidth, Rounding = config.CardRounding };
            var edged = Looks.Section("Border", "the line around the card", "box", true, config.CardBorder, out var flipped);
            if (flipped)
            {
                config.CardBorder = edged;
                saveConfig();
            }

            if (edged)
            {
                Colour("Colour##cardborder", config.CardEdge, Theme.Pink, v => config.CardEdge = v);
                Slide("Thickness##cardedge", config.CardEdgeWidth, fresh.CardEdgeWidth, 0.5f, 5f, "%.1f", v => config.CardEdgeWidth = v);
            }

            Looks.End();

            Looks.Next = new() { Rounding = config.CardRounding, Thickness = 2f };
            // Off is square corners.
            var rounded = Looks.Section("Rounded corners", "how round the card is", "box", true, config.CardRounding > 0f, out var turned);
            if (turned)
            {
                config.CardRounding = rounded ? fresh.CardRounding : 0f;
                saveConfig();
            }

            if (rounded)
                Slide("Roundness##card", config.CardRounding, fresh.CardRounding, 1f, 24f, "%.0f", v => config.CardRounding = v);
            Looks.End();
        }

        if (tab == 3)
        {
            Looks.Section("Sky and weather", "what's drawn behind the words", "box");
            var sky = Math.Clamp(config.CardSky, 0, 2);
            ImGui.SetNextItemWidth(bar);
            if (Chevrons.Combo("Sky##cardsky", ref sky, "Follows the time\0Always day\0Always night\0"))
            {
                config.CardSky = sky;
                saveConfig();
            }

            var names = CardWeathers();
            var kept = names.FindIndex(w => w.Id == config.CardFixedWeather);
            ImGui.SetNextItemWidth(bar);
            if (Chevrons.BeginCombo("Weather##cardweather", kept < 0 ? "Follows the zone" : names[kept].Name))
            {
                if (ImGui.Selectable("Follows the zone", kept < 0))
                {
                    config.CardFixedWeather = 0;
                    saveConfig();
                }

                foreach (var (id, name) in names)
                {
                    if (ImGui.Selectable($"{name}##cw{id}", id == config.CardFixedWeather))
                    {
                        config.CardFixedWeather = id;
                        saveConfig();
                    }
                }

                ImGui.EndCombo();
            }

            Looks.End();
        }

        if (tab == 3 && Theme.Group("Debug##carddebug"))
        {
            DrawSkyDebug();
            Theme.EndGroup();
        }

        // A menu has this as its "Reset to default" button.
        if (inMenu)
            return;

        ImGui.Separator();
        if (ImGui.Selectable("Reset appearance##card", false, ImGuiSelectableFlags.DontClosePopups))
            ResetCardLook();
    }

    private void ResetCardLook()
    {
        config.CardDay = config.CardNight = config.CardDayText = config.CardNightText = config.CardEdge = config.CardTextEdge = null;
        (config.CardFont, config.CardTextPercent, config.CardTextEdgeWidth, config.CardEdgeWidth, config.CardRounding) = (0, 125, 1f, 1.4f, 10f);
        config.CardTextWeight = 0f;
        config.CardShade = false;
        config.CardClocks = 0;
        (config.CardClock, config.Card12Hour, config.CardSeconds, config.CardClockName, config.CardTimeSize, config.CardTimeColour, config.CardTimers) = (0, false, false, true, 100, null, 0);
        (config.CardTimeEdge, config.CardTimeEdgeWidth) = (null, null);
        (config.CardCoordsSize, config.CardCoordsColour, config.CardCoordsEdge, config.CardCoordsEdgeWidth) = (100, null, null, null);
        ResetWeatherIcon();
        (config.CardZoneSize, config.CardZoneColour, config.CardZoneEdge, config.CardZoneEdgeWidth) = (100, null, null, null);
        config.CardZoneLines = 2;
        config.ZoneBreaks.Clear();
        (config.CardSky, config.CardFixedWeather) = (0, 0u);
        saveConfig();
    }


    private unsafe void OpenOwnMap()
    {
        var map = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentMap.Instance();
        if (map != null)
            map->OpenMap(clientState.MapId, clientState.TerritoryType);
    }

    // For trying the card out: a made-up time and weather shown in place of the real ones. Never saved.
    private bool skyPreview, previewCycle;
    private int previewMinute = 720;
    private uint previewWeather = 1;
    private double previewStep;
    private List<(uint Id, string Name)>? previewWeathers;

    // Every kind of weather once, by name.
    private List<(uint Id, string Name)> CardWeathers() => previewWeathers ??= dataManager.GetExcelSheet<Lumina.Excel.Sheets.Weather>()
        .Select(w => (w.RowId, Name: w.Name.ExtractText())).Where(w => w.Name.Length > 0)
        .GroupBy(w => w.Name).Select(g => g.First()).ToList();

    private void DrawSkyDebug()
    {
        previewWeathers = CardWeathers();
        var at = Math.Max(previewWeathers.FindIndex(w => w.Id == previewWeather), 0);

        ImGui.Checkbox("Preview a time and weather##skydebug", ref skyPreview);
        if (!skyPreview)
            return;

        ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        ImGui.SliderInt("##previewtime", ref previewMinute, 0, 1439, $"ET {previewMinute / 60:00}:{previewMinute % 60:00}");
        ImGui.SetNextItemWidth(150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (Chevrons.BeginCombo("##previewweather", previewWeathers[at].Name))
        {
            foreach (var (id, name) in previewWeathers)
            {
                if (ImGui.Selectable($"{name}##w{id}", id == previewWeather))
                    previewWeather = id;
            }

            ImGui.EndCombo();
        }

        var step = 0;
        if (Theme.SmallButton("Previous##skyweather"))
            step = -1;
        ImGui.SameLine();
        if (Theme.SmallButton("Next##skyweather"))
            step = 1;
        ImGui.Checkbox("Go through them all, 3 s each##skydebug", ref previewCycle);
        if (previewCycle && ImGui.GetTime() - previewStep > 3)
        {
            step = 1;
            previewStep = ImGui.GetTime();
        }

        if (step != 0)
            previewWeather = previewWeathers[(at + step + previewWeathers.Count) % previewWeathers.Count].Id;
        ImGui.TextDisabled($"{at + 1} of {previewWeathers.Count}");
    }
}
