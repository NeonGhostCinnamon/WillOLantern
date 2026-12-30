using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace MapSidebar;

// In a Triple Triad match your pixel self sits its desk and flicks cards across it. Winning, it cheers;
// losing, the desk goes over.
public sealed partial class MapSidebarWindow
{
    private const double MatchResultTime = 4;

    private bool selfPlaying, selfMatchWon, selfMatchJudged;
    private double selfMatchOverAt = -100, selfBoardFullAt = -1;

    private bool SelfMatchOver => ImGui.GetTime() - selfMatchOverAt < MatchResultTime;

    private unsafe void WatchCards()
    {
        var time = ImGui.GetTime();
        var window = gameGui.GetAddonByName("TripleTriad");
        selfPlaying = !window.IsNull && window.IsVisible;
        if (!selfPlaying)
        {
            (selfBoardFullAt, selfMatchJudged) = (-1, false);
            return;
        }

        // Blue is you. The match is decided once every square is taken; a moment more for the last cards to turn.
        var match = (AddonTripleTriad*)window.Address;
        int mine = 0, theirs = 0;
        foreach (var card in match->Board)
        {
            if (card.CardOwner == CardOwner.Blue)
                mine++;
            else if (card.CardOwner == CardOwner.Red)
                theirs++;
        }

        if (mine + theirs < 9)
        {
            // A new board, as after a draw played again.
            (selfBoardFullAt, selfMatchJudged) = (-1, false);
            return;
        }

        if (selfBoardFullAt < 0)
            selfBoardFullAt = time;
        if (selfMatchJudged || time - selfBoardFullAt < 1.5)
            return;

        selfMatchJudged = true;
        // Whoever went second still holds a card, and it counts for them.
        int myHand = 0, theirHand = 0;
        foreach (var card in match->BlueDeck)
            myHand += card.HasCard ? 1 : 0;
        foreach (var card in match->RedDeck)
            theirHand += card.HasCard ? 1 : 0;
        var (my, their) = (mine + (myHand > theirHand ? 1 : 0), theirs + (theirHand > myHand ? 1 : 0));
        log.Information("[Sky] Triple Triad over: board {0} to {1}, cards in hand {2} and {3}.", mine, theirs, myHand, theirHand);
        if (my != their)
            (selfMatchWon, selfMatchOverAt) = (my > their, time);
    }

    // The desk goes over when a match is lost.
    private bool SelfFlipped => SelfMatchOver && !selfMatchWon;

    private double selfFlipAt = -100;

    private void DrawCardDesk(ImDrawListPtr draw, Vector2 body, float pixel, SelfPose pose, float alpha)
    {
        var time = ImGui.GetTime();
        if (!SelfFlipped)
            selfFlipAt = -100;
        else if (selfFlipAt < 0)
            selfFlipAt = time;

        var over = selfFlipAt < 0 ? 0f : (float)Math.Clamp((time - selfFlipAt) / 0.45, 0, 1);
        var won = SelfMatchOver && selfMatchWon;
        Vector2 At(float x, float y) => body + new Vector2(MathF.Floor(x * pixel), MathF.Floor(y * pixel));
        uint Of(float r, float g, float b, float a = 1f) => ImGui.GetColorU32(new Vector4(r, g, b, alpha * a));

        // The creature, beyond the desk. It sinks away when the match is won, and hops about when it's lost.
        var (art, creature) = SelfFoes[selfFoe];
        var sunk = won ? (float)Math.Clamp((time - selfMatchOverAt) / 1.2, 0, 1) : 0f;
        var throwing = !won && !SelfFlipped;
        var cycle = pose.Into % 1.1;
        var hit = throwing && cycle > 0.8;
        var hop = SelfFlipped ? MathF.Abs(MathF.Sin((float)time * 6f)) * 3f : 0f;
        if (sunk < 1f)
        {
            DrawSelfArt(draw, art, At(-15f - (hit ? 1f : 0f), SelfHigh - art.Length - hop + MathF.Floor(sunk * 5f)), pixel,
                hit ? Vector3.Lerp(creature, Vector3.One, 0.6f) : creature, alpha * (1f - sunk));
        }

        // The desk, tipping over away from you about its far foot.
        var pivot = At(-2, SelfHigh);
        var (sin, cos) = MathF.SinCos(-over * MathF.PI * 0.85f);
        var rise = new Vector2(0f, -MathF.Sin(over * MathF.PI) * 6f * pixel);
        Vector2 Turn(float x, float y)
        {
            var from = At(x, y) - pivot;
            return pivot + rise + new Vector2((from.X * cos) - (from.Y * sin), (from.X * sin) + (from.Y * cos));
        }

        void Plank(float x1, float y1, float x2, float y2, uint colour) =>
            draw.AddQuadFilled(Turn(x1, y1), Turn(x2, y1), Turn(x2, y2), Turn(x1, y2), colour);
        var edge = Of(0.1f, 0.07f, 0.12f);
        Plank(-3, 14, 11, 18, edge);
        Plank(-2, 15, 10, 17, Of(0.62f, 0.43f, 0.28f));
        Plank(-2, 17, 0, SelfHigh, Of(0.45f, 0.3f, 0.2f));
        Plank(8, 17, 10, SelfHigh, Of(0.45f, 0.3f, 0.2f));

        void Card(Vector2 middle, float turn, bool back)
        {
            var (s, c) = MathF.SinCos(turn);
            Vector2 Corner(float x, float y) => middle + new Vector2((x * c) - (y * s), (x * s) + (y * c)) * pixel;
            void Face(float w, float h, uint colour) => draw.AddQuadFilled(Corner(-w, -h), Corner(w, -h), Corner(w, h), Corner(-w, h), colour);
            Face(2.5f, 3f, edge);
            Face(1.8f, 2.3f, back ? Of(1f, 0.52f, 0.72f) : Of(1f, 1f, 1f));
            Face(0.6f, 1f, back ? Of(0.72f, 0.31f, 0.5f) : Of(0.88f, 0.28f, 0.36f));
        }

        if (selfFlipAt >= 0 || won)
        {
            // Cards everywhere: flung up with the desk, or in joy.
            var since = (float)(time - (won ? selfMatchOverAt : selfFlipAt));
            for (var i = 0; i < 6; i++)
            {
                var x = 4f + ((i - 2.5f) * since * 8f);
                var y = Math.Min(SelfHigh - 2f, 12f - ((14f + (i % 3 * 5f)) * since) + (20f * since * since));
                Card(At(x, y), y >= SelfHigh - 2f ? i : (since * 7f) + i, i % 2 == 0);
            }

            return;
        }

        // A little stack on the desk, a fan in hand, and one in the air.
        Card(At(7, 12), 0.15f, true);
        Card(At(13, 11), -0.3f, false);
        Card(At(15, 10.5f), 0f, true);
        Card(At(17, 11), 0.3f, false);
        if (cycle <= 0.8)
        {
            var k = (float)(cycle / 0.8);
            var middle = Vector2.Lerp(At(10, 11), At(-9, SelfHigh - 4), k) - new Vector2(0f, MathF.Sin(k * MathF.PI) * 7f * pixel);
            Card(middle, -k * MathF.PI * 4f, k % 0.3f > 0.15f);
        }
        else
        {
            foreach (var (dx, dy) in new[] { (0, -3), (-3, -1), (3, -1), (-2, 2), (2, 2) })
                draw.AddRectFilled(At(-9 + dx, SelfHigh - 4 + dy), At(-8 + dx, SelfHigh - 3 + dy), Of(1f, 0.93f, 0.55f));
        }
    }
}
