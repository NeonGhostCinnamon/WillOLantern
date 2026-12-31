namespace MapSidebar;

/// <summary>Every release, newest first, as on GitHub, sorted into categories. A leading * marks a line about automation.</summary>
internal static class Changelog
{
    public static readonly (string Version, string Date, (string Category, string[] Lines)[] Groups)[] Releases =
    {
        ("1.0.7", "31 Dec 2026", new[]
        {
            ("Walking and travel", new[]
            {
                "Once you arrive somewhere, moving away no longer walks you back.",
                "Walks to a summoning bell or a society have Pause and Stop.",
            }),
            ("Toolbox and shopping", new[]
            {
                "Pause now holds while you are buying or picking up hunt bills.",
                "*Stop stays on the window after you arrive to buy something.",
                "Starting something else, such as Move to or farming, cancels buying and bill pick-up.",
            }),
            ("Reports and privacy", new[]
            {
                "The ? window asks politely to turn on logging while it is off.",
                "Every world and data centre name is taken out of anything sent, not only your own.",
            }),
        }),
        ("1.0.6", "31 Dec 2026", new[]
        {
            ("Timers and alerts", new[]
            {
                "Click a timer under the sky card to go to what it counts down to (you can switch this off in settings).",
                "The Firmament Fête timer stops after the run's last session, and no longer alerts twice for the same Fête.",
            }),
            ("Reports and privacy", new[]
            {
                "You can choose to send Lantern's warnings and errors to the developer (under Share your settings). It is off unless you switch it on, and character, player and world names are taken out first.",
                "NPC logging is a separate switch, off unless you turn it on. It sends notes about NPCs that were or weren't where Lantern expected, to help fix the NPC lists.",
                "When Lantern has logged a warning or error, you can describe what happened under Share your settings and send it with the log lines.",
                "Copy bug report takes those names out too.",
            }),
        }),
        ("1.0.5", "30 Dec 2026", new[]
        {
            ("Walking and travel", new[]
            {
                "Lantern waits while you move, jump or press a hotbar button, then carries on; how long it waits is in Settings, under Travel.",
                "Walking uses vnavmesh by default, which stops less often; pick MappingTheRealm under \"Walk with\" in Settings",
            }),
            ("Combat and hunting", new[]
            {
                "Hunting for an item now hunts every monster in the zone that drops it, including hunts Will-o-Worker passes over.",
                "Farming moves on from an empty camp after up to 2 seconds instead of 5.",
                "A better respawn guess for monsters not timed yet, based on their level.",
                "Monster spots for hunting log monsters that had none, mostly in Central Shroud, East Shroud and Outer La Noscea (from Hunty).",
                "Unticking a monster while it is being farmed takes it out of the farm",
                "A monster found by searching for one of its drops is hunted for that item instead of by kills",
                "Farming heads for the spot where one is most likely to be up, going by respawn timers",
                "Respawn rings show for monsters not timed yet, with the countdown under each",
                "Handing hunt bills to Henchman no longer lets it discard the ones you picked up today",
                "Ticked hunt bills reach Henchman again after it has updated or been switched off and on",
            }),
            ("Gathering and fishing", new[]
            {
                "Custom deliveries have their own settings section, and vsatisfy shows in the ready check",
                "Gathering for a treasure map uses the reveal skill, and works each node’s shards when there is no map, so new nodes keep coming",
            }),
            ("Toolbox and shopping", new[]
            {
                "Right-click the Toolbox bar for its settings",
                "A setting to hide finished Toolbox rows until they are available again (under \"Toolbox\")",
                "Treasure maps in the Toolbox: pick one and go gathering for it; the row flashes when one can be gathered (can be turned off)",
            }),
            ("NPCs, quests and players", new[]
            {
                "People the game's map files place but the quest data leaves out (chocobo keepers, delivery moogles and the like) are now listed.",
                "NPCs who take you somewhere (chocobo keepers, ferry hands and the like) have their own \"Travel\" row under NPCs.",
                "FATEs, card players and shops you haven't unlocked sit under \"Not unlocked\" in their lists, each saying what unlocks it.",
                "NPCs the game's map files never place are no longer listed, unless your quest, a running event or their actually being there says otherwise.",
                "NPCs who are only there for quests are now listed by your own quest history: while a quest of theirs is open to you or on its current step, across the whole zone.",
                "NPCs who arrive or leave as an area's story goes on are listed by how far you are in it.",
                "Seasonal event NPCs and shops are only listed while their event is running.",
                "NPCs who only appear for quests are left off a whole zone at once, unless your quest, a marker or your own visit shows they're there",
                "NPCs with a quest marker are confirmed across the whole zone",
                "Once you've seen a named NPC, they're marked where they are; spare copies of them are dropped",
                "A question mark beside NPCs who might not be there, until you've seen them",
                "A character who turns up in several places is shown only where your current quest or one you can pick up puts them",
                "NPCs the game isn't showing are dropped from the lists and map once you've stood within 15 yalms of their spot",
            }),
            ("Timers and alerts", new[]
            {
                "Timers can warn you when little time is left: right-click one and pick how long before, a background animation (flash, border, glow, stripes, sparkle, embers and more) and a text effect (pulse, rainbow, wave, bounce and more), with your own speed and colour, on the Timers list and the sky card",
                "Timers are easier to read: one card each, soonest first",
            }),
            ("Pixel self", new[]
            {
                "In a FATE your pixel self plants a war banner that fills as the FATE goes",
                "Your pixel self crafts at an anvil, bursts with a new level and staggers under boxes when your bags are full",
                "Your pixel self plays cards at a desk during Triple Triad, cheering a win and flipping the table on a loss",
                "*While another plugin has a job, your pixel self carries a parcel with that plugin’s icon",
                "Your pixel self mines, chops and fishes with more going on, and cheers \"Success!\" over a landed fish",
                "Your pixel self’s fights have the monster in front, blows both ways, and \"Victory!\" or \"Defeat\"",
            }),
            ("Other plugins", new[]
            {
                "*A job handed to another plugin is picked up again after Lantern reloads, so Stop still reaches it",
            }),
            ("Windows and settings", new[]
            {
                "Right-click menus that change how something looks now open with a live preview, and have Reset to default and Close buttons.",
                "Respawn timers have their own settings section for size, colours and border",
                "Lists to show are icon tiles now; right-click one to give it your own icon",
                "Colours are picked the same way everywhere, with a few one-click ones; the respawn ring look is in the right-click menus too",
                "The right-click appearance menus are split into titled boxes that show which part you are changing",
                "Appearance lists every text and border with all its settings and an on/off switch",
                "Right-click anything with a tooltip to hide that tooltip, and again to show it. Settings lists them so you can turn them back on.",
                "Settings are easier to get around: each page lists its sections down the side and shows one at a time",
                "Players stays out of the search results",
                "Search suggestions stay showing when a name is typed in full",
                "Everything in the Lantern window has a tooltip",
                "The Lantern window shows one card per ticked target, and cards are a shade apart from the darker background",
                "The Lantern window on the map is laid out in cards, can be made small while a job runs, and each ticked item can be unticked on its own",
                "While a job is running, another can be added to a list to start after it",
                "Past runs can be filtered, searched and deleted",
                "Settings are regrouped into seven tabs, with switches for the new things",
                "All sounds are off until you turn them on in their own settings; ones that were on have been switched off",
                "An open list is boxed in, so it is clear what belongs to it",
                "The list and Lantern can be unlocked from the map and kept open when it is closed (right-click the swap sides button)",
                "Right-click the settings cog to reset the settings window’s position or the button’s place",
                "The Lantern window can untick one group, or everything",
            }),
        }),
        ("1.0.4", "27 Dec 2026", new[]
        {
            ("Walking and travel", new[]
            {
                "With automation off: teleport, walk to gathering and fishing spots, and its settings stay out of sight",
                "Walking uses MappingTheRealm when it is loaded, and vnavmesh otherwise",
            }),
            ("Combat and hunting", new[]
            {
                "Hunt bills: pick them up from their boards and move to each mark, without any fighting",
            }),
            ("Gathering and fishing", new[]
            {
                "Search finds every mined, picked and fished item in every zone, with a button to teleport there",
                "Gathering lists: hidden items like Titanium Ore are listed, with icons for hidden, aetherial reduction, collectable and \"appears sometimes\"",
                "Timed items have a timer round the tick box, and hovering an item says when it's up and where else to get it",
                "*Gather flies straight to the nodes (positions from GatherBuddy Reborn), and takes bonus nodes first where there are four or more",
                "*Lantern's own gathering uses skills: reveals hidden items, raises the chance, adds yield and attempts, and works collectables",
                "*Pick a backup item to gather while a hidden or \"sometimes\" one isn't there",
                "*Auto cordials between a minimum and maximum GP (off until you turn it on)",
                "A Gathering tab in Settings, with a link to it on the Lantern window while gathering",
            }),
            ("Other plugins", new[]
            {
                "*Fishing goes to WahTools when it is installed and you haven't picked otherwise; it buys the bait too",
                "*Gathering hand-off gives GatherBuddy Reborn and Gather & Chill your whole ticked list with amounts",
            }),
            ("Windows and settings", new[]
            {
                "What you had ticked comes back after a reload or a crash",
            }),
        }),
        ("1.0.3", "26 Dec 2026", new[]
        {
            ("Combat and hunting", new[]
            {
                "Monsters you find in dungeons and other instances can be saved to a file and sent in, to be added for everyone",
            }),
            ("Toolbox and shopping", new[]
            {
                "Tools is now the Toolbox: it opens and closes, and starts closed. Teleport stays on the button above the search box",
                "Fashion report: a window with this week's Easy 100 and Easy 80, the dyes, hints, where to get each item and timers. Lists come from fashionreportxiv.com",
                "With automation on, it can buy what gil vendors sell and put the gear on",
            }),
            ("NPCs, quests and players", new[]
            {
                "Allied society quests can leave out the societies you've finished",
            }),
            ("Timers and alerts", new[]
            {
                "A chat reminder while the report isn't done, on by default. Right-click Fashion report to change it",
            }),
            ("Windows and settings", new[]
            {
                "Hide any button above the search box except Settings",
                "Hovering a row's number says what it counts",
                "\"People and quests\" is now Social, \"Fighting\" is now Adventuring, and quests moved under it",
                "Settings for what's allowed to flash",
            }),
        }),
        ("1.0.2", "26 Dec 2026", new[]
        {
            ("Windows and settings", new[]
            {
                "\"Update available\" now updates Will-o-Lantern in one click when you have Will-o-Patchwisp 2.6.22 or newer",
                "New releases are noticed within minutes: it checks every 5 minutes instead of every 4 hours",
            }),
        }),
        ("1.0.1", "26 Dec 2026", new[]
        {
            ("Combat and hunting", new[]
            {
                "Everything Lantern is running stops when your queue pops or you enter a dungeon, trial or raid",
            }),
            ("Pixel self", new[]
            {
                "Your pixel self fights a random monster whenever you're in combat",
                "Fixed your pixel self getting stuck when dragged on the card",
                "Move arrows and sliders for your pixel self off the card too, and a dot marks its middle",
            }),
            ("Windows and settings", new[]
            {
                "Auto close in dungeons, trials and raids: the list shrinks to its bar and you can still open it. On by default.",
                "The small Lantern window hides while the list is minimized",
            }),
            ("Reports and privacy", new[]
            {
                "New \"Hide blacklisted players\" setting for the Players tab, on by default",
                "Special thanks to the player who reported that blacklisted people were showing",
            }),
        }),
        ("1.0.0", "26 Dec 2026", new[]
        {
            ("Walking and travel", new[]
            {
                "Crystals and currents, quick teleport with favourites, and a bar of your own buttons",
            }),
            ("Combat and hunting", new[]
            {
                "Hunt bills, sightseeing and allied society quests",
                "FATEs: filter and chain them, and see what brings special FATEs and S ranks out",
            }),
            ("NPCs, quests and players", new[]
            {
                "New tabs for quests, repairs, players nearby, friends and Free Company",
            }),
            ("Timers and alerts", new[]
            {
                "Sky card: Eorzea time, weather, zone and position, with timers, alarms and layouts you can change",
                "Timers: daily and weekly things, with reminders",
                "Separate alerts for A ranks, S ranks and FATEs",
            }),
            ("Pixel self", new[]
            {
                "Your pixel self: a little character that dresses for your class and follows what you do",
            }),
            ("Windows and settings", new[]
            {
                "Automation is now off by default: turn it on in Settings, under General, if you accept the risk. Walking to people and monsters works without it.",
                "New Lantern window on the map, and a welcome window with what's new",
                "Fonts, appearance choices, redone right-click menus and a search box in Settings",
            }),
        }),
        ("0.1.2", "25 Dec 2026", new[]
        {
            ("Windows and settings", new[]
            {
                "Show the plugin icon in the installer",
            }),
        }),
        ("0.1.1", "24 Dec 2026", new[]
        {
            ("Windows and settings", new[]
            {
                "Move the code into a src folder",
            }),
        }),
        ("0.1.0", "24 Dec 2026", new[]
        {
            ("Windows and settings", new[]
            {
                "First release of Will-o-Lantern",
            }),
        }),
    };
}
