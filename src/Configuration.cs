using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Configuration;

namespace MapSidebar;

/// <summary>Which look the windows use: the Will o' Cinnamon dark or light colours, or Dalamud's own style.</summary>
public enum ThemeMode
{
    Dark,
    Light,
    Dalamud,
    Custom,
}

/// <summary>How one line of the map panel's text looks; anything left unset follows the panel.</summary>
public sealed class PanelTextStyle
{
    public System.Numerics.Vector4? Color { get; set; }
    public int Size { get; set; } = 100;
    public System.Numerics.Vector4? Edge { get; set; }
    public float EdgeWidth { get; set; }

    public int Font { get; set; }
    public float? Weight { get; set; }
    public bool Off { get; set; }

    /// <summary>Border forced on or off for this text; null follows the panel's.</summary>
    public bool? EdgeOn { get; set; }
}

/// <summary>A timed fish or gathering item that was ticked, kept so it can be warned about.</summary>
public sealed class WatchedItem
{
    public uint Item { get; set; }
    public uint Territory { get; set; }

    /// <summary>The list entry it was ticked in.</summary>
    public string Key { get; set; } = "";

    /// <summary>The node areas it is gathered at; empty for a fish.</summary>
    public System.Collections.Generic.List<uint> Nodes { get; set; } = new();
}

/// <summary>One line of the shopping list.</summary>
public sealed class ShoppingItem
{
    public uint Item { get; set; }
    public int Amount { get; set; } = 1;
}

/// <summary>A theme of the player's own.</summary>
public sealed class CustomTheme
{
    public string Name { get; set; } = "My theme";
    public System.Numerics.Vector4 Background { get; set; }
    public System.Numerics.Vector4 Sidebar { get; set; }
    public System.Numerics.Vector4 Text { get; set; }
    public System.Numerics.Vector4 Accent { get; set; }
}

/// <summary>Which combat plugin Farm turns on.</summary>
public enum CombatPlugin
{
    RotationSolver,
    BossMod,
    WrathCombo,
    Custom,
    None,
}

/// <summary>Where the sidebar sits.</summary>
public enum SidebarDock
{
    Left,
    Right,
    Undocked,
}

/// <summary>The corner of the map the small panel sits in.</summary>
public enum MapCorner
{
    UpperLeft,
    UpperRight,
    LowerRight,
    LowerLeft,
}

/// <summary>The settings on the Appearance page that an item had nowhere else to keep.</summary>
public sealed class ItemLook
{
    public bool Off { get; set; }
    public int Size { get; set; } = 100;
    public System.Numerics.Vector4? Colour { get; set; }
    public System.Numerics.Vector4? Stroke { get; set; }
    public float? StrokeWidth { get; set; }
    public int Font { get; set; }
    public float? Weight { get; set; }
    public float? Rounding { get; set; }
    public float? Thickness { get; set; }
}

/// <summary>The line around a mark's dot and name.</summary>
public sealed class MarkBorder
{
    public System.Numerics.Vector4 Color { get; set; } = new(0f, 0f, 0f, 1f);
    public float Width { get; set; } = 1f;
}

public sealed class QuickButton
{
    public string Name { get; set; } = string.Empty;
    public string Command { get; set; } = string.Empty;
    public int Icon { get; set; }
    public string Id { get; set; } = System.Guid.NewGuid().ToString("N");
}

/// <summary>Saved settings.</summary>
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public ThemeMode Theme { get; set; } = ThemeMode.Dark;

    public System.Collections.Generic.List<CustomTheme> CustomThemes { get; set; } = new();

    /// <summary>Which of them is on, when the theme is Custom.</summary>
    public string CustomThemeName { get; set; } = "";

    /// <summary>The season's background items; the holidays' are switched by HolidayDecorations.</summary>
    public bool SeasonDecorations { get; set; } = true;
    /// <summary>Holidays' items, your own holidays included. Null until first set: it starts as the seasons are.</summary>
    public bool? HolidayDecorations { get; set; }

    public int SeasonSpeed { get; set; } = 15;
    public bool SeasonRotate { get; set; } = true;
    public int SeasonOpacity { get; set; } = 18;

    public System.Collections.Generic.List<CustomHoliday> Holidays { get; set; } = new();

    /// <summary>The id of one of them being kept all year, or empty.</summary>
    public string KeptHoliday { get; set; } = "";
    public int SeasonMinAmount { get; set; } = 6;
    public int SeasonMaxAmount { get; set; } = 14;

    /// <summary>Seasons and holidays taken out of the decorations.</summary>
    public System.Collections.Generic.HashSet<SeasonChoice> SeasonsOff { get; set; } = new();
    public int SeasonMinSize { get; set; } = 10;
    public int SeasonMaxSize { get; set; } = 20;

    /// <summary>Automatic follows the date; anything else is kept all year.</summary>
    public SeasonChoice Season { get; set; } = SeasonChoice.Automatic;

    /// <summary>Also list quest, FATE and hunt-mark monsters.</summary>
    public bool ShowAllMonsters { get; set; }

    /// <summary>Shade the area around groups of spawn points.</summary>
    public bool ShowZones { get; set; } = true;

    /// <summary>List only the FATEs that are running.</summary>
    public bool ActiveFatesOnly { get; set; }

    public SidebarDock Dock { get; set; } = SidebarDock.Left;

    /// <summary>Set by "Reset default position"; the undocked list moves back the next time it is drawn.</summary>
    public bool ResetListPosition { get; set; }

    /// <summary>Set by the same button; opens the list if it is minimized.</summary>
    public bool ExpandList { get; set; }

    /// <summary>The right-click tip is hidden once an entry's menu has been opened.</summary>
    public bool HasRightClicked { get; set; }

    /// <summary>Favourite entries, by group key.</summary>
    public HashSet<string> Favourites { get; set; } = new();

    /// <summary>The zones each favourite has been seen in, so it can be listed from anywhere.</summary>
    public Dictionary<string, HashSet<uint>> FavouriteZones { get; set; } = new();

    /// <summary>The order of the lists in the sidebar; empty means the default.</summary>
    public List<string> ListOrder { get; set; } = new();

    /// <summary>Lists left out of the sidebar.</summary>
    public HashSet<string> HiddenLists { get; set; } = new();

    /// <summary>The last version whose welcome or changes card was closed.</summary>
    public string SeenVersion { get; set; } = string.Empty;

    /// <summary>What does a quest for you: "questionable", "custom", or empty to only walk there.</summary>
    public string QuestPlugin { get; set; } = "questionable";

    public string QuestCommand { get; set; } = string.Empty;

    /// <summary>Lists with nothing in them keep their row.</summary>
    public bool ShowEmptyLists { get; set; }
    /// <summary>NPCs who aren't there stay listed.</summary>
    public bool ShowFinishedNpcs { get; set; }
    /// <summary>Lists people the zone's map files place but the game's quest sheet leaves out.</summary>
    public bool ListUnlistedNpcs { get; set; } = true;
    /// <summary>FATEs, card players and shops you haven't unlocked go in a "Not unlocked" group.</summary>
    public bool GroupLocked { get; set; } = true;
    /// <summary>NPCs who take you somewhere go in a "Travel" group.</summary>
    public bool GroupTravel { get; set; } = true;
    /// <summary>Lantern's runs wait while you move or use something yourself.</summary>
    public bool YieldToPlayer { get; set; } = true;
    public int YieldSeconds { get; set; } = 3;
    /// <summary>Tooltips turned off with a right-click: which one, and what it said.</summary>
    public Dictionary<string, string> HiddenTips { get; set; } = new();
    /// <summary>Spots the game had someone loaded but not there, with your quest state at the time.</summary>
    public Dictionary<string, string> AbsentUpClose { get; set; } = new();
    /// <summary>NPC spots where you've seen someone standing.</summary>
    public HashSet<string> SeenNpcs { get; set; } = new();
    /// <summary>Where each named NPC was last seen, by zone and name.</summary>
    public Dictionary<string, float[]> NpcSightings { get; set; } = new();

    /// <summary>Players farther than this many yalms aren't listed; 0 lists everyone around you.</summary>
    public int PlayerRadius { get; set; }
    public bool PlayersByName { get; set; }

    /// <summary>People on your in-game blacklist are left out of the Players tab.</summary>
    public bool HideBlacklisted { get; set; } = true;

    /// <summary>Fighting, gathering, fishing, repairs and hand-off. Off until you turn it on yourself.</summary>
    public bool AutomationOn { get; set; }

    /// <summary>Lists, markers and timers only.</summary>
    [Newtonsoft.Json.JsonIgnore]
    public bool NoAutomation { get => !AutomationOn; set => AutomationOn = !value; }

    /// <summary>What's said wherever automation can be turned on.</summary>
    public const string AutomationWarning = "Warning: automation is against Final Fantasy XIV's rules and using it can get your account banned. "
        + "It's at your own risk, and please don't get in touch about problems with the automated features.";

    /// <summary>The game timers listed under Tools, and those you're told about.</summary>
    public List<string> ListTimers { get; set; } = new();

    public HashSet<string> TimerBells { get; set; } = new();

    public Dictionary<string, TimerOption> TimerOptions { get; set; } = new();

    /// <summary>Your own wording for a timer, by which timer it is.</summary>
    public Dictionary<string, string> TimerLabels { get; set; } = new();

    /// <summary>Which summoning bell the retainer timer takes you to, and the one you saved.</summary>
    public int BellChoice { get; set; }

    /// <summary>When the next Firmament Fête was, as last read in the Firmament.</summary>
    public long FeteAt { get; set; }
    /// <summary>Which of the run's twelve Fêtes FeteAt is.</summary>
    public int FeteSession { get; set; } = 1;

    public uint BellZone { get; set; }
    public System.Numerics.Vector3 BellSpot { get; set; }

    /// <summary>Set once hunt bills are picked from here, so the Lantern window lists them.</summary>
    public bool BillsInLantern { get; set; }

    /// <summary>How wide the list beside the map is.</summary>
    public float ListWidth { get; set; } = 240f;

    /// <summary>Said no to being offered Will-o-Patchwisp.</summary>
    public bool SkipPatchwisp { get; set; }

    public bool ShowWhatsNew { get; set; } = true;

    /// <summary>Leaves the Aether Currents list out in zones where every one is already attuned.</summary>
    public bool HideFoundCrystals { get; set; }

    /// <summary>How the quest list is ordered: level, name, nearest, level from the top.</summary>
    public int QuestSort { get; set; }

    /// <summary>Aetherytes starred for quick teleport, as "id-part".</summary>
    public List<string> TeleportFavourites { get; set; } = new();

    /// <summary>The card's sky: 0 follows the time, 1 always day, 2 always night.</summary>
    public int CardSky { get; set; }

    /// <summary>A weather the card always shows; 0 follows the zone.</summary>
    public uint CardFixedWeather { get; set; }

    /// <summary>A see-through patch behind each line of the card's text.</summary>
    public bool CardShade { get; set; }

    public bool ShowOnMinimap { get; set; } = true;

    public bool UseMount { get; set; } = true;

    /// <summary>Walk with MappingTheRealm while vnavmesh is loaded too.</summary>
    public bool WalkWithRealm { get; set; }

    /// <summary>The map picked under Treasure maps in the Toolbox.</summary>
    public uint TreasureMap { get; set; }

    /// <summary>Trips longer than this many yalms are ridden; shorter ones are walked.</summary>
    public int MountDistance { get; set; } = 25;

    /// <summary>Per-entry mark sizes, by group key: X scales the dot, Y the name. 1 is normal.</summary>
    public Dictionary<string, System.Numerics.Vector2> EntrySizes { get; set; } = new();

    /// <summary>Per-entry borders, by group key. Missing means thin black.</summary>
    public Dictionary<string, MarkBorder> EntryBorders { get; set; } = new();

    /// <summary>Colours picked for individual lists; lists not in here use their default.</summary>
    public Dictionary<EntityCategory, Vector4> ListColors { get; set; } = new();

    /// <summary>Colours picked for single entries (by their group key); these win over the list's colour.</summary>
    public Dictionary<string, Vector4> EntryColors { get; set; } = new();

    /// <summary>Farm stops pulling below this percentage of health; 0 turns that off.</summary>
    public int LowHealth { get; set; } = 40;

    /// <summary>The class Farm changes to before fighting; 0 keeps the one you're on.</summary>
    public uint FarmJob { get; set; }

    /// <summary>Icons for entries, by group key, in place of the dot.</summary>
    public Dictionary<string, string> EntryIcons { get; set; } = new();

    /// <summary>An icon picked for a whole category.</summary>
    public Dictionary<EntityCategory, string> ListIcons { get; set; } = new();

    /// <summary>Icon size (X) and name size (Y) picked for a whole category.</summary>
    public Dictionary<EntityCategory, Vector2> ListSizes { get; set; } = new();

    /// <summary>Chat line and pop-up, and a sound, when an A rank hunt mark is near.</summary>
    public bool HuntAlertText { get; set; }

    public bool HuntAlertSound { get; set; }

    /// <summary>The same for S ranks. Not set yet, they follow what was chosen for both before.</summary>
    public bool? HuntSText { get; set; }

    public bool? HuntSSound { get; set; }

    /// <summary>When a FATE appears in the zone you're in.</summary>
    public bool FateAlertText { get; set; }

    public bool FateAlertSound { get; set; }

    /// <summary>Kills per monster when farming all favourites.</summary>
    public int FavouriteKills { get; set; } = 10;

    /// <summary>The sidebar is folded down to its header.</summary>
    public bool ListMinimized { get; set; }

    /// <summary>In dungeons, trials and raids the list starts as its narrow bar; you can still expand it.</summary>
    public bool MinimizeInDuties { get; set; } = true;

    /// <summary>Name colours, by group key; missing means the same as the icon.</summary>
    public Dictionary<string, Vector4> EntryNameColors { get; set; } = new();

    /// <summary>Name outlines, by group key; missing means the same as the icon's.</summary>
    public Dictionary<string, MarkBorder> EntryNameBorders { get; set; } = new();

    /// <summary>The panel on the map also shows the farm goal and session.</summary>
    public bool StatusExpanded { get; set; }

    /// <summary>The job window is folded down to the job, its bar, pause and stop.</summary>
    public bool PanelSmall { get; set; }
    /// <summary>What the Lantern window lists when nothing is running.</summary>
    public bool PanelShowTimers { get; set; } = true;
    public bool PanelShowBills { get; set; } = true;
    public bool PanelShowTicked { get; set; } = true;
    public bool PanelShowButtons { get; set; } = true;
    public bool PanelShowSummary { get; set; } = true;

    public MapCorner StatusCorner { get; set; } = MapCorner.UpperRight;

    /// <summary>The map panel's own colours; null follows the theme.</summary>
    /// <summary>The map panel's width, and its text's size in percent.</summary>
    public int StatusWidth { get; set; } = 200;

    // Pixels the panel is nudged from its corner: right and down.
    public int StatusOffsetX { get; set; }
    public int StatusOffsetY { get; set; }
    public int StatusTextSize { get; set; } = 100;
    public System.Collections.Generic.Dictionary<string, PanelTextStyle> PanelStyles { get; set; } = new();

    public Vector4? StatusBack { get; set; }
    public Vector4? StatusText { get; set; }
    public Vector4? StatusAccent { get; set; }

    // The map panel's borders: round the panel, its text and its timers. A width of 0 is none.
    public Vector4? PanelEdge { get; set; }
    public float PanelEdgeWidth { get; set; }
    public Vector4? TextEdge { get; set; }
    public float TextEdgeWidth { get; set; }
    public Vector4? TimerEdge { get; set; }
    public float TimerEdgeWidth { get; set; }

    /// <summary>Named groups of ticked entries, by group key.</summary>
    public Dictionary<string, List<string>> SavedSets { get; set; } = new();

    /// <summary>Your own buttons on the quickbar, and whether the + to add one shows.</summary>
    public List<QuickButton> QuickButtons { get; set; } = new();
    public bool QuickAdd { get; set; } = true;
    // Buttons of the bar you've put away; Settings is never one of them.
    public HashSet<string> HiddenQuick { get; set; } = new();
    // The order you dragged them into, by name for the built-in ones and by id for yours.
    public List<string> QuickOrder { get; set; } = new();

    /// <summary>Your own tabs under Extra, and the order of everything there.</summary>
    public List<ExtraTab> ExtraTabs { get; set; } = new();
    public List<string> ExtraOrder { get; set; } = new();

    /// <summary>The allied societies ticked to have their dailies done.</summary>
    public HashSet<uint> Societies { get; set; } = new();
    public bool HideDoneSocieties { get; set; }

    public bool SightsNowOnly { get; set; }


    /// <summary>The card under the title with the Eorzea time, weather and where you are. Unset colours follow day and night.</summary>
    /// <summary>The font for everything Lantern draws; 0 is Dalamud's usual one.</summary>
    public int Font { get; set; }
    /// <summary>The little menu's own font; 0 follows the one above.</summary>
    public int StatusFont { get; set; }
    /// <summary>Hunt mark ranks left out of the list: "B", "A" or "S".</summary>
    public System.Collections.Generic.HashSet<string> HiddenRanks { get; set; } = new();
    /// <summary>Lists whose title bar was given a look of its own.</summary>
    public System.Collections.Generic.Dictionary<EntityCategory, HeadingStyle> ListHeadings { get; set; } = new();
    /// <summary>The colour of headings and other pink text; null follows the theme.</summary>
    public System.Numerics.Vector4? HeadingText { get; set; }
    /// <summary>Lists given a font of their own.</summary>
    public System.Collections.Generic.Dictionary<EntityCategory, int> ListFonts { get; set; } = new();

    public bool SkyCard { get; set; } = true;
    public List<Alarm> Alarms { get; set; } = new();
    public bool CardSunMoon { get; set; } = true;
    /// <summary>A little pixel version of your character on the sky card.</summary>
    public bool CardMe { get; set; } = true;
    public float CardMeZoom { get; set; } = 4f;
    public bool CardMeWalk { get; set; } = true;
    public bool CardMeBehind { get; set; } = true;
    public bool CardMeFree { get; set; }
    // Off the card and locked to the map: where on it, as a share of the map.
    public bool CardMeOnMap { get; set; }
    public System.Numerics.Vector2 CardMeMapSpot { get; set; } = new(0.45f, 0.4f);
    /// <summary>Kept within the card, cut off at its edges and corners.</summary>
    public bool CardMeInside { get; set; } = true;
    /// <summary>Clothes take the colours of what you're wearing; off, each class's outfit keeps its own.</summary>
    public bool CardMeGearColours { get; set; }
    public bool CardMeStays { get; set; }
    public System.Numerics.Vector2 CardMeSpot { get; set; } = new(0.7f, 0.7f);
    public bool CardAnimation { get; set; } = true;
    public bool CardTime { get; set; } = true;
    public bool CardWeather { get; set; } = true;
    public bool CardZone { get; set; } = true;
    public bool CardCoords { get; set; } = true;
    public bool CardBorder { get; set; } = true;
    public float CardEdgeWidth { get; set; } = 1.4f;
    public float CardRounding { get; set; } = 10f;
    public int CardFont { get; set; }
    public int CardTextPercent { get; set; } = 125;
    public float CardTextWeight { get; set; }
    /// <summary>For the card you build yourself: background, sun style, and height in lines of text.</summary>
    public int CardArt { get; set; }
    public int CardSunStyle { get; set; } = 1;
    public float CardHeight { get; set; } = 4f;
    /// <summary>The card's main clock: 0 Eorzea, 1 yours, 2 the server's.</summary>
    public int CardClock { get; set; }
    public int CardClocks { get; set; }
    /// <summary>The most lines the zone name may take on the card.</summary>
    public int CardZoneLines { get; set; } = 2;
    public bool Card12Hour { get; set; }
    public bool CardSeconds { get; set; }
    public bool CardClockName { get; set; } = true;
    public int CardTimeSize { get; set; } = 100;
    public System.Numerics.Vector4? CardTimeColour { get; set; }
    // The time's own stroke; null follows the rest of the card's words. A width of 0 is none.
    public System.Numerics.Vector4? CardTimeEdge { get; set; }
    public float? CardTimeEdgeWidth { get; set; }
    // The coordinates, likewise; null follows the rest of the card's words.
    public int CardCoordsSize { get; set; } = 100;
    public System.Numerics.Vector4? CardCoordsColour { get; set; }
    public System.Numerics.Vector4? CardCoordsEdge { get; set; }
    public float? CardCoordsEdgeWidth { get; set; }
    public int CardZoneSize { get; set; } = 100;
    public System.Numerics.Vector4? CardZoneColour { get; set; }
    public System.Numerics.Vector4? CardZoneEdge { get; set; }
    public float? CardZoneEdgeWidth { get; set; }
    // The weather picture: 0 as the game draws it, else the shape it sits on.
    public int CardIconShape { get; set; }
    public int CardIconSize { get; set; } = 100;
    public int CardIconZoom { get; set; } = 100;
    public System.Numerics.Vector4? CardIconTint { get; set; }
    public System.Numerics.Vector4? CardIconPlate { get; set; }
    public bool CardIconBorder { get; set; }
    public System.Numerics.Vector4? CardIconBorderColour { get; set; }
    public float CardIconBorderWidth { get; set; } = 1.5f;
    /// <summary>Which extra timers are listed under the card, a bit for each.</summary>
    public int CardTimers { get; set; }

    /// <summary>For zones whose name you broke yourself: how many words go on the first line.</summary>
    public Dictionary<uint, int> ZoneBreaks { get; set; } = new();

    /// <summary>The listed timers: where they go, how soon one must be due to show, and their own look.</summary>
    public int StripPlace { get; set; }
    public bool StripPinned { get; set; }
    public int StripWas { get; set; }
    public int StripWithin { get; set; }
    public bool StripSoonestFirst { get; set; }
    public bool StripClickGoes { get; set; } = true;
    public bool StripWeather { get; set; } = true;
    public int StripSize { get; set; } = 100;
    public System.Numerics.Vector4? StripNameColour { get; set; }
    public System.Numerics.Vector4? StripValueColour { get; set; }
    public System.Numerics.Vector4? StripBack { get; set; }
    /// <summary>Your own countdowns, also listed under the card.</summary>
    public System.Collections.Generic.List<Countdown> Countdowns { get; set; } = new();
    /// <summary>Card looks saved under a name, to switch back to.</summary>
    public System.Collections.Generic.Dictionary<string, string> CardLooks { get; set; } = new();
    public int CardTemplate { get; set; } = SkyTemplates.Ring;
    /// <summary>Parts of the card that were dragged: "template:part" to how far, as a share of the card.</summary>
    public System.Collections.Generic.Dictionary<string, System.Numerics.Vector2> CardMoves { get; set; } = new();
    public float CardTextEdgeWidth { get; set; } = 1f;

    public bool CardOutlined { get; set; }
    public System.Numerics.Vector4? CardTextEdge { get; set; }
    public System.Numerics.Vector4? CardDay { get; set; }
    public System.Numerics.Vector4? CardNight { get; set; }
    public System.Numerics.Vector4? CardDayText { get; set; }
    public System.Numerics.Vector4? CardNightText { get; set; }
    public System.Numerics.Vector4? CardEdge { get; set; }

    public bool StopWhenBagsFull { get; set; } = true;

    /// <summary>Draw where you are being taken on the map.</summary>
    public bool ShowRoute { get; set; } = true;

    public bool ShowStatusPanel { get; set; } = true;

    /// <summary>How far away, in yalms, Farm goes after a monster it sees.</summary>
    public int ChaseDistance { get; set; } = 60;

    /// <summary>The longest Farm looks around an empty camp, in seconds; 0 moves straight on.</summary>
    public int LookSeconds { get; set; } = 2;
    /// <summary>The old 5 s default has been brought down to the new one.</summary>
    public bool LookShortened { get; set; }

    /// <summary>How long a killed monster's spot stays off the map.</summary>
    public int RespawnSeconds { get; set; } = 120;

    /// <summary>Go on to the nearest other FATE when one ends.</summary>
    /// <summary>FATE kinds (by map icon) and names that chaining leaves alone.</summary>
    public HashSet<uint> SkipFateKinds { get; set; } = new();
    public HashSet<string> SkipFateNames { get; set; } = new();
    public bool PreferBonusFates { get; set; }
    public bool ReturnWhenWaiting { get; set; }
    /// <summary>Where FATE runs stop by themselves; 0 is never.</summary>
    public int StopAtLevel { get; set; }
    public int StopAfterFates { get; set; }
    public int StopAfterMinutes { get; set; }
    public int StopAtGems { get; set; }
    public bool TellSound { get; set; }
    public bool RunSound { get; set; }

    /// <summary>A chime with your alarms; they always say so in chat.</summary>
    public bool AlarmSound { get; set; }

    /// <summary>Set once the sounds that used to start on have been switched off.</summary>
    public bool SoundsQuieted { get; set; }

    /// <summary>Which of the pixel self's scenes play.</summary>
    public bool PixelFights { get; set; } = true;
    public bool PixelFate { get; set; } = true;
    public bool PixelCards { get; set; } = true;
    public bool PixelGathering { get; set; } = true;
    public bool PixelCrafting { get; set; } = true;
    public bool PixelLevelUp { get; set; } = true;
    public bool PixelBags { get; set; } = true;
    public bool PixelParcel { get; set; } = true;

    public bool BoxOpenLists { get; set; } = true;
    public bool RowIcons { get; set; }

    /// <summary>Icons you chose for the lists, by list; the usual one where there is none.</summary>
    public Dictionary<string, string> SectionIcons { get; set; } = new();
    public Dictionary<string, ItemLook> ItemLooks { get; set; } = new();

    /// <summary>An item's extra settings, to read; nothing is stored until it is changed.</summary>
    public ItemLook Look(string id) => ItemLooks.GetValueOrDefault(id) ?? new ItemLook();
    public bool MapShards { get; set; } = true;
    public bool KeepTodaysBills { get; set; } = true;
    public bool PickUpHandoff { get; set; } = true;
    public string DiscordWebhook { get; set; } = string.Empty;

    /// <summary>Send warnings and errors to the developer. Off until you say so.</summary>
    public bool SendReports { get; set; }

    /// <summary>Send notes on NPCs that were or weren't where expected.</summary>
    public bool SendNpcNotes { get; set; }

    /// <summary>A random ID made once for this install, so it counts once and its reports can be matched up.</summary>
    public string InstallId { get; set; } = string.Empty;

    public List<RunRecord> RunHistory { get; set; } = new();
    public int GearStopPercent { get; set; }
    public uint FoodItem { get; set; }

    public bool ChainFates { get; set; } = true;

    /// <summary>How each category's entries are ordered: "name", "level" or "time"; missing is the usual order.</summary>
    public Dictionary<EntityCategory, string> ListSort { get; set; } = new();


    /// <summary>The amount first offered when picking an item to gather.</summary>
    public int GatherAmount { get; set; } = 10;

    /// <summary>Nodes without the wanted item, in a row, before Gather gives up.</summary>
    public int GatherMisses { get; set; } = 8;

    /// <summary>Lantern's own gathering uses gathering skills.</summary>
    public bool GatherSkills { get; set; } = true;

    /// <summary>Collectability to raise a collectable to before taking it; 0 is the best.</summary>
    public int GatherCollectability { get; set; }

    /// <summary>Drink cordials while Lantern gathers.</summary>
    public bool GatherCordials { get; set; }

    /// <summary>A cordial is only drunk while your GP is between these two.</summary>
    public int GatherCordialMin { get; set; }

    public int GatherCordialMax { get; set; } = 2000;

    /// <summary>Cordials to leave alone, by item id.</summary>
    public HashSet<uint> GatherCordialSkip { get; set; } = new();

    /// <summary>Settings cards folded away.</summary>
    public HashSet<string> CollapsedCards { get; set; } = new();

    /// <summary>When each nearby hunt mark was last announced, so a reload doesn't announce it again.</summary>
    public Dictionary<ulong, DateTime> HuntTold { get; set; } = new();

    public bool TimedAlerts { get; set; }
    public bool TimedAlertSound { get; set; }
    public int AlertLeadMinutes { get; set; } = 3;
    public List<WatchedItem> Watched { get; set; } = new();

    /// <summary>What to gather instead, by the item that isn't always there.</summary>
    public Dictionary<uint, uint> GatherFallback { get; set; } = new();

    /// <summary>What is ticked in the lists, kept as it changes.</summary>
    public SavedSelection Selection { get; set; } = new();
    public Dictionary<uint, DateTime> TimedTold { get; set; } = new();

    public List<ShoppingItem> Shopping { get; set; } = new();

    public bool CheckForUpdates { get; set; } = true;

    // The Toolbox starts closed.
    public bool ToolboxOpen { get; set; }
    public bool FlashToolbox { get; set; } = true;
    /// <summary>Timers that are nearly due get the warning picked for them.</summary>
    public bool FlashTimers { get; set; } = true;
    public bool FlashFashion { get; set; } = true;

    /// <summary>The count and flash on Treasure maps while one can be gathered.</summary>
    public bool FlashTreasure { get; set; } = true;

    /// <summary>The count flashes on Custom deliveries while some are left.</summary>
    public bool FlashDeliveries { get; set; } = true;

    /// <summary>Leave out Toolbox rows with nothing left to do until there is again.</summary>
    public bool HideFinishedTools { get; set; }

    /// <summary>The job another plugin has from Lantern, so a reload can pick it up again, and which run of the game it was.</summary>
    public string HandedPlugin { get; set; } = string.Empty;
    public string HandedStop { get; set; } = string.Empty;
    public string HandedJob { get; set; } = string.Empty;
    public long HandedGame { get; set; }

    /// <summary>The list and the Lantern window are moved anywhere rather than standing by the map.</summary>
    public bool FreeFromMap { get; set; }

    /// <summary>Both stay up with the map closed.</summary>
    public bool KeepWithoutMap { get; set; }
    public bool FlashUpdate { get; set; } = true;

    // The week's Fashion Report.
    public bool FashionCheck { get; set; } = true;
    public bool FashionRemind { get; set; } = true;
    public int FashionRemindMinutes { get; set; } = 30;
    public string FashionWeek { get; set; } = string.Empty;
    public string FashionTitle { get; set; } = string.Empty;
    public string FashionSeen { get; set; } = string.Empty;
    public string FashionDoneWeek { get; set; } = string.Empty;
    public System.DateTime FashionDoneAt { get; set; } = System.DateTime.MinValue;
    public string FashionText { get; set; } = string.Empty;
    public List<FashionReport.Box> FashionBoxes { get; set; } = new();
    public List<FashionReport.HintList> FashionHints { get; set; } = new();
    public bool UpdateChatNotice { get; set; }

    /// <summary>Countdowns for dead monsters: map rings, and the times in the list and map panel.</summary>
    public bool ShowRespawnRing { get; set; } = true;

    /// <summary>How the respawn ring looks: size and text as percentages, no colour meaning the monster's own.</summary>
    public bool RingShow { get; set; } = true;
    public int RingSize { get; set; } = 100;
    public int RingThickness { get; set; } = 2;
    public Vector4? RingColor { get; set; }
    public bool RingCountdown { get; set; } = true;
    public int RingText { get; set; } = 100;
    public int RingTextBorder { get; set; } = 2;
    public Vector4? RingTextColor { get; set; }
    public Vector4? RingTextBorderColor { get; set; }

    /// <summary>Give each ticked entry its own colour, by the order it was ticked.</summary>
    public bool ColorByOrder { get; set; } = true;

    // An array, so loading replaces the defaults instead of adding to them.
    public Vector4[] OrderColors { get; set; } = DefaultOrderColors();

    public static Vector4[] DefaultOrderColors() => new Vector4[]
    {
        new(1f, 0.25f, 0.25f, 1f),   // red
        new(0.3f, 0.6f, 1f, 1f),     // blue
        new(0.35f, 0.9f, 0.4f, 1f),  // green
        new(1f, 0.9f, 0.2f, 1f),     // yellow
        new(0.75f, 0.45f, 1f, 1f),   // purple
        new(1f, 0.6f, 0.15f, 1f),    // orange
        new(0.2f, 0.95f, 0.95f, 1f), // cyan
        new(1f, 0.5f, 0.8f, 1f),     // pink
    };

    /// <summary>Who does each job, first choice first; empty means Lantern itself. An empty id is Lantern.</summary>
    public List<string> GatherOrder { get; set; } = new();

    public List<string> HuntOrder { get; set; } = new();

    public List<string> FishOrder { get; set; } = new();

    /// <summary>Turn a hand-off plugin on only for its job, and off again if it was off before.</summary>
    public bool AutoTogglePlugins { get; set; }

    /// <summary>Leave a plugin on afterwards if it was already on before the job.</summary>
    public bool RememberPluginState { get; set; } = true;

    /// <summary>Say in chat when a plugin is turned on or off.</summary>
    public bool ShowPluginMessages { get; set; }

    /// <summary>Minutes of doing nothing after which such a job counts as finished.</summary>
    public int AutoToggleIdleMinutes { get; set; } = 3;

    // What has been turned on and not yet off, and in which run of the game.
    public HashSet<string> TurnedOn { get; set; } = new();
    public int TurnedOnSession { get; set; }

    public string GatherCommand { get; set; } = string.Empty;

    public string HuntCommand { get; set; } = string.Empty;

    public string FishCommand { get; set; } = string.Empty;

    /// <summary>Entries drawn without their name on the map, by group key.</summary>
    public HashSet<string> IconOnly { get; set; } = new();

    /// <summary>Tick the zone's aether currents you haven't attuned to, by itself.</summary>
    public bool AutoTickAether { get; set; }

    public CombatPlugin Combat { get; set; } = CombatPlugin.RotationSolver;

    /// <summary>Chat commands used when the combat plugin is Custom.</summary>
    public string CombatStartCommand { get; set; } = "/rotation manual";
    public string CombatStopCommand { get; set; } = "/rotation off";

    /// <summary>A Dalamud repository JSON address to check for newer versions.</summary>
}

public sealed class HeadingStyle
{
    public System.Numerics.Vector4? Text { get; set; }
    public System.Numerics.Vector4? Box { get; set; }
    public int Percent { get; set; } = 100;
    public int Font { get; set; }
}

public sealed class ExtraTab
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<TabEntry> Entries { get; set; } = new();
}

/// <summary>Something from the lists kept in a tab, with the zone it was picked in.</summary>
public sealed class TabEntry
{
    public string Key { get; set; } = string.Empty;
    public uint Zone { get; set; }
    public string Name { get; set; } = string.Empty;
}

public enum AlarmClock { Eorzea, Local, Server }

public sealed class Countdown
{
    public string Name { get; set; } = string.Empty;
    public int Minutes { get; set; }
    public long Ends { get; set; }
    public bool Rang { get; set; }
}

public sealed class TimerOption
{
    public bool Remind { get; set; } = true;
    public int Before { get; set; }
    public bool Screen { get; set; } = true;
    public bool Chat { get; set; } = true;
    public bool Sound { get; set; }
    public bool InPanel { get; set; }
    public bool OnRow { get; set; } = true;
    public bool OnCard { get; set; }
    /// <summary>Minutes left at which the card starts its warning; 0 is off.</summary>
    public int WarnAt { get; set; }
    /// <summary>The background animation; -1 is none.</summary>
    public int WarnLook { get; set; } = 1;
    public bool WarnRow { get; set; } = true;
    /// <summary>How fast the warning moves, as a percentage.</summary>
    public int WarnSpeed { get; set; } = 100;
    /// <summary>The warning's colour; none means the theme's pink.</summary>
    public System.Numerics.Vector4? WarnColour { get; set; }
    /// <summary>What the words do; 0 is nothing.</summary>
    public int WarnText { get; set; }
    /// <summary>The words' own colour and speed; until set they follow the background's.</summary>
    public System.Numerics.Vector4? WarnTextColour { get; set; }
    public int? WarnTextSpeed { get; set; }
    /// <summary>The words and the background share one colour and speed.</summary>
    public bool WarnLink { get; set; }
}

public sealed class Alarm
{
    public AlarmClock Clock { get; set; }
    public int Hour { get; set; }
    public int Minute { get; set; }
    public string Label { get; set; } = string.Empty;
    public bool Repeat { get; set; }
    public bool On { get; set; } = true;
}
