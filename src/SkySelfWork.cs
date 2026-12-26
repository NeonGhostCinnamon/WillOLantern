using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;

namespace MapSidebar;

// What your pixel self is busy with: while you gather, fish or fight, it does the same, against a little
// rock, tree, pond or a pixel version of the monster (drawn by the kind of creature it is, not copied).
public sealed partial class MapSidebarWindow
{
    private enum SelfWork { None, Mine, Chop, Fish, Fight }

    private SelfWork selfWork;
    private string selfFoe = string.Empty;
    private double selfWorkSince;

    private SelfWork WorkNow()
    {
        var player = objectTable.LocalPlayer;
        var job = player?.ClassJob.RowId ?? 0;
        var work = SelfWork.None;
        if (condition[ConditionFlag.Fishing])
            work = SelfWork.Fish;
        else if (condition[ConditionFlag.Gathering])
            work = job == 17 ? SelfWork.Chop : job == 18 ? SelfWork.Fish : SelfWork.Mine;
        else if (condition[ConditionFlag.InCombat] && player?.TargetObject is Dalamud.Game.ClientState.Objects.Types.IBattleNpc foe)
        {
            work = SelfWork.Fight;
            selfFoe = foe.Name.TextValue;
        }

        if (work != selfWork)
        {
            selfWork = work;
            selfWorkSince = ImGui.GetTime();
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

    // Letters: A the creature, a its shade, W white, E eye, R stone, r its shade, P ore, u wood, L leaf,
    // l dark leaf, Q water, q its shine.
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

    private static (string[] Art, Vector3 Colour) SelfMonster(string name)
    {
        bool Is(params string[] words)
        {
            foreach (var word in words)
                if (name.Contains(word, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        string[] art;
        Vector3 colour;
        if (Is("slime", "jelly", "pudding", "flan", "gel", "bomb", "sprite"))
            (art, colour) = (new[] { "....AAAA....", "..AAAAAAAA..", ".AWAAAAAAAA.", ".AAAAAEAAEA.", "AAAAAAEAAEAA", "AAAAAAAAAAAA", "aaaaaaaaaaaa" }, new(0.4f, 0.75f, 0.95f));
        else if (Is("bee", "wasp", "hornet", "fly", "beetle", "ant ", "bug", "moth", "spider", "scorpion", "arachne", "diremite", "mosquito", "ladybird"))
            (art, colour) = (new[] { "..WW........", ".WWWW.......", "..WWWaaaAA..", ".aaaAAAaAEA.", "aAAaaAAaAAAA", ".aAAAAAaAAW.", "..a.a.a.a...", ".a..a..a.a.." }, new(0.93f, 0.72f, 0.2f));
        else if (Is("morbol", "flytrap", "treant", "sapling", "mandragora", "ochu", "sprout", "onion", "tomato", "cactuar", "funguar", "mushroom"))
            (art, colour) = (new[] { "...a..a.....", "..aa.aa.a...", "...aaaaa....", "..AAAAAAAA..", ".AAAAAEAAEA.", ".AAAAAAAAAA.", ".AAAAAWEWEW.", "..AAAAAAAA..", "..A.AA.AA...", ".A..A...A..." }, new(0.42f, 0.72f, 0.32f));
        else if (Is("bat", "hawk", "vulture", "eagle", "bird", "dodo", "cockatrice", "apkallu", "puk", "imp", "gargoyle", "wyvern", "moa", "vulture", "condor", "crow"))
            (art, colour) = (new[] { "aa..........", "aaaa........", ".aaaa..AAA..", "..aaaaAAAEA.", "...AAAAAAAWW", "..AAAAAAAA..", ".aa.AAAAA...", "......W.W..." }, new(0.66f, 0.45f, 0.7f));
        else if (Is("ghost", "wraith", "spirit", "shade", "phantom", "skeleton", "bones", "corpse", "zombie", "spectre"))
            (art, colour) = (new[] { "...AAAAAA...", "..AAAAAAAA..", ".AAAEEAAEEA.", ".AAAEEAAEEA.", ".AAAAAAAAAA.", ".AAAAAEEAAA.", ".AAAAAAAAAA.", ".AaAAaAAaAA.", ".a..a..a..a." }, new(0.82f, 0.86f, 0.95f));
        else if (Is("golem", "sentry", "drone", "mech", "node", "clockwork", "magitek", "reaper", "weapon"))
            (art, colour) = (new[] { "...aAAAAa...", "...AEAAEA...", "...AAAAAA...", "AA.aaaaaa.AA", "AAAAAAAAAAAA", "AA.AAAAAA.AA", "aa.AAaaAA.aa", "...AA..AA...", "..aaa..aaa.." }, new(0.62f, 0.62f, 0.66f));
        else if (Is("lizard", "snake", "serpent", "drake", "dragon", "gecko", "toad", "frog", "turtle", "adamantoise", "raptor", "crocodile", "peiste", "ziz", "basilisk", "salamander"))
            (art, colour) = (new[] { "........AAA.", ".......AAAEA", ".......AAAAA", "a.....AAAWW.", "aa..AAAAAA..", ".aaAAAAAAA..", "..AAAAAAAA..", "..aa..a.aa.." }, new(0.35f, 0.68f, 0.5f));
        else if (Is("crab", "clam", "megalocrab", "lobster", "shrimp", "fish", "shark", "piranha", "octopus", "jellyfish"))
            (art, colour) = (new[] { "AA........AA", "A.A.E..E.A.A", "AA..a..a..AA", ".A.AAAAAA.A.", "..AAAAAAAA..", "..aaaaaaaa..", ".a.a.aa.a.a." }, new(0.9f, 0.42f, 0.34f));
        else if (Is("goblin", "kobold", "amalj", "sahagin", "qiqirn", "ixal", "sylph", "moogle", "bandit", "soldier", "thief", "warrior", "mage", "hunter", "guard", "pirate"))
            (art, colour) = (new[] { "...AAAAA....", "..aAAAAAa...", "...AAAEAE...", "...AAAAAA...", "....aWWa....", "..aaaaaaa...", "..A.aaa.AA..", "....aaa.....", "...aa.aa....", "...aa.aa...." }, new(0.5f, 0.66f, 0.36f));
        else
            // Anything else walks on four legs.
            (art, colour) = (new[] { "........a.a.", "a.......AAA.", "a......AAAEA", ".a.....AAAAA", "..AAAAAAAAW.", "..AAAAAAAA..", "..AAAAAAAA..", "..aa....aa..", "..a.a...a.a." }, new(0.72f, 0.52f, 0.34f));

        // Colours named in its name win.
        if (Is("red", "fire", "flame", "scarlet"))
            colour = new(0.88f, 0.34f, 0.28f);
        else if (Is("blue", "ice", "frost", "water"))
            colour = new(0.38f, 0.58f, 0.92f);
        else if (Is("black", "dark", "shadow"))
            colour = new(0.34f, 0.3f, 0.4f);
        else if (Is("white", "snow"))
            colour = new(0.92f, 0.92f, 0.96f);
        else if (Is("green", "forest", "moss"))
            colour = new(0.38f, 0.7f, 0.36f);
        else if (Is("gold", "yellow", "sand", "dune"))
            colour = new(0.9f, 0.74f, 0.36f);

        return (art, colour);
    }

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
            _ => SelfMonster(selfFoe),
        };
        var wide = art[0].Length;
        // A blow knocks it back a pixel; a creature also lunges between blows.
        var shove = pose.Work == SelfWork.Fish ? 0f : struck ? -pixel : pose.Work == SelfWork.Fight && pose.Into % 1.8 < 0.25 ? 2f * pixel : 0f;
        var corner = new Vector2(body.X - ((wide - 5) * pixel) + shove, body.Y + ((SelfHigh - art.Length) * pixel));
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

        if (pose.Work == SelfWork.Fish)
        {
            // A line from the rod's tip to a bobbing float, and now and then a fish jumps.
            var bob = pose.Into % 1.2 < 0.6 ? 0f : pixel;
            var tip = new Vector2(body.X + (8f * pixel), body.Y + (10f * pixel));
            var bobber = At(5, -1) + new Vector2(0f, bob);
            draw.AddLine(tip, bobber, Of(new Vector3(0.92f, 0.92f, 0.95f)), Math.Max(1f, pixel / 2f));
            draw.AddRectFilled(bobber, bobber + new Vector2(pixel), Of(new Vector3(1f, 0.45f, 0.45f)));
            var leap = pose.Into % 4.5;
            if (leap < 0.8)
            {
                var high = (float)Math.Sin(leap / 0.8 * Math.PI) * 7f;
                var fish = At(1f + (float)(leap * 3), -high);
                draw.AddRectFilled(fish, fish + new Vector2(3f * pixel, 2f * pixel), Of(new Vector3(0.75f, 0.82f, 0.9f)));
                draw.AddRectFilled(fish - new Vector2(pixel, 0f), fish + new Vector2(0f, pixel), Of(new Vector3(0.55f, 0.62f, 0.75f)));
            }

            return;
        }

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
}
