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

/// <summary>The line around a mark's dot and name.</summary>
public sealed class MarkBorder
{
    public System.Numerics.Vector4 Color { get; set; } = new(0f, 0f, 0f, 1f);
    public float Width { get; set; } = 1f;
}

/// <summary>Saved settings.</summary>
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public ThemeMode Theme { get; set; } = ThemeMode.Dark;

    public System.Collections.Generic.List<CustomTheme> CustomThemes { get; set; } = new();

    /// <summary>Which of them is on, when the theme is Custom.</summary>
    public string CustomThemeName { get; set; } = "";

    public bool SeasonDecorations { get; set; } = true;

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

    public bool ShowOnMinimap { get; set; } = true;

    public bool UseMount { get; set; } = true;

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

    /// <summary>Chat line and pop-up when an A or S rank hunt mark is near.</summary>
    public bool HuntAlertText { get; set; }

    public bool HuntAlertSound { get; set; } = true;

    /// <summary>Kills per monster when farming all favourites.</summary>
    public int FavouriteKills { get; set; } = 10;

    /// <summary>The sidebar is folded down to its header.</summary>
    public bool ListMinimized { get; set; }

    /// <summary>Name colours, by group key; missing means the same as the icon.</summary>
    public Dictionary<string, Vector4> EntryNameColors { get; set; } = new();

    /// <summary>Name outlines, by group key; missing means the same as the icon's.</summary>
    public Dictionary<string, MarkBorder> EntryNameBorders { get; set; } = new();

    /// <summary>The panel on the map also shows the farm goal and session.</summary>
    public bool StatusExpanded { get; set; }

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

    public bool StopWhenBagsFull { get; set; } = true;

    /// <summary>Draw where you are being taken on the map.</summary>
    public bool ShowRoute { get; set; } = true;

    public bool ShowStatusPanel { get; set; } = true;

    /// <summary>How far away, in yalms, Farm goes after a monster it sees.</summary>
    public int ChaseDistance { get; set; } = 60;

    /// <summary>The longest Farm looks around an empty camp, in seconds; 0 moves straight on.</summary>
    public int LookSeconds { get; set; } = 5;

    /// <summary>How long a killed monster's spot stays off the map.</summary>
    public int RespawnSeconds { get; set; } = 90;

    public int HuntRespawnMinutes { get; set; } = 10;

    /// <summary>The amount first offered when picking an item to gather.</summary>
    public int GatherAmount { get; set; } = 10;

    /// <summary>Nodes without the wanted item, in a row, before Gather gives up.</summary>
    public int GatherMisses { get; set; } = 8;

    /// <summary>Settings cards folded away.</summary>
    public HashSet<string> CollapsedCards { get; set; } = new();

    /// <summary>When each nearby hunt mark was last announced, so a reload doesn't announce it again.</summary>
    public Dictionary<ulong, DateTime> HuntTold { get; set; } = new();

    public bool TimedAlerts { get; set; }
    public bool TimedAlertSound { get; set; }
    public int AlertLeadMinutes { get; set; } = 3;
    public List<WatchedItem> Watched { get; set; } = new();
    public Dictionary<uint, DateTime> TimedTold { get; set; } = new();

    public List<ShoppingItem> Shopping { get; set; } = new();

    public bool CheckForUpdates { get; set; } = true;
    public bool UpdateChatNotice { get; set; }

    /// <summary>Countdowns for dead monsters: map rings, and the times in the list and map panel.</summary>
    public bool ShowRespawnRing { get; set; } = true;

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
