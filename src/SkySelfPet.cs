using System;
using System.Linq;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;

namespace MapSidebar;

// The pixel you as a little pet: clicked for a reaction, dragged off the card to stand anywhere on screen.
public sealed partial class MapSidebarWindow
{
    private enum SelfTrick { Heart, Wave, Cheer, Spin, Sparkle }

    private const double TrickTime = 1.6;

    private SelfTrick selfTrick;
    private double selfTrickAt = -10;
    private readonly Random selfChance = new();
    private bool petHeld;
    private bool selfSitting;
    // The card's edges and how round its corners are, while your pixel self is kept inside it.
    private (Vector2 Min, Vector2 Max, float Round)? selfWithin;
    // The card with its timer rows, as last drawn.
    private Vector2 cardWholeMin, cardWholeMax;

    // False for a square of it that falls outside the card's rounded corners.
    private bool SelfShows(Vector2 centre)
    {
        if (selfWithin is not var (min, max, round))
            return true;

        var nearest = Vector2.Clamp(centre, min + new Vector2(round), Vector2.Max(min + new Vector2(round), max - new Vector2(round)));
        return centre.X >= min.X && centre.Y >= min.Y && centre.X < max.X && centre.Y < max.Y && Vector2.Distance(centre, nearest) <= round + 0.5f;
    }
    private SelfView selfSatView;
    private bool petDragged;
    private Vector2 petFrom;
    private Vector2 petGrip;
    // Where on it you took hold, counted from its spot on the card.
    private Vector2 petCardGrip;
    // When its options were last on screen.
    private double selfOptionsAt = -1;

    private void PetGrab(Vector2 shownAt)
    {
        petHeld = true;
        petDragged = false;
        petFrom = ImGui.GetMousePos();
        petGrip = petFrom - shownAt;
        petCardGrip = partSpots.TryGetValue("me", out var spot) ? petFrom - spot.At : petGrip;
    }

    // Puts it on the card, no farther past an edge than it can show, so nothing extra is ever stored to drag back.
    private void PetOnCard(Vector2 to)
    {
        if (!partSpots.TryGetValue("me", out var spot) || cardSize.X <= 0f || cardSize.Y <= 0f)
            return;

        var low = cardWholeMin - (spot.Size * 0.4f);
        to = Vector2.Clamp(to, low, Vector2.Max(low, cardWholeMax - (spot.Size * 0.35f)));
        config.CardMoves[meKey] = (to - spot.Base) / cardSize;
        partSpots["me"] = (spot.Base, to, spot.Size);
    }

    // Follows the mouse once it has moved a little; let go without moving and that was a click.
    private void PetFollow()
    {
        if (!petHeld)
            return;

        var mouse = ImGui.GetMousePos();
        if (!petDragged && Vector2.Distance(mouse, petFrom) > 4f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale)
            petDragged = true;
        var overCard = mouse.X >= cardWholeMin.X && mouse.Y >= cardWholeMin.Y && mouse.X < cardWholeMax.X && mouse.Y < cardWholeMax.Y;
        if (petDragged && !config.CardMeFree && (config.CardMeInside || overCard) && cardSize.X > 0f)
        {
            // Over the card (or kept inside it), dragging moves it about there; pulled off the card, it goes free.
            // It stays under the mouse where you took hold of it.
            PetOnCard(mouse - petCardGrip);
        }
        else if (petDragged)
        {
            var (from, over) = PetGround();
            config.CardMeFree = true;
            PetPut(mouse - petGrip - from, over);
        }

        if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            return;

        petHeld = false;
        if (petDragged)
        {
            saveConfig();
            return;
        }

        // Never the same one twice running.
        var tricks = Enum.GetValues<SelfTrick>().Length;
        selfTrick = (SelfTrick)(((int)selfTrick + 1 + selfChance.Next(tricks - 1)) % tricks);
        selfTrickAt = ImGui.GetTime();
    }

    // Its size off the card.
    private Vector2 PetSize() => new Vector2(SelfWide, SelfHigh) * Math.Max(1f, config.CardMeZoom * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);

    // Stores a spot off the card, counted from the top left of what it's placed against.
    private void PetPut(Vector2 to, Vector2 over)
    {
        var spot = Vector2.Clamp(to, Vector2.Zero, Vector2.Max(over - PetSize(), Vector2.Zero)) / over;
        if (config.CardMeOnMap)
            config.CardMeMapSpot = spot;
        else
            config.CardMeSpot = spot;
    }

    // Arrows and sliders for it off the card.
    private void DrawPetMove()
    {
        var (_, over) = PetGround();
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var room = Vector2.Max(over - PetSize(), Vector2.Zero);
        var now = Vector2.Clamp((config.CardMeOnMap ? config.CardMeMapSpot : config.CardMeSpot) * over, Vector2.Zero, room) / scale;
        var (x, y) = ((int)MathF.Round(now.X), (int)MathF.Round(now.Y));
        Looks.Section("Position", "move it with the arrows or bars", "dot", true);
        // Shift makes the arrows step by 10.
        if (Sliders.Pad("petmove", ref x, ref y, 0, (int)(room.X / scale), 0, (int)(room.Y / scale), ImGui.GetIO().KeyShift ? 10 : 1, out var done))
            PetPut(new Vector2(x, y) * scale, over);
        if (done)
            saveConfig();
        Looks.End();
    }

    // A big dot on its middle, while the mouse is on it, you're dragging it or its options are open.
    private void DrawPetMiddle(Vector2 at, float pixel)
    {
        var size = new Vector2(SelfWide, SelfHigh) * pixel;
        var mouse = ImGui.GetMousePos();
        var over = ImGui.IsWindowHovered() && mouse.X >= at.X && mouse.Y >= at.Y && mouse.X < at.X + size.X && mouse.Y < at.Y + size.Y;
        if (!over && !petHeld && ImGui.GetTime() - selfOptionsAt > 0.1)
            return;

        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var draw = ImGui.GetForegroundDrawList();
        draw.AddCircleFilled(at + (size / 2f), 6f * scale, ImGui.GetColorU32(Theme.Pink));
        draw.AddCircle(at + (size / 2f), 6f * scale, ImGui.GetColorU32(Vector4.One), 0, 2f * scale);
    }

    // What it's placed against off the card: the map when locked to it, else the whole screen.
    private (Vector2 From, Vector2 Size) PetGround()
    {
        if (config.CardMeOnMap && TryGetMapRect(out var mapPos, out var mapSize))
        {
            var (min, max) = overlay.ViewRect() ?? (mapPos, mapPos + mapSize);
            return (min, Vector2.Max(max - min, Vector2.One));
        }

        var screen = ImGui.GetMainViewport();
        return (screen.Pos, screen.Size);
    }

    /// <summary>The pixel you when it's off the card: only with the map open, unless told to stay.</summary>
    public void DrawFreePet()
    {
        PetFollow();
        if (!Enabled || !config.CardMe || !config.CardMeFree || objectTable.LocalPlayer is not { } player
            || ((!config.CardMeStays || config.CardMeOnMap) && !TryGetMapRect(out _, out _)) || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.WatchingCutscene])
            return;

        var (from, over) = PetGround();
        var pixel = Math.Max(1f, config.CardMeZoom * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        var size = new Vector2(SelfWide, SelfHigh) * pixel;
        // Never off the edge, whatever the size or the screen it was left on.
        var at = from + Vector2.Clamp((config.CardMeOnMap ? config.CardMeMapSpot : config.CardMeSpot) * over, Vector2.Zero, Vector2.Max(over - size, Vector2.Zero));

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        ImGui.SetNextWindowPos(at);
        ImGui.SetNextWindowSize(size);
        var open = ImGui.Begin("##selfpet", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove);
        ImGui.PopStyleVar(2);
        if (open)
        {
            // In front of other windows, so it can't get lost behind one; its own menu still opens over it.
            if (!ImGui.IsPopupOpen("##selfpetmenu"))
                ImGuiP.BringWindowToDisplayFront(ImGuiP.GetCurrentWindow());
            ImGui.SetCursorScreenPos(at);
            ImGui.InvisibleButton("##selfpetgrab", size);
            var hovered = ImGui.IsItemHovered();
            if (ImGui.IsItemActivated())
                PetGrab(at);
            if (hovered && ImGui.IsMouseReleased(ImGuiMouseButton.Right))
                ImGui.OpenPopup("##selfpetmenu");

            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRectFullScreen();
            DrawPet(draw, player, at, pixel, 5f * pixel, SelfWet(), 1f, petDragged && petHeld);
            draw.PopClipRect();

            if (ImGui.BeginPopup("##selfpetmenu"))
            {
                using var plain = Fonts.Plain();
                ImGui.TextColored(Theme.AccentText, "Your pixel self");
                SelfPreview();
                DrawSelfOptions();
                if (ImGui.Selectable("Hide it##selfpet"))
                {
                    config.CardMe = false;
                    saveConfig();
                }

                if (MenuFoot("Puts your pixel self's choices back as they started"))
                    UsualSelf();
                plain?.Dispose();
                Hint.MenuRow();
                ImGui.EndPopup();
            }
        }

        ImGui.End();
    }

    private unsafe bool SelfWet()
    {
        var weathers = FFXIVClientStructs.FFXIV.Client.Game.WeatherManager.Instance();
        if (weathers == null)
            return false;

        var kind = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Weather>(Dalamud.Game.ClientLanguage.English)
            .GetRowOrDefault(weathers->GetCurrentWeather())?.Name.ExtractText() ?? string.Empty;
        return kind.Contains("Rain", StringComparison.OrdinalIgnoreCase) || kind.Contains("Shower", StringComparison.OrdinalIgnoreCase);
    }

    // Whatever it's up to right now, at home on the card or out on the screen. Returns where it ended up.
    // Set once anything has been drawn, so switching off never loads the drawings just to clear them.
    private bool selfKept;
    private const double FallTime = 2.8;
    private double selfFallAt = -FallTime;
    private string selfTrouble = string.Empty;
    private string selfTroubleSaid = string.Empty;

    // Lantern can't do something, or a job ended on an error: your pixel self topples over.
    private void WatchTrouble()
    {
        // Switched off, your pixel self costs nothing: nothing watched, and its kept pictures let go.
        if (!config.CardMe)
        {
            if (selfKept)
                SelfSprite.Forget();
            selfKept = false;
            return;
        }

        static bool Bad(string text) => text.Length > 0 && !text.EndsWith("...", StringComparison.Ordinal)
            && !text.StartsWith("Waiting", StringComparison.Ordinal);
        var problem = new[]
        {
            farm.Name != null ? farm.Problem : string.Empty, gather.Active ? gather.Problem : string.Empty,
            fish.Active ? fish.Problem : string.Empty, Fates.Active ? Fates.Problem : string.Empty, stuckReason,
        }.FirstOrDefault(Bad) ?? string.Empty;
        // What it says after ending by itself, when that's bad news.
        var said = new[] { "stopped:", "couldn't", "can't", "Can't", "Didn't", "no spot", "no spawn" }.Any(navStatus.Contains) ? navStatus : string.Empty;

        var fresh = (problem.Length > 0 && problem != selfTrouble) || (said.Length > 0 && said != selfTroubleSaid);
        (selfTrouble, selfTroubleSaid) = (problem, said);
        var time = ImGui.GetTime();
        // Not over and over while the same trouble flickers.
        if (!fresh || time - selfFallAt < 8)
            return;

        selfFallAt = time;
        log.Information("[Sky] Trouble: your pixel self falls over.");
    }

    // How far over it is, a quarter turn when flat: down quickly, a moment there, and up again.
    private float SelfTipped(double time)
    {
        // Flat on its back for as long as you are.
        if (selfDead)
            return MathF.PI / 2f;

        var into = time - selfFallAt;
        if (into < 0 || into >= FallTime)
            return 0f;

        var far = into < 0.35 ? (float)(into / 0.35) * (float)(into / 0.35)
            : into < FallTime - 0.5 ? 1f : (float)((FallTime - into) / 0.5);
        return far * MathF.PI / 2f;
    }

    private Vector2 DrawPet(ImDrawListPtr draw, IPlayerCharacter player, Vector2 at, float pixel, float room, bool wet, float alpha, bool still)
    {
        LookAtSelf(player);
        selfKept = true;
        // Out whenever yours is, and for as long as Lantern is hunting, gathering or fishing for you, the way there too.
        selfArmed = player.StatusFlags.HasFlag(Dalamud.Game.ClientState.Objects.Enums.StatusFlags.WeaponOut)
            || farm.Name != null || gather.Active || fish.Active || Fates.Active;
        WatchMore(player);
        WatchCards();
        WatchFate();
        WatchFight(player);
        WatchFishing();
        var time = ImGui.GetTime();
        var into = time - selfTrickAt;
        var playing = into < TrickTime && !still && !selfDead;
        // Asleep while you're away, and sitting or dozing when you are.
        SelfDoing? lazing = SelfAway() ? SelfDoing.Sleep : SelfResting(player);
        var work = still || playing || lazing != null ? SelfWork.None : WorkNow();
        var pose = lazing is { } resting && !playing ? new SelfPose(resting, time, 0f, false, false, false)
            : playing ? TrickPose(into)
            : work == SelfWork.None && config.CardMeWalk && !still && SelfMoving(player)
                ? SelfShuffle(time, Math.Clamp(room, 0f, 5f * pixel))
            : work == SelfWork.None ? SelfNow(time, wet, config.CardMeWalk && !still && SelfTravelling())
            // Going over to the rock or monster takes a few steps.
            // A FATE needs room for the desk as well.
            : WorkPose(Math.Clamp(room - ((work is SelfWork.Cards or SelfWork.Fate ? 18f : 10f) * pixel), 0f, SelfWide * pixel), pixel * 12f);
        // Sat down in game it sits too, facing you or at three quarters, picked as it sits.
        var sat = lazing == SelfDoing.Sit;
        if (sat && !selfSitting)
            selfSatView = selfChance.Next(2) == 0 ? SelfView.Usual : SelfView.Angle;
        selfSitting = sat;
        if (sat)
            pose = pose with { Side = false, Left = false, View = selfSatView };

        // On a mount it needs none: it floats by itself among stars, and leans into it when you're on the move.
        var flying = condition[ConditionFlag.Mounted] && !still;
        if (flying)
        {
            selfSitting = false;
            pose = config.CardMeWalk && SelfMoving(player)
                ? SelfShuffle(time, Math.Clamp(room, 0f, 5f * pixel)) with { Flying = true }
                : new SelfPose(SelfDoing.Stand, time, 0f, false, false, false, SelfWork.None, SelfView.Usual, true);
        }

        if ((work == SelfWork.Fight && SelfWinning || work == SelfWork.Fish && SelfLanded
                || work == SelfWork.Cards && SelfMatchOver && selfMatchWon || work == SelfWork.Fate && SelfFateOver && selfFateWon || work == SelfWork.Craft && SelfMade
                || SelfLevelled && work == SelfWork.None) && !pose.Walking)
            pose = pose with { Doing = SelfDoing.Cheer };

        var shown = at + new Vector2(pose.Offset, 0f);
        // Two hops for joy, or one big one.
        var hop = !playing || flying ? 0f
            : selfTrick == SelfTrick.Heart && into < 0.6 ? MathF.Sin((float)(into / 0.6) * MathF.PI) * 4f
            : selfTrick == SelfTrick.Cheer && into < 0.8 ? MathF.Abs(MathF.Sin((float)(into / 0.4) * MathF.PI)) * 2f
            : 0f;
        var fighting = pose.Work == SelfWork.Fight;
        if (fighting && SelfWinning)
            hop = MathF.Abs(MathF.Sin((float)(time - selfWonAt) * 6f)) * 3f;
        if (pose.Work == SelfWork.Cards && SelfMatchOver && selfMatchWon)
            hop = MathF.Abs(MathF.Sin((float)(time - selfMatchOverAt) * 6f)) * 3f;
        if (pose.Work == SelfWork.Fate && SelfFateOver && selfFateWon)
            hop = MathF.Abs(MathF.Sin((float)(time - selfFateOverAt) * 6f)) * 3f;
        var feet = shown - new Vector2(0f, MathF.Round(hop * pixel));
        // Knocked back as the creature's blow lands.
        if (fighting && !selfDead && !SelfWinning && SelfHurt(pose.Into))
            feet.X += 2f * pixel;
        // A creature stands in front of you; rocks, trees and water behind.
        if (!fighting && pose.Work != SelfWork.Cards)
            DrawSelfProp(draw, shown, pixel, pose, alpha);
        if (flying)
        {
            var lift = MathF.Round((5f + (MathF.Sin((float)time * 2.2f) * 1.5f)) * pixel);
            var up = feet - new Vector2(0f, lift);
            DrawParcel(draw, up, pixel, pose, alpha, strap: false);
            DrawSelf(draw, up, pixel, pose, wet, alpha);
            DrawParcel(draw, up, pixel, pose, alpha, strap: true);
            DrawFlyingStars(draw, shown - new Vector2(0f, lift), pixel, time, alpha);
        }
        else
        {
            DrawParcel(draw, feet, pixel, pose, alpha, strap: false);
            DrawSelf(draw, feet, pixel, pose, wet, alpha);
            DrawParcel(draw, feet, pixel, pose, alpha, strap: true);
        }

        if (fighting)
            DrawSelfProp(draw, shown, pixel, pose, alpha);
        if (pose.Work == SelfWork.Cards && !pose.Walking)
            DrawCardDesk(draw, shown, pixel, pose, alpha);
        if (pose.Work == SelfWork.Fate && !pose.Walking)
            DrawFateBanner(draw, shown, pixel, pose, alpha);
        if (pose.Work == SelfWork.Craft)
            DrawMade(draw, shown, pixel, alpha);
        if (pose.Work == SelfWork.None && !flying && !selfDead)
            DrawBoxes(draw, shown, pixel, alpha);
        DrawLevelUp(draw, shown, pixel, alpha);
        if (pose.Work == SelfWork.Fish)
            DrawCatch(draw, shown, pixel, alpha);
        if (!pose.Walking)
            DrawSelfWord(draw, shown, pixel, alpha, pose.Work);

        if (playing)
            DrawTrickExtras(draw, shown, pixel, into, alpha);
        DrawPetMiddle(shown, pixel);
        return shown;
    }

    // Little stars round about and under its feet, twinkling in turn.
    private void DrawFlyingStars(ImDrawListPtr draw, Vector2 at, float pixel, double time, float alpha)
    {
        var cells = new Dictionary<(int, int), Vector3>();
        var middle = (SelfIn + 8) * 2;
        var places = new[] { (-15, 8), (13, 14), (-12, 32), (11, 36), (-1, 44) };
        for (var i = 0; i < places.Length; i++)
        {
            if ((int)((time * 4) + i) % 4 == 0)
                continue;
            var (x, y) = places[i];
            var drift = (int)Math.Round(Math.Sin((time * 1.7) + (i * 2.1)) * 2);
            foreach (var (dx, dy) in new[] { (2, 0), (1, 1), (2, 1), (3, 1), (0, 2), (1, 2), (2, 2), (3, 2), (4, 2), (1, 3), (2, 3), (3, 3), (2, 4) })
                cells[(middle + x + dx, y + drift + dy)] = new Vector3(1f, 0.84f, 0.4f);
        }

        DrawCells(draw, at, pixel / 2f, cells, alpha);
    }

    private SelfPose TrickPose(double into)
    {
        var time = ImGui.GetTime();
        if (selfTrick == SelfTrick.Wave)
            return new SelfPose(SelfDoing.Wave, into, 0f, false, false, false);
        if (selfTrick == SelfTrick.Cheer)
            return new SelfPose(SelfDoing.Cheer, into, 0f, false, false, false);
        if (selfTrick == SelfTrick.Spin && into < 1.0)
        {
            // Once or twice round: front, side, back, other side.
            return ((int)(into / 0.11) % 4) switch
            {
                1 => new SelfPose(SelfDoing.Stand, time, 0f, true, false, false),
                2 => new SelfPose(SelfDoing.Stand, time, 0f, false, false, false, SelfWork.None, SelfView.Back),
                3 => new SelfPose(SelfDoing.Stand, time, 0f, true, true, false),
                _ => new SelfPose(SelfDoing.Stand, time, 0f, false, false, false),
            };
        }

        return new SelfPose(SelfDoing.Stand, time, 0f, false, false, false);
    }

    private void DrawTrickExtras(ImDrawListPtr draw, Vector2 at, float pixel, double into, float alpha)
    {
        var fine = pixel / 2f;
        var cells = new Dictionary<(int, int), Vector3>();
        void Stamp(string[] art, int x, int y, Vector3 colour)
        {
            for (var row = 0; row < art.Length; row++)
                for (var col = 0; col < art[row].Length; col++)
                    if (art[row][col] != '.')
                        cells[(x + col, y + row)] = art[row][col] == 'w' ? new Vector3(1f, 0.93f, 0.97f) : colour;
        }

        var rise = (int)(into * 9);
        var middle = (SelfIn + 8) * 2;
        var pink = new Vector3(1f, 0.42f, 0.62f);
        var gold = new Vector3(1f, 0.86f, 0.4f);
        switch (selfTrick)
        {
            case SelfTrick.Heart:
                Stamp(new[] { ".##.##.", "#w#####", "#######", ".#####.", "..###..", "...#..." }, middle - 3, 4 - rise, pink);
                break;
            case SelfTrick.Wave:
                Stamp(new[] { "..##", "..#.", "..#.", "###.", "###." }, middle + 8, 12 - (rise / 2), new Vector3(0.55f, 0.8f, 1f));
                break;
            case SelfTrick.Cheer:
            case SelfTrick.Sparkle:
            case SelfTrick.Spin:
                var star = new[] { "..#..", "..#..", "##w##", "..#..", "..#.." };
                // They twinkle in turn.
                for (var i = 0; i < 4; i++)
                {
                    if ((int)((into * 6) + i) % 3 == 0)
                        continue;
                    var (x, y) = i switch { 0 => (-14, 6), 1 => (10, 2), 2 => (-12, 24), _ => (12, 20) };
                    Stamp(star, middle + x, y - (rise / 3), i % 2 == 0 ? gold : pink);
                }

                break;
        }

        DrawCells(draw, at, fine, cells, alpha);
    }
}
