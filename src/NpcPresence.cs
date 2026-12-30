using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace MapSidebar;

// The game's data keeps the spot of every quest NPC long after they've left. One is left off the lists only when both
// are true: you're past every quest that names them, and you've been to the spot and found nobody. Some background
// characters stay put after their quest, and nothing in the data says which, so anyone standing there is never hidden.
public sealed partial class MapSidebarWindow
{
    private sealed class NpcQuest
    {
        public uint Quest;
        public bool Gives;
        public bool EndsHere;
        public readonly HashSet<int> Steps = new();
        public int LastStep;
    }

    // Near enough that an NPC standing there is certain to be loaded, and how far one may have walked from its spot.
    private const float Wander = 50f;
    // Real people can go uncreated well inside the game's usual range, so "nobody there" only counts from close by.
    private const float NobodyWithin = 15f;
    private const float NobodyHeight = 6f;
    // People can stay untargetable for a while after you zone in, so nobody is written off before this.
    private const int SettleBeforeAbsent = 10000;
    private Dictionary<uint, List<NpcQuest>>? npcQuests;
    private uint presenceZone;
    private readonly System.Diagnostics.Stopwatch presenceSince = new();

    // NPCs who are only there for quests, and the quests that name them. Anyone with another job is not in here.
    private Dictionary<uint, List<NpcQuest>> NpcQuests()
    {
        if (npcQuests != null)
            return npcQuests;

        var map = new Dictionary<uint, Dictionary<uint, NpcQuest>>();
        NpcQuest? Named(uint npc, uint quest)
        {
            // NPC ids start at a million; smaller and larger numbers in these fields are places and objects.
            if (npc is < 1000000 or >= 2000000)
                return null;
            if (!map.TryGetValue(npc, out var quests))
                map[npc] = quests = new Dictionary<uint, NpcQuest>();
            if (!quests.TryGetValue(quest, out var named))
                quests[quest] = named = new NpcQuest { Quest = quest };
            return named;
        }

        foreach (var quest in dataManager.GetExcelSheet<Quest>())
        {
            if (quest.Name.IsEmpty)
                continue;

            if (Named(quest.IssuerStart.RowId, quest.RowId) is { } giver)
                giver.Gives = true;
            if (Named(quest.TargetEnd.RowId, quest.RowId) is { } end)
                end.EndsHere = true;
            foreach (var part in quest.QuestParams)
                if (part.ScriptInstruction.ExtractText().StartsWith("ACTOR", StringComparison.Ordinal))
                    Named(part.ScriptArg, quest.RowId);
            foreach (var part in quest.QuestListenerParams)
                if (Named(part.Listener, quest.RowId) is { } actor)
                {
                    actor.Steps.Add(part.ActorSpawnSeq);
                    actor.LastStep = Math.Max(actor.LastStep, part.ActorSpawnSeq);
                }
        }

        var bases = dataManager.GetExcelSheet<ENpcBase>();
        questNamed = map.Keys.ToHashSet();
        npcQuests = new Dictionary<uint, List<NpcQuest>>();
        foreach (var (npc, quests) in map)
        {
            // Quest ids sit at 0x0001xxxx; anything else they offer (shops, talk, guild work) keeps them listed.
            if (bases.GetRowOrDefault(npc) is not { } row || row.ENpcData.Any(d => d.RowId != 0 && d.RowId >> 16 != 1))
                continue;
            foreach (var offered in row.ENpcData.Where(d => d.RowId >> 16 == 1))
                Named(npc, offered.RowId);
            npcQuests[npc] = quests.Values.ToList();
        }

        log.Information("[Lists] {0} NPCs are only there for quests.", npcQuests.Count);
        return npcQuests;
    }

    private HashSet<uint> questNamed = new();

    // The data flags some NPCs as hidden until something shows them (it reads 0 or 7; the meaning is worked out from
    // the spots checked in game). Flagged and named by a quest, they need one open to you.
    private bool WaitsForQuest(uint npc)
    {
        NpcQuests();
        return dataManager.GetExcelSheet<ENpcBase>().GetRowOrDefault(npc) is { } row && row.Invisibility != 0
            && (questNamed.Contains(npc) || row.ENpcData.Any(d => d.RowId >> 16 == 1));
    }

    // Where you are with the quests that name them. Something seen to be absent only counts while this is unchanged.
    private unsafe string QuestState(uint npc)
    {
        var manager = QuestManager.Instance();
        // The story moving on is a change too: what was learned before it no longer holds.
        var story = InStory(npc) is { } shown ? (shown ? "in;" : "out;") : string.Empty;
        if (manager == null || !NpcQuests().TryGetValue(npc, out var quests))
            return story;

        return story + string.Join(",", quests.Select(q =>
        {
            var id = (ushort)(q.Quest & 0xFFFF);
            return QuestManager.IsQuestComplete(q.Quest) ? "d"
                : manager->IsQuestAccepted(id) ? QuestManager.GetQuestSequence(id).ToString() : "n";
        }));
    }

    // One character has an id of their own for each place a quest puts them, so the same name shows up several times.
    // This works out which of those places they're at, from the quest you're on.
    private unsafe void ChooseSpots(List<MapEntity> all, uint zone)
    {
        var quests = NpcQuests();
        var manager = QuestManager.Instance();
        var sheet = dataManager.GetExcelSheet<Quest>();
        if (manager == null)
            return;

        bool Under(uint quest) => manager->IsQuestAccepted((ushort)(quest & 0xFFFF));
        int Step(uint quest) => QuestManager.GetQuestSequence((ushort)(quest & 0xFFFF));
        bool CanTake(uint quest)
        {
            if (QuestManager.IsQuestComplete(quest) || sheet.GetRowOrDefault(quest) is not { } row)
                return false;
            var before = row.PreviousQuest.Where(p => p.RowId != 0).ToList();
            return before.Count == 0 || before.Any(p => QuestManager.IsQuestComplete(p.RowId));
        }

        questedNow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var drop = new HashSet<MapEntity>();
        // Only proper names: two "worried villager"s are two people, not one who moves.
        foreach (var named in all.Where(e => e.HasPosition && e.Category == EntityCategory.Npc && OnePerson(e.Name))
                     .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            // Anyone with a shop or no quest at all stays as they are, and so does anyone in a repeatable quest.
            var spots = named.Where(e => quests.TryGetValue(e.DataId, out var q)
                && q.All(x => sheet.GetRowOrDefault(x.Quest) is { IsRepeatable: false })).ToList();
            if (spots.Count < 2)
                continue;

            var links = spots.SelectMany(e => quests[e.DataId].Select(q => (Spot: e, Q: q))).ToList();
            var keep = links.Where(l => Under(l.Q.Quest)
                && (l.Q.Steps.Contains(Step(l.Q.Quest)) || (l.Q.EndsHere && Step(l.Q.Quest) == 255))).Select(l => l.Spot).ToHashSet();
            var why = "the step you're on";
            if (keep.Count > 0)
                questedNow.Add(named.Key);
            if (keep.Count == 0)
            {
                // Nothing on a quest of yours puts them anywhere. So only where you've seen them stay, or where a quest
                // you can pick up starts. Anywhere else would be a guess, and a marker with nobody at it.
                keep = links.Where(l => l.Q.Gives && !Under(l.Q.Quest) && CanTake(l.Q.Quest)).Select(l => l.Spot).ToHashSet();
                keep.UnionWith(spots.Where(e => config.SeenNpcs.Contains(SpotKey(zone, e))));
                why = keep.Count == 0 ? "nowhere to be found" : "a quest to pick up, or where you've seen them";
            }

            var pointed = spots.Where(e => marked.Contains(e.DataId)).ToList();
            if (pointed.Count > 0)
            {
                keep.UnionWith(pointed);
                why = "where a quest marker is";
                questedNow.Add(named.Key);
            }

            drop.UnionWith(spots.Where(e => !keep.Contains(e)));
            var said = $"{keep.Count} of {spots.Count} spots, {why}";
            if (!spotChoices.TryGetValue(named.Key, out var before) || before != said)
            {
                spotChoices[named.Key] = said;
                log.Information("[Lists] {0}: showing {1}.", named.Key, said);
            }
        }

        all.RemoveAll(drop.Contains);
    }

    private readonly Dictionary<string, string> spotChoices = new();

    private static string SpotKey(uint zone, MapEntity e) => $"{zone}:{e.DataId}:{(int)e.World.X}:{(int)e.World.Z}";

    // How many places the game's data puts each name, anywhere in the world.
    private Dictionary<string, int>? places;

    private int Places(string name)
    {
        if (places == null)
        {
            var residents = dataManager.GetExcelSheet<ENpcResident>();
            places = dataManager.GetExcelSheet<Level>().Where(l => l.Type == 8)
                .Select(l => (Name: residents.GetRowOrDefault(l.Object.RowId)?.Singular.ExtractText() ?? string.Empty,
                    Place: (l.Territory.RowId, (int)l.X / 5, (int)l.Z / 5)))
                .Where(x => x.Name.Length > 0)
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Place).Distinct().Count(), StringComparer.OrdinalIgnoreCase);
        }

        return places.GetValueOrDefault(name);
    }

    private bool Moves(string name) => Places(name) > 1;

    // Who the files can't vouch for: someone with nothing of their own to do (no talk, no shop, no other role) is only
    // put there by a quest, and a story character turns up all over the world.
    private bool NeedsProof(MapEntity e) =>
        dataManager.GetExcelSheet<ENpcBase>().GetRowOrDefault(e.DataId) is { } row
        && (row.ENpcData.All(d => d.RowId == 0 || d.RowId >> 16 == 1) || (OnePerson(e.Name) && Places(e.Name) >= 20));

    // Sure only of someone you've seen, or who has a job and only ever one place. A quest NPC comes and goes with your
    // progress, and a character the data puts in several places could be at any of them.
    private bool Unsure(List<MapEntity> group)
    {
        if (!TablesReady())
            return false;

        uint zone = clientState.TerritoryType;
        var name = group[0].Name;
        if (group[0].Category != EntityCategory.Npc || config.NpcSightings.ContainsKey($"{zone}:{name}")
            || group.Any(e => marked.Contains(e.DataId))
            || group.Any(e => e.HasPosition && config.SeenNpcs.Contains(SpotKey(zone, e))))
            return false;

        return group.All(e => NpcQuests().ContainsKey(e.DataId)) || (OnePerson(name) && (group.Count > 1 || Moves(name)))
            || group.All(OldCopy);
    }

    private readonly HashSet<uint> oldSaid = new();

    private void DrawUnsure(List<MapEntity> group)
    {
        if (!Unsure(group))
            return;

        if (group.All(OldCopy) && oldSaid.Add(group[0].DataId))
            log.Information("[Lists] {0} ({1}) is marked unsure: looks left over from a quest.", group[0].Name, group[0].DataId);

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.PushFont(Dalamud.Interface.UiBuilder.IconFont);
        ImGui.TextColored(Theme.Muted, Dalamud.Interface.FontAwesomeIcon.QuestionCircle.ToIconString());
        ImGui.PopFont();
        if (ImGui.IsItemHovered())
            Hint.Text(group.All(OldCopy)
                ? "Unsure they're here: this looks left over from a quest you can't take now,\nand you haven't seen them yet."
                : "Unsure they're here: they come and go or turn up in several places,\nand you haven't seen them yet.");
    }

    // "Alpa" or "M'zhet Tia" is one person; "Alliance recruit" or "Ananta sentry" is any number of them.
    private static bool OnePerson(string name) => name.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => char.IsUpper(w[0]));

    private HashSet<string> questedNow = new(StringComparer.OrdinalIgnoreCase);

    // A character's spare copies: no quest names them and there is nothing to do with them, while another copy has a job.
    private void DropSpares(List<MapEntity> all)
    {
        var bases = dataManager.GetExcelSheet<ENpcBase>();
        bool Idle(MapEntity e) => bases.GetRowOrDefault(e.DataId) is { } row && row.ENpcData.All(d => d.RowId == 0);

        var drop = new HashSet<MapEntity>();
        foreach (var named in all.Where(e => e.Category == EntityCategory.Npc && OnePerson(e.Name))
                     .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (named.Count() > 1 && named.Any(e => !Idle(e)))
                drop.UnionWith(named.Where(e => Idle(e) && !NpcQuests().ContainsKey(e.DataId)));
        }

        all.RemoveAll(drop.Contains);
    }

    // Where you last saw someone beats anything worked out from the data.
    private void UseSightings(List<MapEntity> all, List<MapEntity> listed, uint zone)
    {
        foreach (var named in listed.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!config.NpcSightings.TryGetValue($"{zone}:{named.Key}", out var at))
                continue;

            var seenAt = new Vector3(at[0], at[1], at[2]);
            // A quest you're on may have moved them since.
            if (questedNow.Contains(named.Key))
                continue;

            all.RemoveAll(e => e.Category == EntityCategory.Npc && string.Equals(e.Name, named.Key, StringComparison.OrdinalIgnoreCase));
            var one = named.First();
            all.Add(new MapEntity { Category = EntityCategory.Npc, Name = one.Name, DataId = one.DataId, World = seenAt });
        }
    }

    // Writes down where each named person listed here is standing, when the game has them loaded.
    private bool NoteSightings(List<MapEntity> listed, Vector3 player, uint zone)
    {
        var around = objectTable.Where(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable)
            .GroupBy(o => o.Name.TextValue, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(o => Vector3.Distance(o.Position, player)).First().Position,
                StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var name in listed.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var key = $"{zone}:{name}";
            var known = config.NpcSightings.TryGetValue(key, out var at);
            var was = known ? new Vector3(at![0], at[1], at[2]) : default;
            if (around.TryGetValue(name, out var now))
            {
                if (known && Vector3.Distance(was, now) < 8f)
                    continue;

                config.NpcSightings[key] = new[] { now.X, now.Y, now.Z };
                log.Information("[Lists] Saw {0}; marking them where they are.", name);
                changed = true;
            }
            else if (known && Vector3.Distance(was, player) < NobodyWithin)
            {
                // Where they were, and not there now.
                changed |= config.NpcSightings.Remove(key);
            }
        }

        return changed;
    }

    // NPCs the game is pointing at with a quest marker, anywhere in the zone. Those are certainly there.
    private HashSet<uint> marked = new();
    private string markedSaid = string.Empty;

    private unsafe void ReadMarked(uint zone)
    {
        var found = new HashSet<uint>();
        var map = FFXIVClientStructs.FFXIV.Client.Game.UI.Map.Instance();
        if (map != null)
        {
            var levels = dataManager.GetExcelSheet<Level>();
            void Take(FFXIVClientStructs.FFXIV.Client.Game.UI.MarkerInfo info)
            {
                foreach (var data in info.MarkerData)
                    if (data.TerritoryTypeId == zone && levels.GetRowOrDefault(data.LevelId) is { } level
                        && level.Object.RowId is >= 1000000 and < 2000000)
                        found.Add(level.Object.RowId);
            }

            foreach (var info in map->QuestMarkers)
                Take(info);
            foreach (var info in map->UnacceptedQuestMarkers)
                Take(info);
        }

        marked = found;
        var said = string.Join(", ", found.Select(id => dataManager.GetExcelSheet<ENpcResident>().GetRowOrDefault(id)?.Singular.ExtractText())
            .Where(n => !string.IsNullOrEmpty(n)).OrderBy(n => n));
        if (said != markedSaid)
        {
            markedSaid = said;
            log.Information("[Lists] Quest markers confirm {0} NPCs here: {1}.", found.Count, said);
        }
    }

    private string hiddenSaid = string.Empty;

    // Told from the game's files and your quest history, so a whole zone at once. Those the files can't vouch for are
    // listed while something shows they're out: a quest they offer you, the step of one you're on, or a quest marker.
    private bool Gone(uint zone, uint npc) =>
        !marked.Contains(npc) && !OnStep(npc) && (OutOfSeason(zone, npc) || InStory(npc) == false);

    private bool Listable(uint zone, MapEntity e)
    {
        if (marked.Contains(e.DataId) || OnStep(e.DataId))
            return true;
        if (OutOfSeason(zone, e.DataId))
            return false;
        if (InStory(e.DataId) is { } shown)
            return shown;

        return (!WaitsForQuest(e.DataId) && !NeedsProof(e)) || Offered(e.DataId)
            // Having seen them counts only for those with more to them than a quest, which can finish and take them away.
            || (!QuestOnly(e.DataId) && config.SeenNpcs.Contains(SpotKey(zone, e)));
    }

    private void HideQuestOnly(List<MapEntity> all, uint zone)
    {
        var removed = all.RemoveAll(e => e.HasPosition && e.Category switch
        {
            EntityCategory.Npc => !Listable(zone, e),
            // A shop needs no quest to be there, but it can still belong to an event or a part of the story.
            EntityCategory.Vendor or EntityCategory.Repair or EntityCategory.CardPlayer => Gone(zone, e.DataId),
            _ => false,
        });

        var said = $"{zone}: {removed} unproven spots left off";
        if (said != hiddenSaid)
        {
            hiddenSaid = said;
            log.Information("[Lists] {0}.", said);
        }
    }

    // Everyone the current step of any quest you're on uses, whatever else they do.
    private readonly HashSet<uint> stepUsers = new();

    private unsafe void ReadSteps()
    {
        stepUsers.Clear();
        var manager = QuestManager.Instance();
        if (manager == null)
            return;

        var sheet = dataManager.GetExcelSheet<Quest>();
        foreach (var work in manager->NormalQuests)
        {
            if (work.QuestId == 0 || sheet.GetRowOrDefault(work.QuestId + 65536u) is not { } quest)
                continue;

            foreach (var part in quest.QuestListenerParams)
                if (part.ActorSpawnSeq == work.Sequence)
                    stepUsers.Add(part.Listener);
            if (work.Sequence == 255)
                stepUsers.Add(quest.TargetEnd.RowId);
        }
    }

    private bool OnStep(uint npc) => stepUsers.Contains(npc);

    // The quest and place tables take a good fraction of a second to read, so that happens off the game's thread. Until
    // they're in, the lists show everyone.
    private System.Threading.Tasks.Task? reading;

    private bool TablesReady()
    {
        reading ??= System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var took = System.Diagnostics.Stopwatch.StartNew();
                NpcQuests();
                Places(string.Empty);
                Offers();
                StoryNpcs();
                StoryNames();
                QuestEvents();
                log.Information("[Lists] NPC tables read in the background in {0} ms.", took.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[Lists] Couldn't read the NPC tables.");
                throw;
            }
        });
        return reading.IsCompletedSuccessfully;
    }

    // Someone just created can't be targeted for a moment, so only a spot that stays that way counts.
    private const int AbsentAfter = 3000;
    private readonly Dictionary<string, (long Since, long Last)> missing = new();

    private bool StillMissing(string spot)
    {
        var now = Environment.TickCount64;
        // A break in the watching starts the wait again.
        var since = missing.TryGetValue(spot, out var was) && now - was.Last < 1500 ? was.Since : now;
        missing[spot] = (since, now);
        return now - since >= AbsentAfter;
    }

    // The quests each NPC is out for before you've accepted them: the ones they offer, or are placed for from the start.
    private ILookup<uint, uint>? offers;

    private ILookup<uint, uint> Offers() => offers ??= dataManager.GetExcelSheet<Quest>()
        .Where(q => q.RowId > 65536)
        .SelectMany(q => q.QuestListenerParams.Where(p => p.ActorSpawnSeq == 0 && p.Listener != 0).Select(p => p.Listener)
            .Append(q.IssuerStart.RowId).Distinct().Select(npc => (Npc: npc, Quest: q.RowId)))
        .Where(x => x.Npc is >= 1000000 and < 2000000)
        .ToLookup(x => x.Npc, x => x.Quest);

    // Whether they have a quest you could take now: not done, not already on it, and what comes before it finished.
    private unsafe bool Offered(uint npc)
    {
        var manager = QuestManager.Instance();
        if (manager == null)
            return false;

        var sheet = dataManager.GetExcelSheet<Quest>();
        foreach (var id in Offers()[npc])
        {
            if (QuestManager.IsQuestComplete(id) || manager->IsQuestAccepted(id) || sheet.GetRowOrDefault(id) is not { } quest)
                continue;

            if (OpenToYou(quest))
                return true;
        }

        return false;
    }

    // Nothing shuts it off and what comes before it is finished.
    private static bool OpenToYou(Quest quest)
    {
        var locks = quest.QuestLock.Where(p => p.RowId != 0).Select(p => p.RowId).ToList();
        if (locks.Count > 0 && (quest.QuestLockJoin == 1
            ? locks.All(p => QuestManager.IsQuestComplete(p))
            : locks.Any(p => QuestManager.IsQuestComplete(p))))
            return false;

        var before = quest.PreviousQuest.Where(p => p.RowId != 0).Select(p => p.RowId).ToList();
        return before.Count == 0 || (quest.PreviousQuestJoin == 2
            ? before.Any(p => QuestManager.IsQuestComplete(p))
            : before.All(p => QuestManager.IsQuestComplete(p)));
    }

    // Names the game's story list moves about, under any of their ids.
    private HashSet<string>? storyNames;

    private HashSet<string> StoryNames()
    {
        if (storyNames != null)
            return storyNames;

        var residents = dataManager.GetExcelSheet<ENpcResident>(Dalamud.Game.ClientLanguage.English);
        return storyNames = dataManager.GetExcelSheet<ENpcBase>()
            .Where(b => b.ENpcData.Any(d => d.RowId >> 16 == 0x1A))
            .Select(b => residents.GetRowOrDefault(b.RowId)?.Singular.ExtractText() ?? string.Empty)
            .Where(n => n.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    // Likely left over from a quest: only ordinary talk, a story character under another id, and none of its quests
    // open to you. It caught real leftovers but one real person too, so it only earns the question mark.
    private unsafe bool OldCopy(MapEntity e)
    {
        var manager = QuestManager.Instance();
        if (manager == null || OnStep(e.DataId) || StoryNpcs()[e.DataId].Any()
            || dataManager.GetExcelSheet<ENpcBase>().GetRowOrDefault(e.DataId) is not { } row
            || !row.ENpcData.All(d => d.RowId == 0 || (d.RowId >> 16) is 1 or 9 or 0x1F)
            || !NpcQuests().TryGetValue(e.DataId, out var quests) || !StoryNames().Contains(EnglishName(e.DataId)))
            return false;

        var sheet = dataManager.GetExcelSheet<Quest>();
        return quests.All(q => !manager->IsQuestAccepted((ushort)(q.Quest & 0xFFFF))
            && (QuestManager.IsQuestComplete(q.Quest) || sheet.GetRowOrDefault(q.Quest) is not { } quest || !OpenToYou(quest)));
    }

    // For a local check of the rules; without something implementing them these do nothing.
    partial void Score(uint zone, MapEntity e, bool there);

    partial void RecordChecks(uint zone, System.Numerics.Vector3 player);

    private string EnglishName(uint npc) =>
        dataManager.GetExcelSheet<ENpcResident>(Dalamud.Game.ClientLanguage.English).GetRowOrDefault(npc)?.Singular.ExtractText() ?? string.Empty;

    private bool QuestOnly(uint npc) =>
        dataManager.GetExcelSheet<ENpcBase>().GetRowOrDefault(npc) is { } row
        && row.ENpcData.All(d => d.RowId == 0 || d.RowId >> 16 == 1);

    private void HideGoneNpcs(List<MapEntity> all)
    {
        if (!TablesReady())
            return;

        uint zone = clientState.TerritoryType;
        if (zone != presenceZone)
        {
            presenceZone = zone;
            presenceSince.Restart();
            spotChoices.Clear();
            missing.Clear();
        }

        static bool Person(MapEntity e) => e.HasPosition && e.Category is EntityCategory.Npc or EntityCategory.Vendor
            or EntityCategory.Repair or EntityCategory.CardPlayer;
        static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

        ReadMarked(zone);
        ReadSteps();
        storyNow.Clear();
        var listed = all.Where(e => e.HasPosition && e.Category == EntityCategory.Npc && OnePerson(e.Name)).ToList();
        var player = objectTable.LocalPlayer;
        // Not while the zone is still filling in, or in a cutscene, when people are hidden.
        if (player != null && presenceSince.ElapsedMilliseconds > 5000
            && !condition[ConditionFlag.OccupiedInCutSceneEvent] && !condition[ConditionFlag.WatchingCutscene]
            && !condition[ConditionFlag.BetweenAreas])
        {
            var changed = NoteSightings(listed, player.Position, zone);
            var loaded = objectTable.Where(o => o.ObjectKind == ObjectKind.EventNpc).ToLookup(o => o.BaseId);
            foreach (var e in all.Where(Person))
            {
                var bodies = loaded[e.DataId].Where(o => Flat(o.Position, e.World) <= Wander).ToList();
                var spot = SpotKey(zone, e);
                var there = bodies.Any(o => o.IsTargetable);
                if (there)
                    missing.Remove(spot);
                // Nobody there, or nobody you can target, only means so from right by the spot: further off, people
                // who are there can read the same way.
                else if (presenceSince.ElapsedMilliseconds < SettleBeforeAbsent
                    || Flat(player.Position, e.World) > NobodyWithin || Math.Abs(player.Position.Y - e.World.Y) > NobodyHeight
                    || !StillMissing(spot))
                    continue;
                Score(zone, e, there);
                if (there)
                {
                    changed |= config.SeenNpcs.Add(spot);
                    changed |= config.AbsentUpClose.Remove(spot);
                }
                else
                {
                    var state = QuestState(e.DataId);
                    changed |= config.SeenNpcs.Remove(spot);
                    if (!config.AbsentUpClose.TryGetValue(spot, out var was) || was != state)
                    {
                        config.AbsentUpClose[spot] = state;
                        changed = true;
                        log.Information("[Lists] {0} isn't at their spot ({1}); leaving it off.", e.Name,
                            bodies.Count == 0 ? "nobody created" : "can't be targeted");
                    }
                }
            }

            if (changed)
                saveConfig();
            RecordChecks(zone, player.Position);
        }

        if (config.ShowFinishedNpcs)
            return;

        var why = new Dictionary<string, (string Name, string Rule)>();
        var left = all.Where(Person).ToList();
        void Note(string rule)
        {
            var now = all.Where(Person).ToList();
            foreach (var e in left.Except(now))
                why[SpotKey(zone, e)] = ($"{e.Name} ({e.Category})", rule);
            left = now;
        }

        ChooseSpots(all, zone);
        Note("one of several spots");
        all.RemoveAll(e => Person(e) && !marked.Contains(e.DataId)
            && config.AbsentUpClose.TryGetValue(SpotKey(zone, e), out var state) && state == QuestState(e.DataId));
        Note("found empty up close");
        HideQuestOnly(all, zone);
        Note("game data says not out");
        DropSpares(all);
        Note("spare copy");
        UseSightings(all, listed, zone);
        Note("moved to where you saw them");
        LogDropped(zone, left, why);
    }

    private uint listedZone;
    private Dictionary<string, string> listedBefore = new();

    // Everyone who was on the list a moment ago and isn't now, with what took them off.
    private void LogDropped(uint zone, List<MapEntity> now, Dictionary<string, (string Name, string Rule)> why)
    {
        var current = new Dictionary<string, string>();
        foreach (var e in now)
            current[SpotKey(zone, e)] = e.Name;

        if (zone == listedZone && listedBefore.Count != current.Count)
            log.Information("[Lists] {0}: people listed {1} -> {2}.", zone, listedBefore.Count, current.Count);
        if (zone == listedZone)
            foreach (var gone in listedBefore.Keys.Where(k => !current.ContainsKey(k)))
            {
                var (name, rule) = why.GetValueOrDefault(gone, (listedBefore[gone], "not in the data any more"));
                log.Information("[Lists] {0}: {1} left the list: {2}.", zone, name, rule);
            }

        listedZone = zone;
        listedBefore = current;
    }
}
