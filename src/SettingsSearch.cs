using System;
using System.Collections.Generic;
using System.Linq;

namespace MapSidebar;

/// <summary>The words on each settings card, so the search can find the card an option is on.</summary>
internal static class SettingsSearch
{
    private static readonly Dictionary<string, string> Words = new()
    {
        ["setup"] = "Needed|Zone mesh|Zone mesh ready|Zone mesh still building|Optional|Combat plugin|TextAdvance|Gathering hand-off|Fishing hand-off|Third-party plugins aren't checked by Dalamud. Add them at your own risk.|Your character|Miner, botanist and fisher gearsets|All saved.|Lantern can't switch to a job without one.|Bags|Bags have room|Bags are full|Get|When needed|Off|Copy repository|Paste it in /xlsettings, Experimental, Custom Plugin Repositories|Source code",
        ["updates"] = "Check for updates when the plugin loads|Also say so in chat when there is one|Show what's new after an update|What's new|Check now|Open on GitHub|Offer Will-o-Patchwisp when updating|Show the + on the quickbar|Test: pretend an update is available",
        ["share"] = "Copy settings code|Copied. Chat commands and your webhook are left out.|Paste a settings code|Import (replaces your settings)|Copy bug report|Copied Lantern's recent log lines. Read them over before you post them.",
        ["history"] = "No finished runs yet. Runs over 10 seconds are kept.",
        ["automation"] = "Turn on automation|Farm, Gather, Fish, FATEs, walking, repairs and hand-off|banned",
        ["lists"] = "Also list the ones with nothing in them|Hide Crystals & Currents once all are found|Sightseeing: only ones you can do now",
        ["players"] = "Show within (yalms)",
        ["extratabs"] = "No tabs yet.|Delete|Add tab|Toolbox",
        ["fashion"] = "Check for new Fashion Reports|Check now|Remind me in chat until it's done|Remind every|paste a report",
        ["buttons"] = "Teleport|Timers|Pixel self|Tips and updates|Add your own button|hide buttons|quickbar",
        ["instances"] = "Save to a file|Open Discord|dungeons|instances|share sightings|monsters",
        ["flashing"] = "Flash the Toolbox bar for a new Fashion Report|Flash the Fashion report count|Flash the ? button when there's an update",
        ["mapmarks"] = "Shade spawn areas|Show ticked entries on the minimap|Respawn timers (map, list and panel)|Draw the route you're travelling|Mark crystals and currents you haven't got yet|Show FATE monsters",
        ["ordercolours"] = "A different colour for each ticked entry|Reset colours|A colour you gave an entry yourself still wins. After the 8th they start over. Mining, botany and fishing keep to their own shades.",
        ["panel"] = "Show Lantern on the map|Its buttons show in the list instead.|What it lists (also in its right-click menu, under Show):|Corner of the map|Upper left|Upper right|Lower right|Lower left|Menu width|Menu text size|Show the farm goal and session|Reset menu colours|Right-click Lantern on the map to change its colours.",
        ["appearance"] = "List position|Left of the map|Right of the map|Undocked (move and resize it)|Reset list position|Show the sky card at the top of the list",
        ["skycard"] = "Card|Text|Box|Sky|Template|Background|Sun style|Height|Move parts (drag them on the card)|Put the parts back|Saved appearances|Show|Sun and moon|Your pixel self|Weather animation|Eorzea time|Weather icon|Zone name|Coordinates|The weather icon|The coordinates|The zone name|The time and timers|Font|Nunito|Size (px)|Easier to read (shade behind text)|Weight|Normal|Text stroke|Colour|Thickness|Day text|Night text|Day background|Night background|Border|Round corners|Follows the time|Always day|Always night|Weather|Follows the zone|Debug|Reset appearance|Copy code|Shared card|Copied this card's code.|Paste code|The clipboard doesn't hold a card code.|Name for this appearance|Save|Nothing saved yet.|Appearance|Show coordinates|Size %|Usual|Stroke|Same as the card|Lines|How many lines|One|Two|Three|Where this name breaks|Wherever it fits|Show zone name|Preview a time and weather|Previous|Next|Go through them all, 3 s each",
        ["theme"] = "Theme|Pink text colour|Reset|New theme|Paste code|Press New theme to make your own from the colours you see now.|Name|Background|Side bar|Text|Accent|Copy share code|Delete this theme",
        ["font"] = "Font",
        ["season"] = "Season decorations|Holiday decorations|Rotate the items|Fewest items at a time|Most items at a time|Item opacity|Item speed|Smallest item|Largest item|Season|Seasons are the northern hemisphere's.|Which to show|Your own holidays|New holiday|Paste code|Delete this holiday|Starts|Ends|Colours|Add|Remove|Icons (click one to remove it)|Add icon|Items fall (off: they rise)|Garland along the top|Copy share code",
        ["combat"] = "Combat plugin|Rotation Solver|BossMod|Wrath Combo|Custom commands|None (basic attack only)|Command to turn it on|Command to turn it off|Rest below this health|Off|Farm stops pulling new monsters until you recover. It still fights back.|Current class|No gearset for the chosen class|Fight as|Farm puts on that class's highest item level gearset before it starts.",
        ["hunting"] = "Chase distance|Look around empty camps|Kills per favourite|Untimed monster dot returns after|Lantern times each monster when you stay near where it died, and shows a countdown once it has. Hunt marks go by their rank.",
        ["travel"] = "Mount up for longer trips|Ride trips longer than",
        ["care"] = "Stop Farm and Gather when your bags are full|Stop when gear falls below|Off|Food to eat during runs (item id, 0 is none)",
        ["fates"] = "When chaining, take on:|Bonus experience FATEs first|Go back to where you started while waiting|Stop at level|Off|Stop after FATEs|Stop after|Stop at gemstones held|Skipped by name (click to take back):",
        ["gathering"] = "Starting amount|Give up after|Gather gives up after this many nodes in a row without the item you picked.|Stop gathering when your bags are full",
        ["gatherskills"] = "Use gathering skills|Collectability|hidden items|aetherial reduction|miner|botanist|GP",
        ["cordials"] = "Drink cordials while gathering|Hi-Cordial|Watered Cordial|Minimum GP|Maximum GP",
        ["gatherhandoff"] = "Gathering|Gather & Chill|GatherBuddy Reborn|Will-o-Lantern does it|Custom command|hand-off",
        ["handoff"] = "Show plugin on/off messages in chat|Turn plugins on and off as their task needs them|Don't turn off plugins that were already on before the task|Finished after doing nothing for|A plugin that was off is turned on for the job, then off again when you press Stop, start another job,|The plugin used is turned off after the job, even if it was already on before.|Hunting (Farm)|Fishing|Choices are tried from the top. The next one is used if a plugin isn't loaded, doesn't know the command,|Will-o-Lantern does it|Custom command|Quests to be done with|Questionable|Questionable isn't loaded, so there's no play button until it is.",
        ["alerts"] = "A rank|Text alert (chat line and pop-up)|Sound alert|S rank|FATEs|For marks loaded near you, and FATEs appearing in your zone.",
        ["timed"] = "Alert before a ticked timed fish or node comes up|Play a sound too|Warn this long before|Tick a timed fish, or an unspoiled, ephemeral or legendary item, in the lists and it shows here.",
        ["runs"] = "Sound when a run ends or gets stuck|Sound when someone sends you a tell|Discord webhook for finished runs|Paste your own webhook. It is kept on this computer and left out of settings codes.",
        ["alarms"] = "Alarm|Timer|Reminder",
    };

    public static bool Matches(string card, string title, string find)
        => title.Contains(find, StringComparison.OrdinalIgnoreCase)
            || (Words.TryGetValue(card, out var words) && words.Split('|').Any(w => w.Contains(find, StringComparison.OrdinalIgnoreCase)));
}
