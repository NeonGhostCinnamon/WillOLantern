using System.Collections.Generic;
using Dalamud.Bindings.ImGui;

namespace MapSidebar;

/// <summary>What each setting does, shown when the mouse rests on it. Keyed by the setting's label.</summary>
public static class SettingsTips
{
    private static readonly Dictionary<string, string> Tips = new()
    {
        ["Also list NPCs found only in map files"] = "Adds people like chocobo keepers and delivery moogles that the game's quest data leaves out.",
        ["Group what you haven't unlocked"] = "FATEs, card players and shops you can't use yet go under Not unlocked, with what unlocks them.",
        ["Group NPCs who take you places"] = "Chocobo keepers, ferry hands and the like get a Travel row of their own under NPCs.",
        ["Wait while you move or use something"] = "Lantern's farming, gathering, fishing and travel step aside while you move or press a hotbar button, then carry on.",
        ["Carry on after you stop for"] = "How long you have to be still before Lantern takes over again.",
        ["NPCs"] = "People, vendors and card players in this zone.",
        ["Monsters"] = "The monsters found in this zone.",
        ["Hunt Marks"] = "The B, A and S rank marks of this zone.",
        ["FATEs"] = "Where this zone's FATEs happen, boss FATEs included.",
        ["Crystals & Currents"] = "Aetherytes, aethernet shards and aether currents, including the ones quests give.",
        ["Gathering"] = "Mining, botany and fishing spots.",
        ["Sightseeing"] = "The sightseeing log vistas in this zone and what each needs.",
        ["Favourites"] = "The entries you marked as favourites, in any zone.",
        ["Saved sets"] = "Groups of ticked entries you saved, to tick again at once.",
        ["Shopping list"] = "Items you're after and where to get them.",
        ["Hunt bills"] = "Your hunt bills, and whether any are left today.",
        ["Hunting log"] = "The rank of your hunting log you're working on.",
        ["Other zones"] = "Search monsters, NPCs and items anywhere and teleport to them.",
        ["Sightseeing: only ones you can do now"] = "Hides vistas you've seen, or whose time or weather is wrong.",

        ["Shade spawn areas"] = "Fills in the area a ticked monster can appear in.",
        ["Show ticked entries on the minimap"] = "Puts your ticked entries on the minimap too.",
        ["Respawn timers (map, list and panel)"] = "Counts down until a monster you saw die comes back.",
        ["Draw the route you're travelling"] = "Draws the path on the map while you're being moved.",
        ["Mark crystals and currents you haven't got yet"] = "Ticks the zone's missing crystals and currents by itself.",
        ["Show FATE monsters"] = "Also lists monsters that only come with quests, FATEs or hunts.",
        ["A different colour for each ticked entry"] = "Colours entries by the order you ticked them, so they're easy to tell apart.",

        ["Show Lantern on the map"] = "The small window in a corner of the map. Off puts its buttons in the list.",
        ["Corner of the map"] = "Which corner Lantern sits in.",
        ["Menu width"] = "How wide Lantern is.",
        ["Menu text size"] = "The size of Lantern's text on the map.",
        ["Show the farm goal and session"] = "Adds your goal and this session's kills and items to Lantern.",
        ["Season and holiday decorations on it"] = "The falling or rising decorations, on Lantern only.",

        ["List position"] = "Where the main list sits next to the map.",
        ["Show the sky card at the top of the list"] = "Eorzea time, weather and where you are. Right-click the card for its options.",
        ["Font"] = "For the list, Lantern on the map, the card and names on the map. Settings and menus keep the usual font, and titles their own.",
        ["Season"] = "Automatic follows the date. Or keep one season or holiday.",
        ["Holiday and season decorations"] = "Little things drifting behind the windows.",
        ["Rotate the items"] = "Decorations turn as they move.",
        ["Fewest items at a time"] = "The number of decorations varies between these two.",
        ["Most items at a time"] = "The number of decorations varies between these two.",
        ["Item opacity"] = "Lower is fainter.",
        ["Item speed"] = "How fast the decorations move.",
        ["Smallest item"] = "Each decoration's size is picked between smallest and largest.",
        ["Largest item"] = "Each decoration's size is picked between smallest and largest.",

        ["Combat plugin"] = "The plugin that presses your skills while farming.",
        ["Fight as"] = "The class to switch to before farming. It needs a saved gearset.",
        ["Command to turn it on"] = "Sent when a fight starts.",
        ["Command to turn it off"] = "Sent when farming stops.",
        ["Rest below this health"] = "Farm stops pulling until you've healed. Off at 0.",
        ["Chase distance"] = "How far away Farm will go after a monster it sees.",
        ["Look around empty camps"] = "How long Farm waits and looks at a camp with nothing in it before moving on.",
        ["Kills per favourite"] = "How many of each monster Farm all favourites kills.",
        ["Untimed monster dot returns after"] = "For a monster Lantern hasn't timed yet: how long its dot stays off after it dies.",
        ["Mount up for longer trips"] = "Gets on your mount before a long move.",
        ["Ride trips longer than"] = "Anything shorter is walked.",
        ["Stop Farm and Gather when your bags are full"] = "Stops the run instead of losing drops.",
        ["Stop when gear falls below"] = "Stops the run when your most worn piece drops under this. Off at 0.",

        ["Bonus experience FATEs first"] = "Goes to a bonus FATE before a closer ordinary one.",
        ["Go back to where you started while waiting"] = "With no FATE up, returns to where the run began.",
        ["Stop at level"] = "Ends FATE runs at this level. Off at 0.",
        ["Stop after FATEs"] = "Ends the run after this many FATEs. Off at 0.",
        ["Stop after"] = "Ends the run after this long. Off at 0.",
        ["Stop at gemstones held"] = "Ends the run once you hold this many bicolor gemstones. Off at 0.",

        ["Starting amount"] = "The amount filled in when you pick an item to gather.",
        ["Give up after"] = "Stops after this many nodes in a row without the item you want.",

        ["Show plugin on/off messages in chat"] = "Says in chat when Lantern turns a plugin on or off.",
        ["Turn plugins on and off as their task needs them"] = "Turns a hand-off plugin on for its job and off afterwards.",
        ["Don't turn off plugins that were already on before the task"] = "A plugin you had on stays on when the job ends.",
        ["Finished after doing nothing for"] = "A handed-off job counts as done after being idle this long.",
        ["Custom command"] = "The chat command to send for this job.",

        ["Text alert (chat line and pop-up)##a"] = "Tells you when an A rank shows up near you.",
        ["Sound alert##a"] = "Plays a sound when an A rank shows up near you.",
        ["Text alert (chat line and pop-up)##s"] = "Tells you when an S rank shows up near you.",
        ["Sound alert##s"] = "Plays a sound when an S rank shows up near you.",
        ["Text alert (chat line and pop-up)##fate"] = "Tells you when a FATE appears in your zone.",
        ["Sound alert##fate"] = "Plays a sound when a FATE appears in your zone.",
        ["Alert before a ticked timed fish or node comes up"] = "A warning ahead of the window, for the ones you ticked.",
        ["Play a sound too"] = "Sound with the timed fish and node warning.",
        ["Warn this long before"] = "How early the warning comes.",
        ["Sound when a run ends or gets stuck"] = "So you can look away while it runs.",
        ["Sound when someone sends you a tell"] = "So a message doesn't go unnoticed during a run.",
        ["Discord webhook for finished runs"] = "Posts a short summary to your own Discord channel. Paste the channel's webhook address.",

        ["Check for updates when the plugin loads"] = "Looks for a newer version on GitHub, when loading and every few minutes after.",
        ["Also say so in chat when there is one"] = "Adds a chat line when an update is found.",
    };

    public static void Show(string label, bool hovered)
    {
        if (!hovered)
            return;

        var key = label.Split("##")[0];
        if (!Tips.TryGetValue(label, out var tip) && !Tips.TryGetValue(key, out tip))
        {
            // The FATE kind switches share one explanation.
            if (!key.EndsWith(" FATEs"))
                return;
            tip = "Off skips this kind of FATE when chaining.";
        }

        if (!Hint.Begin($"setting:{key}", $"Setting: {key}"))
            return;
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 20f);
        ImGui.TextUnformatted(tip);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }
}
