using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Shader;

namespace MapSidebar;

// A little pixel version of your character on the sky card: your race, your real hair, skin and eye colours,
// the colours of what you're wearing, your class's weapon or tool, and an umbrella when it rains. Now and then it
// does something or wanders off a few steps, turning side on to walk.
public sealed partial class MapSidebarWindow
{
    private const int SelfWide = 22;
    // The body is drawn 16 wide, this far in, leaving room for what's held.
    private const int SelfIn = 3;
    private const int SelfHigh = 22;

    private readonly record struct SelfLook(byte Race, bool Female, Vector3 Hair, Vector3 Skin, Vector3 Eyes);

    private SelfLook selfLook = new(1, true, new(0.45f, 0.3f, 0.22f), new(0.92f, 0.76f, 0.66f), new(0.3f, 0.45f, 0.6f));
    private long selfLookedAt;
    private ulong selfStamp;
    private long selfAgainAt;

    // The game keeps the colours your character is drawn with; they're read now and then, not every frame.
    private unsafe void LookAtSelf(IPlayerCharacter player)
    {
        if (player.Address == nint.Zero)
            return;

        var character = (Character*)player.Address;
        var now = Environment.TickCount64;
        // A change of class, clothes or weapon is picked up at once, and looked at again once the game has
        // finished dressing you. Otherwise every couple of seconds is plenty.
        var stamp = (ulong)player.ClassJob.RowId + ((ulong)character->DrawData.CustomizeData.Hairstyle << 8);
        foreach (var piece in character->DrawData.EquipmentModelIds)
            stamp = (stamp * 31) + piece.Id + ((ulong)piece.Variant << 16) + ((ulong)piece.Stain0 << 24);
        var weapon = character->DrawData.WeaponData[0].ModelId;
        stamp = (stamp * 31) + weapon.Id + ((ulong)weapon.Type << 16) + ((ulong)weapon.Variant << 32) + ((ulong)weapon.Stain0 << 48);
        if (stamp != selfStamp)
        {
            selfStamp = stamp;
            selfAgainAt = now + 700;
        }
        else if (selfAgainAt != 0 && now >= selfAgainAt)
        {
            selfAgainAt = 0;
        }
        else if (now - selfLookedAt < 2000)
        {
            return;
        }

        selfLookedAt = now;
        var look = selfLook with { Race = character->DrawData.CustomizeData.Race, Female = character->DrawData.CustomizeData.Sex == 1 };
        var drawn = character->GameObject.DrawObject;
        if (drawn != null && drawn->GetObjectType() == ObjectType.CharacterBase
            && ((CharacterBase*)drawn)->GetModelType() == CharacterBase.ModelType.Human)
        {
            var human = (Human*)drawn;
            selfHair = HairOf(human->RaceSexId, human->HairId);
            if (human->CustomizeParameterCBuffer != null)
            {
                var colours = human->CustomizeParameterCBuffer->TryGetBuffer<CustomizeParameter>();
                if (colours.Length > 0)
                {
                    // Kept squared by the game.
                    static Vector3 Root(float x, float y, float z) => new(
                        MathF.Sqrt(Math.Clamp(x, 0f, 1f)), MathF.Sqrt(Math.Clamp(y, 0f, 1f)), MathF.Sqrt(Math.Clamp(z, 0f, 1f)));
                    var c = colours[0];
                    look = look with
                    {
                        Hair = Root(c.MainColor.X, c.MainColor.Y, c.MainColor.Z),
                        Skin = Root(c.SkinColor.X, c.SkinColor.Y, c.SkinColor.Z),
                        Eyes = Root(c.LeftColor.X, c.LeftColor.Y, c.LeftColor.Z),
                    };
                }
            }
        }

        var data = character->DrawData.CustomizeData;
        // The game's live skin value reads near white, so the colour you chose comes from its own palette.
        if (ChosenSkin(data.Tribe, data.Sex, data.SkinColor) is { } skin)
            look = look with { Skin = skin };
        selfLook = look;
        var read = $"SELF-LOOK skin {Hex(look.Skin)} (choice {data.SkinColor}), hair {Hex(look.Hair)} (choice {data.HairColor}), eyes {Hex(look.Eyes)}, race {data.Race} tribe {data.Tribe} sex {data.Sex}";
        if (read != selfRead)
            log.Information(selfRead = read);

        // What's worn and held, as it looks (glamour and dye included).
        var worn = character->DrawData.EquipmentModelIds;
        for (var slot = 0; slot < selfWorn.Length && slot < worn.Length; slot++)
        {
            var piece = worn[slot].Id | ((ulong)worn[slot].Variant << 16);
            var (main, trim) = WornColour(slot, piece, worn[slot].Stain0);
            selfWorn[slot] = main;
            if (slot == 1)
                selfTrim = trim;
        }
        selfNoHat = character->DrawData.IsHatHidden;
        selfTrim = Accent(selfWorn, selfTrim);
        var dyed = new List<byte>();
        for (var slot = 0; slot < worn.Length && slot < selfWorn.Length; slot++)
            dyed.Add(worn[slot].Stain0);
        var gear = $"SELF-GEAR {string.Join(' ', selfWorn.Select(c => c is { } known ? Hex(known) : "none"))}, trim {(selfTrim is { } second ? Hex(second) : "none")}, dyes {string.Join(' ', dyed)}";
        if (gear != selfGear)
            log.Information(selfGear = gear);
    }

    private int selfHair;
    private string selfRead = string.Empty;

    private byte[]? selfColours;

    // The character creator's palette: 256 colours to a row, five rows to each clan and sex, skin the fourth.
    private Vector3? ChosenSkin(byte tribe, byte sex, byte choice)
    {
        selfColours ??= dataManager.GetFile("chara/xls/charamake/human.cmp")?.Data;
        var at = tribe == 0 ? -1 : (((21 + (5 * (((tribe - 1) * 2) + sex))) * 256) + choice) * 4;
        return selfColours == null || at < 0 || at + 3 > selfColours.Length ? null
            : new Vector3(selfColours[at], selfColours[at + 1], selfColours[at + 2]) / 255f;
    }

    private static string Hex(Vector3 c) => $"#{(int)(c.X * 255):x2}{(int)(c.Y * 255):x2}{(int)(c.Z * 255):x2}";
    private readonly Dictionary<(ushort, ushort), int> hairShapes = new();

    // Which of the doll's hair shapes your hairstyle is nearest, judged once from the game's model of it.
    private int HairOf(ushort body, ushort hair)
    {
        if (hair == 0)
            return 0;
        if (hairShapes.TryGetValue((body, hair), out var known))
            return known;

        var path = $"chara/human/c{body:0000}/obj/hair/h{hair:0000}/model/c{body:0000}h{hair:0000}_hir.mdl";
        var shape = dataManager.GetFile(path) is { } file ? HairShape.Of(HairShape.Points(file.Data)) : 0;
        return hairShapes[(body, hair)] = shape;
    }

    // Head, body, hands, legs, feet; null where nothing is worn or its colour isn't known.
    private readonly Vector3?[] selfWorn = new Vector3?[5];
    // The second colour of what's on your body: its trim.
    private Vector3? selfTrim;
    private string selfGear = string.Empty;
    private bool selfArmed;
    private readonly Dictionary<(int, ulong), (Vector3? Main, Vector3? Trim)> itemColours = new();

    // A dyed piece is its dye's colour; otherwise it's the main colour of the item's picture.
    private (Vector3? Main, Vector3? Trim) WornColour(int slot, ulong model, byte stain)
    {
        if ((model & 0xFFFF) == 0)
            return (null, null);

        if (stain != 0 && dataManager.GetExcelSheet<Lumina.Excel.Sheets.Stain>().GetRowOrDefault(stain) is { } dye)
            return (new Vector3((dye.Color >> 16) & 0xFF, (dye.Color >> 8) & 0xFF, dye.Color & 0xFF) / 255f, null);

        if (itemColours.TryGetValue((slot, model), out var known))
            return known;

        (Vector3?, Vector3?) found = (null, null);
        foreach (var item in dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>())
        {
            if (item.ModelMain != model || item.EquipSlotCategory.ValueNullable is not { } fits)
                continue;
            var right = slot switch
            {
                0 => fits.Head > 0,
                1 => fits.Body > 0,
                2 => fits.Gloves > 0,
                3 => fits.Legs > 0,
                4 => fits.Feet > 0,
                _ => fits.MainHand > 0,
            };
            if (!right)
                continue;
            found = IconColours(item.Icon, item.Rarity);
            break;
        }

        return itemColours[(slot, model)] = found;
    }

    // The colour that sets the outfit off. One piece on its own (purple stitching on a glove, a green stone in
    // a picture) doesn't get to repaint you: two pieces have to agree. Otherwise it's a lighter shade of your body's.
    private static Vector3? Accent(Vector3?[] worn, Vector3? onBody)
    {
        if (worn[1] is not { } body)
            return null;

        var strong = new List<(Vector3 Colour, float Hue)>();
        foreach (var piece in new[] { worn[0], onBody, worn[2], worn[3], worn[4] })
        {
            if (piece is not { } c)
                continue;
            var most = Math.Max(c.X, Math.Max(c.Y, c.Z));
            var spread = most - Math.Min(c.X, Math.Min(c.Y, c.Z));
            if (most < 0.25f || spread / most < 0.3f)
                continue;
            var hue = most == c.X ? (c.Y - c.Z) / spread : most == c.Y ? 2f + ((c.Z - c.X) / spread) : 4f + ((c.X - c.Y) / spread);
            strong.Add((c, (hue + 6f) % 6f * 60f));
        }

        var agreed = 1;
        Vector3? found = null;
        foreach (var (_, hue) in strong)
        {
            var alike = strong.Where(o => Math.Abs(((o.Hue - hue + 540f) % 360f) - 180f) < 25f).ToList();
            if (alike.Count <= agreed)
                continue;
            agreed = alike.Count;
            found = alike.MaxBy(o => o.Colour.X + o.Colour.Y + o.Colour.Z).Colour;
        }

        return found ?? Vector3.Lerp(body, Vector3.One, 0.18f);
    }

    // The two main colours of the item itself, without the tile behind it. Like is only averaged with like:
    // mixing gold trim with green stones would give an olive that's on neither.
    private (Vector3?, Vector3?) IconColours(uint icon, byte rarity)
    {
        if (ItemCut(icon, rarity) is not { } cut)
            return (null, null);

        // Twelve families of hue, then dark, middling and pale for what has hardly any.
        var sums = new Vector3[15];
        var counts = new int[15];
        var all = 0;
        for (var i = 0; i < cut.Kept.Length; i++)
        {
            if (!cut.Kept[i])
                continue;
            var c = cut.Pixels[i];
            var most = Math.Max(c.X, Math.Max(c.Y, c.Z));
            var spread = most - Math.Min(c.X, Math.Min(c.Y, c.Z));
            // Not the outline.
            if (most < 0.07f)
                continue;
            int family;
            if (spread < 0.09f || spread / most < 0.24f)
                family = most < 0.35f ? 12 : most < 0.7f ? 13 : 14;
            else
            {
                var hue = most == c.X ? (c.Y - c.Z) / spread : most == c.Y ? 2f + ((c.Z - c.X) / spread) : 4f + ((c.X - c.Y) / spread);
                family = (int)MathF.Floor((((hue + 6f) % 6f) * 2f) + 0.5f) % 12;
            }

            sums[family] += c;
            counts[family]++;
            all++;
        }

        if (all == 0)
            return (null, null);

        var main = 0;
        for (var i = 1; i < counts.Length; i++)
            if (counts[i] > counts[main])
                main = i;
        // The trim is the biggest real colour after that, if there's enough of it to be more than a speck.
        var trim = -1;
        for (var i = 0; i < 12; i++)
            if (i != main && counts[i] * 16 >= all && (trim < 0 || counts[i] > counts[trim]))
                trim = i;
        return (sums[main] / counts[main], trim < 0 ? null : sums[trim] / counts[trim]);
    }

    private enum SelfDoing { Stand, Wave, Look, Hop, Sit, Swing, Nap, Cheer, Sleep }

    private enum SelfView { Usual, Angle, Back }

    private readonly record struct SelfPose(SelfDoing Doing, double Into, float Offset, bool Side, bool Left, bool Walking,
        SelfWork Work = SelfWork.None, SelfView View = SelfView.Usual, bool Flying = false);

    // A way of walking, picked afresh every so often: side on, or at three quarters.
    private static SelfPose SelfStroll(double time, float offset, bool left, uint leg) => SelfRoll(leg, 11) < 0.5f
        ? new(SelfDoing.Stand, time, offset, true, left, true)
        : new(SelfDoing.Stand, time, offset, false, left, true, SelfWork.None, SelfView.Angle);

    // Mostly facing you when still, mostly at three quarters on the move; it is never shown side on. Picked for a
    // few seconds at a time. Only the spin reaction goes all the way round, three quarters standing in for the sides.
    private SelfSprite.View SelfFacing(double time, bool sitting, SelfPose pose)
    {
        if (selfTrick == SelfTrick.Spin && time - selfTrickAt < 1.0)
            return pose.Side ? SelfSprite.View.Angle : pose.View == SelfView.Back ? SelfSprite.View.Back : SelfSprite.View.Front;

        var angled = !sitting && (pose.Walking || pose.Flying) ? 0.8f : 0.4f;
        return SelfRoll((uint)(time / 6.0), 29) < angled ? SelfSprite.View.Angle : SelfSprite.View.Front;
    }

    private static float SelfRoll(uint slot, uint salt) => (((slot + salt) * 2654435761u) >> 8) % 1000 / 1000f;

    private bool selfGoing;
    private long selfAskedAt;

    // Whether the plugin is taking you to something; asked a few times a second, not every frame.
    private bool SelfTravelling()
    {
        if (Environment.TickCount64 - selfAskedAt > 250)
        {
            selfAskedAt = Environment.TickCount64;
            selfGoing = navigation.Busy;
        }

        return selfGoing;
    }

    // The game marks you away from the keyboard after a while without a touch.
    private bool SelfAway() => objectTable.LocalPlayer?.OnlineStatus.RowId is { } status and not 0
        && dataManager.GetExcelSheet<Lumina.Excel.Sheets.OnlineStatus>(Dalamud.Game.ClientLanguage.English)
            .GetRowOrDefault(status)?.Name.ExtractText() == "Away from Keyboard";

    // Sitting (in a chair or on the ground) or dozing in game; null when you're doing neither.
    private unsafe SelfDoing? SelfResting(IPlayerCharacter player)
    {
        var character = (Character*)player.Address;
        if (character == null || character->Mode is not (CharacterModes.InPositionLoop or CharacterModes.EmoteLoop))
            return null;

        var emote = dataManager.GetExcelSheet<Lumina.Excel.Sheets.EmoteMode>(Dalamud.Game.ClientLanguage.English)
            .GetRowOrDefault(character->ModeParam)?.StartEmote.ValueNullable?.Name.ExtractText() ?? string.Empty;
        return emote.StartsWith("Sit", StringComparison.OrdinalIgnoreCase) ? SelfDoing.Sit
            : emote.StartsWith("Doze", StringComparison.OrdinalIgnoreCase) ? SelfDoing.Sleep : null;
    }

    private Vector3 selfStoodAt;
    private long selfStepAt;
    private bool selfMoving;

    // Whether you're walking or riding about, looked at ten times a second.
    private bool SelfMoving(IPlayerCharacter player)
    {
        var now = Environment.TickCount64;
        if (now - selfStepAt >= 100)
        {
            var moved = Vector3.DistanceSquared(player.Position, selfStoodAt);
            // A long gap, or a long way at once (a teleport), isn't walking.
            selfMoving = now - selfStepAt < 500 && moved > 0.01f && moved < 100f;
            selfStoodAt = player.Position;
            selfStepAt = now;
        }

        return selfMoving;
    }

    // A few steps one way and back, facing the way it's going.
    private static SelfPose SelfShuffle(double time, float reach)
    {
        var turn = (float)(time % 2.4 / 2.4);
        var along = turn < 0.5f ? turn * 2f : 2f - (turn * 2f);
        return SelfStroll(time, -along * reach, turn < 0.5f, (uint)(time / 1.2));
    }

    private bool selfWasJumping;
    private double selfJumpedAt = -10;

    // How high it is off the ground, in its own pixels: a short arc each time you jump.
    private float SelfJump(double time)
    {
        var jumping = condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Jumping]
            || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Jumping61];
        if (jumping && !selfWasJumping)
            selfJumpedAt = time;
        selfWasJumping = jumping;

        var along = (time - selfJumpedAt) / 0.65;
        return along is >= 0 and < 1 ? (float)Math.Sin(along * Math.PI) * 6f : 0f;
    }

    // Stays where it is unless you're on your way to something; standing, it does a little thing now and then,
    // and sometimes turns side on. The same moment always picks the same thing.
    private static SelfPose SelfNow(double time, bool raining, bool going)
    {
        const double Every = 9.0;
        var slot = (uint)(time / Every);
        var into = time % Every;
        if (going)
            return SelfStroll(time, 0f, true, (uint)(time / 2.4));

        if (into < 3.5)
        {
            var doing = (SelfDoing)(int)(SelfRoll(slot, 1) * 8);
            // Sleeping is kept for when you really are dozing or away.
            if (doing == SelfDoing.Nap)
                doing = SelfDoing.Look;
            // And it only leaves the ground when you do.
            if (doing == SelfDoing.Hop)
                doing = SelfDoing.Wave;
            // The umbrella needs that arm.
            if (raining && doing is SelfDoing.Wave or SelfDoing.Cheer)
                doing = SelfDoing.Look;
            return new(doing, into, 0f, false, false, false);
        }

        // A little turn: side on, three quarters, or its back to you.
        var turn = into > 5 && into < 7 ? (int)(SelfRoll(slot, 3) * 5) : 0;
        return new(SelfDoing.Stand, into, 0f, turn == 1, SelfRoll(slot, 5) > 0.5f, false, SelfWork.None,
            turn == 2 ? SelfView.Angle : turn == 3 ? SelfView.Back : SelfView.Usual);
    }

    private bool selfNoHat;

    // Where the sprite's top left corner goes and how big its cells are. Anything worn is placed from this too,
    // so that it moves with the character to the very pixel.
    private (Vector2 From, float Cell) SelfOrigin(Vector2 at, float pixel, SelfPose pose)
    {
        var time = ImGui.GetTime();
        var (doing, into) = (pose.Doing, pose.Into);
        var working = pose.Work != SelfWork.None;
        var struck = working && pose.Work != SelfWork.Fish && SelfStruck(into) && doing != SelfDoing.Cheer && !selfDead
            && pose.Work != SelfWork.Cards;

        // Whole screen pixels to a cell, so it stays crisp; feet on the same ground at any size.
        var cell = Math.Max(1f, MathF.Round(pixel * 0.68f));
        // A slow one-cell bob, or a jump.
        var bob = pose.Walking && !pose.Flying ? (int)(into * 8) % 2 == 1 ? -cell : 0f
            : pose.Flying || selfSitting || doing is SelfDoing.Sit or SelfDoing.Sleep || time % 1.6 < 0.8 ? 0f : cell;
        var jump = pose.Flying ? 0f : SelfJump(time);
        if (jump > 0f)
            bob = -MathF.Round(jump * pixel);
        // A blow is a lunge the way it faces.
        var lunge = struck || (doing == SelfDoing.Swing && into % 0.8 >= 0.4) ? (pose.Left ? -2f : 2f) * cell : 0f;
        var from = new Vector2(MathF.Round(at.X + (SelfWide * pixel / 2f) - (SelfSprite.Wide * cell / 2f) + lunge),
            MathF.Round(at.Y + (SelfHigh * pixel) - (SelfSprite.High * cell) + bob));

        return (from, cell);
    }

    private void DrawSelf(ImDrawListPtr draw, Vector2 at, float pixel, SelfPose pose, bool raining, float alpha)
    {
        var time = ImGui.GetTime();
        var (doing, into) = (pose.Doing, pose.Into);
        var player = objectTable.LocalPlayer;
        var colours = new SelfSprite.Palette(selfLook.Hair, selfLook.Skin, selfLook.Eyes)
        {
            Hat = config.CardMeGearColours ? selfWorn[0] : null,
            Body = config.CardMeGearColours ? selfWorn[1] : null,
            Hands = config.CardMeGearColours ? selfWorn[2] : null,
            Trim = config.CardMeGearColours ? selfTrim : null,
            Legs = config.CardMeGearColours ? selfWorn[3] : null,
            Feet = config.CardMeGearColours ? selfWorn[4] : null,
        };

        var working = pose.Work != SelfWork.None;
        var struck = working && pose.Work != SelfWork.Fish && SelfStruck(into) && doing != SelfDoing.Cheer && !selfDead
            && pose.Work != SelfWork.Cards;
        var joyful = doing is SelfDoing.Wave or SelfDoing.Cheer;
        var figure = new SelfSprite.Figure
        {
            Race = selfLook.Race,
            Female = selfLook.Female,
            Hair = selfHair,
            Job = player?.ClassJob.RowId ?? 0,
            View = SelfFacing(time, selfSitting || doing is SelfDoing.Sit or SelfDoing.Sleep, pose),
            Left = pose.Left,
            Sit = selfSitting || doing is SelfDoing.Sit or SelfDoing.Sleep,
            Fly = pose.Flying,
            Shut = time % 4.3 < 0.14 || doing is SelfDoing.Nap or SelfDoing.Sleep || SelfTipped(time) > 0f,
            // Now and then it closes its eyes, content.
            Content = !working && time % 13.0 > 10.5,
            Happy = joyful,
            Glance = doing == SelfDoing.Look ? into % 1.6 < 0.8 ? -1 : 1 : 0,
            // Left foot, both down, right foot, both down.
            Step = pose.Walking && !pose.Flying ? ((int)(into * 8) % 4) switch { 0 => 1, 2 => 2, _ => 0 } : 0,
            Armed = selfArmed || working || doing == SelfDoing.Swing,
            Raining = raining,
            Cast = pose.Work == SelfWork.Fish,
            NoHat = selfNoHat,
            Sleeping = doing is SelfDoing.Nap or SelfDoing.Sleep && into % 1.4 > 0.4 ? into % 1.4 > 0.9 ? 2 : 1 : 0,
        };

        var (from, cell) = SelfOrigin(at, pixel, pose);
        // Where the rod ends, for the line: the cell furthest up and toward the water, rain's umbrella aside.
        if (pose.Work == SelfWork.Fish)
            selfRodTip = SelfSprite.Render(figure with { Raining = false, Sleeping = 0 }, colours).Keys.MinBy(c => c.X + c.Y);

        var tipped = SelfTipped(time);
        if (tipped > 0f)
        {
            // Over backwards about its feet, away from the way it faces.
            var feet = from + new Vector2(SelfSprite.Wide / 2f, SelfSprite.High - 3f) * cell;
            var (sin, cos) = MathF.SinCos(pose.Left ? tipped : -tipped);
            Vector2 Turn(Vector2 at) => feet + new Vector2(((at.X - feet.X) * cos) - ((at.Y - feet.Y) * sin), ((at.X - feet.X) * sin) + ((at.Y - feet.Y) * cos));
            // Lifted as it goes, so lying flat it rests on the ground rather than half under it.
            var rise = new Vector2(0f, -MathF.Sin(tipped) * cell * 10f);
            foreach (var ((x, y), colour) in SelfSprite.Render(figure, colours))
            {
                var corner = from + new Vector2(x * cell, y * cell);
                var (a, b, c, d) = (Turn(corner) + rise, Turn(corner + new Vector2(cell, 0f)) + rise,
                    Turn(corner + new Vector2(cell)) + rise, Turn(corner + new Vector2(0f, cell)) + rise);
                if (SelfShows((a + c) / 2f))
                    draw.AddQuadFilled(a, b, c, d, ImGui.GetColorU32(new Vector4(colour, alpha)));
            }

            return;
        }

        foreach (var ((x, y), colour) in SelfSprite.Render(figure, colours))
        {
            var corner = from + new Vector2(x * cell, y * cell);
            if (!SelfShows(corner + new Vector2(cell / 2f)))
                continue;
            draw.AddRectFilled(corner, corner + new Vector2(cell), ImGui.GetColorU32(new Vector4(colour, alpha)));
        }
    }

    private void DrawSelfOptions()
    {
        var bar = 150f * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        selfOptionsAt = ImGui.GetTime();
        if (config.CardMeFree)
            DrawPetMove();
        else
            DrawMoveButtons("me");
        Looks.Section("Where it is", "the card, the screen or the map", "box", true);
        var home = !config.CardMeFree ? 0 : config.CardMeOnMap ? 2 : 1;
        ImGui.SetNextItemWidth(bar);
        if (Chevrons.Combo("Where##self", ref home, "On the card\0Anywhere on screen\0Locked to the map\0"))
        {
            config.CardMeFree = home != 0;
            config.CardMeOnMap = home == 2;
            saveConfig();
        }

        if (!config.CardMeFree)
        {
            var inside = config.CardMeInside;
            if (ImGui.Checkbox("Keep inside the card (cut off at its edges)##self", ref inside))
            {
                config.CardMeInside = inside;
                saveConfig();
            }
        }

        if (config.CardMeFree)
        {
            // Back to the middle of the screen, with a heart so you see where.
            if (ImGui.Button("Reset position##self"))
            {
                config.CardMe = true;
                config.CardMeSpot = new Vector2(0.45f, 0.4f);
                config.CardMeMapSpot = new Vector2(0.45f, 0.4f);
                selfTrick = SelfTrick.Heart;
                selfTrickAt = ImGui.GetTime();
                saveConfig();
                log.Information("[Sky] Your pixel self is back in the middle of the screen.");
            }

            if (config.CardMeOnMap)
            {
                ImGui.TextDisabled("It moves and closes with the map.");
            }
            else
            {
                if (!config.CardMeStays)
                    ImGui.TextDisabled("It only shows while the map is open.");

                var stays = config.CardMeStays;
                if (ImGui.Checkbox("Keep it on screen with the map closed##self", ref stays))
                {
                    config.CardMeStays = stays;
                    saveConfig();
                }
            }
        }

        Looks.End();

        Looks.Section("How it looks", "your pixel self's size and clothes", "dot");
        ImGui.SetNextItemWidth(bar);
        var layer = config.CardMeBehind ? 1 : 0;
        if (Chevrons.Combo("Layer##self", ref layer, "In front of the writing\0Behind the writing\0"))
        {
            config.CardMeBehind = layer == 1;
            saveConfig();
        }

        var geared = config.CardMeGearColours;
        if (ImGui.Checkbox("Clothes in your gear's colours##self", ref geared))
        {
            config.CardMeGearColours = geared;
            saveConfig();
        }

        var walks = config.CardMeWalk;
        if (ImGui.Checkbox("Moves when you do##self", ref walks))
        {
            config.CardMeWalk = walks;
            saveConfig();
        }

        var size = config.CardMeZoom;
        if (Sliders.Float("Size##self", ref size, 1f, 8f, "%.1f", bar + ImGui.GetFrameHeight(), out var done, new Configuration().CardMeZoom))
            config.CardMeZoom = Math.Clamp(size, 1f, 8f);
        if (done)
            saveConfig();
        Looks.End();
    }
}
