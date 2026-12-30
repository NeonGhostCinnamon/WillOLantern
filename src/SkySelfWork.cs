using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;

namespace MapSidebar;

// What your pixel self is busy with: while you gather, fish or fight, it does the same, against a little
// rock, tree, pond or a pixel monster picked at random.
public sealed partial class MapSidebarWindow
{
    private enum SelfWork { None, Mine, Chop, Fish, Fight, Cards, Fate, Craft }

    private SelfWork selfWork;
    private int selfFoe;
    private (int X, int Y) selfRodTip;
    private double selfWorkSince;

    // What you've had targeted in this fight, so its death can be cheered.
    private readonly HashSet<ulong> selfEngaged = new();
    private double selfWonAt = -10, selfInFightAt = -10;
    private bool selfDead, selfNewFoe;

    private const double WinTime = 2.4;

    private bool SelfWinning => !selfDead && ImGui.GetTime() - selfWonAt < WinTime;

    private void WatchFight(IPlayerCharacter player)
    {
        var time = ImGui.GetTime();
        var dead = condition[ConditionFlag.Unconscious];
        if (dead && !selfDead)
        {
            selfEngaged.Clear();
            selfWonAt = -10;
            log.Information("[Sky] Your pixel self is defeated.");
        }

        selfDead = dead;
        if (dead)
            return;

        if (condition[ConditionFlag.InCombat])
        {
            selfInFightAt = time;
            if (player.TargetObject is IBattleNpc { CurrentHp: > 0 } target)
                selfEngaged.Add(target.GameObjectId);
        }

        // The last blow often ends the fight as it lands, so the dead are looked for a little after too.
        if (time - selfInFightAt > 3)
        {
            selfEngaged.Clear();
            return;
        }

        var fallen = selfEngaged.RemoveWhere(id => objectTable.SearchById(id) is IBattleChara { CurrentHp: 0 });
        if (fallen > 0)
        {
            // In a FATE they keep coming, so only its end is cheered.
            if (!SelfInFate)
                selfWonAt = time;
            selfNewFoe = true;
            log.Information("[Sky] Victory for your pixel self.");
        }
    }

    private double selfCaughtAt = -10, selfFishedAt = -100;
    private int selfCarried;
    private bool selfBite;

    private bool SelfLanded => ImGui.GetTime() - selfCaughtAt < WinTime;

    // A bite is told by the game's fishing state. A catch is anything more in your bags while fishing: the moment of
    // hooking is too short to count on. Bait going down on a cast only moves the mark the next catch is measured from.
    private unsafe void WatchFishing()
    {
        var time = ImGui.GetTime();
        var fishing = condition[ConditionFlag.Fishing];
        var events = fishing ? EventFramework.Instance() : null;
        var handler = events == null ? null : events->EventHandlerModule.FishingEventHandler;
        var state = handler == null ? FishingState.None : handler->State;
        selfBite = state == FishingState.Bite;
        if (fishing)
        {
            // Just started: what you already hold isn't a catch.
            if (time - selfFishedAt > 5)
                selfCarried = CarriedInAll();
            selfFishedAt = time;
        }

        // A little after too: the last fish can land as you put the rod away.
        if (time - selfFishedAt > 5)
            return;

        var carried = CarriedInAll();
        if (carried > selfCarried)
        {
            selfCaughtAt = time;
            log.Information("[Sky] Your pixel self lands a fish.");
        }

        selfCarried = carried;
    }

    private static unsafe int CarriedInAll()
    {
        var bags = InventoryManager.Instance();
        if (bags == null)
            return 0;

        var all = 0;
        foreach (var type in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
        {
            var bag = bags->GetInventoryContainer(type);
            for (var slot = 0; bag != null && slot < bag->Size; slot++)
                all += (int)bag->GetInventorySlot(slot)->Quantity;
        }

        return all;
    }

    private void NextFoe() => selfFoe = (selfFoe + 1 + selfChance.Next(SelfFoes.Length - 1)) % SelfFoes.Length;

    private SelfWork WorkNow()
    {
        var player = objectTable.LocalPlayer;
        var job = player?.ClassJob.RowId ?? 0;
        var work = SelfWork.None;
        if (config.PixelCards && (selfPlaying || SelfMatchOver))
            work = SelfWork.Cards;
        else if (config.PixelFate && (SelfInFate || SelfFateOver))
            work = SelfWork.Fate;
        else if (config.PixelFights && (selfDead || SelfWinning))
            work = SelfWork.Fight;
        else if (config.PixelCrafting && (SelfCrafting || SelfMade))
            work = SelfWork.Craft;
        else if (config.PixelGathering && (condition[ConditionFlag.Fishing] || SelfLanded))
            work = SelfWork.Fish;
        else if (config.PixelGathering && condition[ConditionFlag.Gathering])
            work = job == 17 ? SelfWork.Chop : job == 18 ? SelfWork.Fish : SelfWork.Mine;
        else if (config.PixelFights && condition[ConditionFlag.InCombat])
            work = SelfWork.Fight;

        if (work != selfWork)
        {
            selfWork = work;
            // A new fight, a new enemy: never the same one twice running.
            if (work is SelfWork.Fight or SelfWork.Cards or SelfWork.Fate)
            {
                NextFoe();
                selfNewFoe = false;
            }

            selfWorkSince = ImGui.GetTime();
        }
        else if (work is SelfWork.Fight or SelfWork.Cards or SelfWork.Fate && selfNewFoe && !SelfWinning && !selfDead)
        {
            // Still fighting after one fell: another steps up.
            NextFoe();
            selfNewFoe = false;
        }

        return work;
    }

    // One swing every so often: raised, then down. Struck is the moment it lands.
    private static bool SelfStruck(double time) => time % 0.9 > 0.5;

    // Walk over (side on), then work at it.
    private SelfPose WorkPose(float reach, float speed)
    {
        var since = ImGui.GetTime() - selfWorkSince;
        var walk = reach / Math.Max(speed, 1f);
        return since < walk
            ? new(SelfDoing.Stand, since, -(float)(since / walk) * reach, true, true, true)
            : new(SelfDoing.Stand, since - walk, -reach, true, true, false, selfWork);
    }

    // The creature strikes back between your blows.
    private static bool SelfHurt(double time) => time % 1.8 is > 0.08 and < 0.34;

    // Letters: A the creature, a its shade, W white, E eye, R stone, r its shade, P ore, u wood, L leaf,
    // l dark leaf, Q water, q its shine.
    private static readonly string[] SelfAnvil =
    {
        "RRRRRRRRRRRR", ".rrRRRRRRrr.", "....rrrr....", "....rrrr....", "..rrrrrrrr..",
    };

    private static readonly string[] SelfRock =
    {
        "....RRRR....", "..RRRRPRRR..", ".RRPRRRRRRr.", ".RRRRRPPRRrr", "RRRPRRRRRrrr", "RRRRRRRPRrrr", "rrrrrrrrrrrr",
    };

    private static readonly string[] SelfTree =
    {
        "....LLLL....", "..LLLLLLLL..", ".LLLlLLLLLL.", "LLLLLLLlLLLL", "LlLLLLLLLLlL", ".LLLLlLLLLL.", "..llLLLLll..",
        ".....uu.....", ".....uu.....", ".....uu.....", ".....uuu....", "....uuuu....",
    };

    private static readonly string[] SelfPond = { "..QQQQQQQQ..", "QQqqQQQQQQQQ", "QQQQQQqqqQQQ", "..QQQQQQQQ.." };

    // What it can find itself up against; one is picked at random for each fight.
    private static readonly (string[] Art, Vector3 Colour)[] SelfFoes =
    {
        // Slime
        (new[] { "....AAAA....", "..AAAAAAAA..", ".AWAAAAAAAA.", ".AAAAAEAAEA.", "AAAAAAEAAEAA", "AAAAAAAAAAAA", "aaaaaaaaaaaa" }, new(0.4f, 0.75f, 0.95f)),
        // Insect
        (new[] { "..WW........", ".WWWW.......", "..WWWaaaAA..", ".aaaAAAaAEA.", "aAAaaAAaAAAA", ".aAAAAAaAAW.", "..a.a.a.a...", ".a..a..a.a.." }, new(0.93f, 0.72f, 0.2f)),
        // Plant
        (new[] { "...a..a.....", "..aa.aa.a...", "...aaaaa....", "..AAAAAAAA..", ".AAAAAEAAEA.", ".AAAAAAAAAA.", ".AAAAAWEWEW.", "..AAAAAAAA..", "..A.AA.AA...", ".A..A...A..." }, new(0.42f, 0.72f, 0.32f)),
        // Flyer
        (new[] { "aa..........", "aaaa........", ".aaaa..AAA..", "..aaaaAAAEA.", "...AAAAAAAWW", "..AAAAAAAA..", ".aa.AAAAA...", "......W.W..." }, new(0.66f, 0.45f, 0.7f)),
        // Spirit
        (new[] { "...AAAAAA...", "..AAAAAAAA..", ".AAAEEAAEEA.", ".AAAEEAAEEA.", ".AAAAAAAAAA.", ".AAAAAEEAAA.", ".AAAAAAAAAA.", ".AaAAaAAaAA.", ".a..a..a..a." }, new(0.82f, 0.86f, 0.95f)),
        // Machine
        (new[] { "...aAAAAa...", "...AEAAEA...", "...AAAAAA...", "AA.aaaaaa.AA", "AAAAAAAAAAAA", "AA.AAAAAA.AA", "aa.AAaaAA.aa", "...AA..AA...", "..aaa..aaa.." }, new(0.62f, 0.62f, 0.66f)),
        // Reptile
        (new[] { "........AAA.", ".......AAAEA", ".......AAAAA", "a.....AAAWW.", "aa..AAAAAA..", ".aaAAAAAAA..", "..AAAAAAAA..", "..aa..a.aa.." }, new(0.35f, 0.68f, 0.5f)),
        // Sea creature
        (new[] { "AA........AA", "A.A.E..E.A.A", "AA..a..a..AA", ".A.AAAAAA.A.", "..AAAAAAAA..", "..aaaaaaaa..", ".a.a.aa.a.a." }, new(0.9f, 0.42f, 0.34f)),
        // Humanoid
        (new[] { "...AAAAA....", "..aAAAAAa...", "...AAAEAE...", "...AAAAAA...", "....aWWa....", "..aaaaaaa...", "..A.aaa.AA..", "....aaa.....", "...aa.aa....", "...aa.aa...." }, new(0.5f, 0.66f, 0.36f)),
        // Beast
        (new[] { "........a.a.", "a.......AAA.", "a......AAAEA", ".a.....AAAAA", "..AAAAAAAAW.", "..AAAAAAAA..", "..AAAAAAAA..", "..aa....aa..", "..a.a...a.a." }, new(0.72f, 0.52f, 0.34f)),
    };

    // The thing being worked at, to the left of the character, on the same ground. body is where the character stands.
    private void DrawSelfProp(ImDrawListPtr draw, Vector2 body, float pixel, SelfPose pose, float alpha)
    {
        if (pose.Work == SelfWork.None)
            return;

        var struck = SelfStruck(pose.Into);
        var (art, creature) = pose.Work switch
        {
            SelfWork.Mine => (SelfRock, default(Vector3)),
            SelfWork.Chop => (SelfTree, default),
            SelfWork.Fish => (SelfPond, default),
            SelfWork.Craft => (SelfAnvil, default),
            _ => SelfFoes[selfFoe],
        };
        var wide = art[0].Length;
        var fight = pose.Work == SelfWork.Fight;
        var won = fight && SelfWinning;
        var hurting = fight && !won && !selfDead && SelfHurt(pose.Into);
        struck &= !won && !selfDead;
        // How far through falling down it is, once beaten.
        var gone = won ? (float)Math.Clamp((ImGui.GetTime() - selfWonAt) / 1.0, 0, 1) : 0f;
        if (gone >= 1f)
            return;
        alpha *= 1f - gone;
        // A blow knocks it back; a creature lunges at you between blows, and hops over you once you're down.
        var shove = pose.Work == SelfWork.Fish ? 0f : struck ? (fight ? -2f : -1f) * pixel : hurting ? 4f * pixel : 0f;
        var drop = won ? MathF.Floor(gone * 5f) * pixel
            : fight && selfDead && pose.Into % 0.8 < 0.3 ? -2f * pixel : 0f;
        var corner = new Vector2(body.X - ((wide - 5) * pixel) + shove, body.Y + ((SelfHigh - art.Length) * pixel) + drop);
        // It flashes pale as your blow lands.
        if (fight && struck)
            creature = Vector3.Lerp(creature, Vector3.One, 0.6f);
        uint Of(Vector3 c, float shade = 1f) => ImGui.GetColorU32(new Vector4(c * shade, alpha));
        Vector2 At(float x, float y) => new(corner.X + MathF.Floor(x * pixel), corner.Y + MathF.Floor(y * pixel));

        DrawSelfArt(draw, art, corner, pixel, creature, alpha);

        // Now and then something comes loose and hops out.
        var loose = pose.Into % 3.2;
        if (pose.Work is SelfWork.Mine or SelfWork.Chop && loose < 1.1)
        {
            var high = (float)Math.Sin(loose / 1.1 * Math.PI) * 8f;
            var piece = At(3f + (float)(loose * 3), MathF.Round(art.Length * 0.4f - high));
            if (pose.Work == SelfWork.Mine)
            {
                draw.AddRectFilled(piece, piece + new Vector2(3f * pixel), Of(new Vector3(1f, 0.37f, 0.69f)));
                draw.AddRectFilled(piece + new Vector2(pixel, 0f), piece + new Vector2(2f * pixel, pixel), Of(Vector3.One));
            }
            else
            {
                draw.AddRectFilled(piece, piece + new Vector2(5f * pixel, 2f * pixel), Of(new Vector3(0.66f, 0.45f, 0.31f)));
                draw.AddRectFilled(piece + new Vector2(4f * pixel, 0f), piece + new Vector2(5f * pixel, 2f * pixel), Of(new Vector3(0.88f, 0.71f, 0.54f)));
            }
        }

        // Leaves drift down from the tree.
        if (pose.Work == SelfWork.Chop)
        {
            for (var i = 0; i < 3; i++)
            {
                var fallen = (float)((pose.Into * 5 + (i * 4.3)) % 11);
                var leaf = At(1 + (i * 4) + ((int)fallen % 3), MathF.Floor(3 + fallen));
                draw.AddRectFilled(leaf, leaf + new Vector2(2f * pixel, pixel), Of(new Vector3(0.36f, 0.68f, 0.34f)));
            }
        }

        if (pose.Work == SelfWork.Fish)
        {
            // A line from the rod's tip to a bobbing float, and now and then a fish jumps.
            var bob = selfBite ? (pose.Into % 0.3 < 0.15 ? 2f : 3f) * pixel : pose.Into % 1.2 < 0.6 ? 0f : pixel;
            var (from, cell) = SelfOrigin(body, pixel, pose);
            var tip = from + (new Vector2(selfRodTip.X + 0.5f, selfRodTip.Y + 0.5f) * cell);
            var bobber = At(5, -1) + new Vector2(0f, bob);
            draw.AddLine(tip, bobber, Of(new Vector3(0.92f, 0.92f, 0.95f)), Math.Max(1f, pixel / 2f));
            draw.AddRectFilled(bobber, bobber + new Vector2(pixel), Of(new Vector3(1f, 0.45f, 0.45f)));
            if (selfBite)
            {
                foreach (var splash in new[] { At(2, -1), At(9, -2) })
                    draw.AddRectFilled(splash, splash + new Vector2(pixel), Of(Vector3.One));
            }

            var leap = pose.Into % 4.5;
            if (leap < 0.8 && !selfBite && !SelfLanded)
            {
                var high = (float)Math.Sin(leap / 0.8 * Math.PI) * 7f;
                var fish = At(1f + (float)(leap * 3), -high);
                draw.AddRectFilled(fish, fish + new Vector2(3f * pixel, 2f * pixel), Of(new Vector3(0.75f, 0.82f, 0.9f)));
                draw.AddRectFilled(fish - new Vector2(pixel, 0f), fish + new Vector2(0f, pixel), Of(new Vector3(0.55f, 0.62f, 0.75f)));
            }

            return;
        }

        if (fight)
        {
            var thick = Math.Max(1f, pixel);
            if (struck)
            {
                // A slash across the creature.
                draw.AddLine(At(wide - 1, -1), At(2, art.Length - 1), Of(Vector3.One), thick * 1.5f);
                draw.AddLine(At(wide + 1, 1), At(5, art.Length), Of(new Vector3(1f, 0.6f, 0.82f)), thick);
            }

            if (hurting)
            {
                // Claw marks on you.
                for (var i = 0; i < 3; i++)
                {
                    var from = body + (new Vector2(8 + (i * 3), 9) * pixel);
                    draw.AddLine(from, from + (new Vector2(-4, 7) * pixel), Of(new Vector3(1f, 0.32f, 0.36f)), thick);
                }
            }
        }

        // The rock cracks where the pick goes in.
        if (struck && pose.Work == SelfWork.Mine)
            draw.AddLine(At(8, 1), At(10, 6), Of(new Vector3(0.1f, 0.07f, 0.12f)), Math.Max(1f, pixel / 2f));

        if (!struck)
            return;

        // Chips or sparks where the blow lands.
        var spark = Of(pose.Work == SelfWork.Chop ? new Vector3(0.75f, 0.55f, 0.35f) : new Vector3(1f, 0.93f, 0.55f));
        var hit = new Vector2(body.X + (6f * pixel), body.Y + (13f * pixel));
        foreach (var (dx, dy) in new[] { (0, -3), (-2, -1), (1, 1), (-1, 3), (2, -2) })
        {
            var at = hit + (new Vector2(dx, dy) * pixel);
            draw.AddRectFilled(at, at + new Vector2(pixel), spark);
        }
    }

    // A picture from letters, outlined, its top left at corner.
    private static void DrawSelfArt(ImDrawListPtr draw, string[] art, Vector2 corner, float pixel, Vector3 creature, float alpha)
    {
        var wide = art[0].Length;
        uint Of(Vector3 c, float shade = 1f) => ImGui.GetColorU32(new Vector4(c * shade, alpha));
        Vector2 At(float x, float y) => new(corner.X + MathF.Floor(x * pixel), corner.Y + MathF.Floor(y * pixel));
        bool Filled(int x, int y) => y >= 0 && y < art.Length && x >= 0 && x < wide && art[y][x] != '.';

        for (var x = -1; x <= wide; x++)
        {
            for (var y = -1; y <= art.Length; y++)
            {
                uint colour;
                if (!Filled(x, y))
                {
                    if (!Filled(x - 1, y) && !Filled(x + 1, y) && !Filled(x, y - 1) && !Filled(x, y + 1))
                        continue;
                    colour = Of(new Vector3(0.1f, 0.07f, 0.12f));
                }
                else
                {
                    colour = art[y][x] switch
                    {
                        'A' => Of(creature),
                        'a' => Of(creature, 0.65f),
                        'W' => Of(new Vector3(0.96f, 0.95f, 0.92f)),
                        'E' => Of(new Vector3(0.16f, 0.08f, 0.12f)),
                        'R' => Of(new Vector3(0.6f, 0.58f, 0.62f)),
                        'r' => Of(new Vector3(0.42f, 0.4f, 0.46f)),
                        'P' => Of(new Vector3(1f, 0.6f, 0.82f)),
                        'u' => Of(new Vector3(0.5f, 0.33f, 0.22f)),
                        'L' => Of(new Vector3(0.36f, 0.68f, 0.34f)),
                        'l' => Of(new Vector3(0.24f, 0.5f, 0.27f)),
                        'Q' => Of(new Vector3(0.3f, 0.55f, 0.85f)),
                        _ => Of(new Vector3(0.65f, 0.85f, 1f)),
                    };
                }

                draw.AddRectFilled(At(x, y), At(x + 1, y + 1), colour);
            }
        }
    }

    // The fish just landed comes out of the water and is held up over your head.
    private void DrawCatch(ImDrawListPtr draw, Vector2 body, float pixel, float alpha)
    {
        if (!SelfLanded)
            return;

        var up = (float)Math.Clamp((ImGui.GetTime() - selfCaughtAt) / 0.6, 0, 1);
        var water = body + new Vector2(-2f, SelfHigh - 4) * pixel;
        var held = body + new Vector2((SelfWide / 2f) - 4f, 5f) * pixel;
        var at = Vector2.Lerp(water, held, up) - new Vector2(0f, MathF.Sin(up * MathF.PI) * 6f * pixel);
        at = new(MathF.Floor(at.X), MathF.Floor(at.Y));
        void Block(float x, float y, float wide, float high, Vector3 colour) =>
            draw.AddRectFilled(at + new Vector2(x, y) * pixel, at + new Vector2(x + wide, y + high) * pixel,
                ImGui.GetColorU32(new Vector4(colour, alpha)));
        Block(2, 0, 7, 5, new(0.62f, 0.82f, 0.93f));
        Block(3, 4, 5, 1, new(0.91f, 0.96f, 0.98f));
        Block(0, -1, 2, 7, new(0.37f, 0.58f, 0.77f));
        Block(7, 1, 1, 1, new(0.1f, 0.07f, 0.12f));
    }

    // A word over you as something happens; it may stand past the card's edge.
    private void DrawSelfWord(ImDrawListPtr draw, Vector2 body, float pixel, float alpha, SelfWork work)
    {
        var fight = work == SelfWork.Fight;
        var cards = work == SelfWork.Cards;
        var fate = work == SelfWork.Fate;
        var (word, colour, since) = (fight || fate) && selfDead || cards && SelfMatchOver && !selfMatchWon || fate && SelfFateOver && !selfFateWon
                ? ("Defeat", new Vector3(1f, 0.36f, 0.4f), -10.0)
            : fate && SelfFateOver ? ("Victory!", new Vector3(1f, 0.86f, 0.36f), selfFateOverAt)
            : cards && SelfMatchOver ? ("Victory!", new Vector3(1f, 0.86f, 0.36f), selfMatchOverAt)
            : fight && SelfWinning ? ("Victory!", new Vector3(1f, 0.86f, 0.36f), selfWonAt)
            : SelfLevelled ? ($"Level {selfLevel}!", new Vector3(1f, 0.86f, 0.36f), selfLevelAt)
            : work == SelfWork.Craft && SelfMade ? ("Done!", new Vector3(1f, 0.86f, 0.36f), selfMadeAt)
            : work == SelfWork.None && selfBagsFull && ImGui.GetTime() - selfFullAt < 5 ? ("Full!", new Vector3(1f, 0.36f, 0.4f), -10.0)
            : work == SelfWork.Fish && SelfLanded ? ("Success!", new Vector3(0.62f, 0.86f, 1f), selfCaughtAt)
            : work == SelfWork.Fish && selfBite ? ("!", new Vector3(1f, 0.86f, 0.36f), -10.0)
            : (string.Empty, default, -10.0);
        if (word.Length == 0)
            return;

        var size = Math.Max(ImGui.GetFontSize(), 8f * pixel);
        var wide = ImGui.CalcTextSize(word).X * size / ImGui.GetFontSize();
        // It rises a little as it appears.
        var rise = since < 0 ? 0f : (float)Math.Min((ImGui.GetTime() - since) * 3, 1) * 3f * pixel;
        var at = new Vector2(MathF.Round(body.X + (SelfWide * pixel / 2f) - (wide / 2f)), MathF.Round(body.Y + (4f * pixel) - size - rise));
        var edge = ImGui.GetColorU32(new Vector4(0.1f, 0.07f, 0.12f, alpha));
        draw.PushClipRectFullScreen();
        foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, 1), (-1, 1), (1, -1) })
            draw.AddText(ImGui.GetFont(), size, at + (new Vector2(dx, dy) * Math.Max(1f, pixel / 2f)), edge, word);
        draw.AddText(ImGui.GetFont(), size, at, ImGui.GetColorU32(new Vector4(colour, alpha)), word);
        draw.PopClipRect();
    }
}
