# Third-party notices

Will-o-Lantern, Copyright (C) 2026 NeonGhostCinnamon.

Will-o-Lantern is licensed under the GNU Affero General Public License v3 (see LICENSE.md),
because it includes data from projects under that licence and the GPL v3.

| Included file | Source | Licence | Changes made |
| --- | --- | --- | --- |
| Data/fishing_spots.json | WahTools (https://puni.sh/api/repository/wah), via the WahToolsCinnamon copy of its `Data/Feesh/stands.json` | AGPL-3.0 (LICENSE.md) | Kept only each spot's id, name, territory, first position and the facing there. |
| Data/fish_info.json | WahTools, via the WahToolsCinnamon copy of its `Data/Feesh/fish.json` | AGPL-3.0 (LICENSE.md) | Kept only each fish's tug, hookset, bait, mooch chain, time window, weather and intuition length. |
| Data/monster_spawns.csv | FFXIV Teamcraft (https://github.com/ffxiv-teamcraft/ffxiv-teamcraft), `monsters.json`, Copyright (c) 2017 Flavien Normand | MIT (licenses/MIT-FFXIV-Teamcraft.txt) | Converted to CSV, nearby points merged. |
| Data/monster_spawns.csv (added hunt mark points) | LuminaSupplemental by Critical-Impact (https://github.com/Critical-Impact/LuminaSupplemental), `MobSpawn.csv` | GPL-3.0 (licenses/GPL-3.0.txt) | Hunt mark points only, converted to the same columns. |
| Data/monster_spawns.csv (added hunting log points) | Hunty by Infi (https://github.com/Infiziert90/Hunty), `monsters.json`, Copyright (c) 2024 Infi | MIT (licenses/MIT-Hunty.txt) | Only monsters the other sources have no spot for on that map; position only, no height or level. |
| Data/monster_drops.csv | LuminaSupplemental, `MobDrop.csv` | GPL-3.0 (licenses/GPL-3.0.txt) | None. |
| Data/node_positions.json | GatherBuddy Reborn (https://github.com/FFXIV-CombatReborn/GatherBuddyReborn), `GatherBuddy/CustomInfo/world_locations.json` | Apache-2.0 (licenses/Apache-2.0.txt) | None, apart from the file name. |
| Treasure map node table (src/TreasureMaps.cs) | GatherBuddy Reborn (https://github.com/FFXIV-CombatReborn/GatherBuddyReborn), `GatherBuddy.GameData/Data/HiddenMaps.cs` | Apache-2.0 (licenses/Apache-2.0.txt) | Rewritten as a C# table; a repeated number dropped. |
| images/discord.png | The Discord logo, a trademark of Discord Inc. | Discord brand guidelines | Used only on the button that links to the Discord server. |
| Nunito-Black.ttf | Nunito font | SIL Open Font License 1.1 (Nunito-OFL.txt) | None. |

Code that learned from other projects:

- Minimap dots (MapOverlay.cs): the minimap sizing values follow MiniMappingway by jaycewhite (https://github.com/jaycewhite/MiniMappingway), MIT (licenses/MIT-MiniMappingway.txt).
- Picking up hunt bills (BillPickup.cs): the board ids and places, menu lines and Accept button follow Henchman by Knightmore (https://github.com/Knightmore/Henchman), AGPL-3.0 (LICENSE.md).
- Combat plugin control (CombatBridge.cs): WahTools' approach and Wrath Combo settings were used as a reference (AGPL-3.0, LICENSE.md).

Facts gathered from community wikis:

- S rank spawn conditions and return times (SpecialMarks.cs, MarkFates.cs): the Console Games Wiki.
- The weather each sightseeing vista asks for (MapSidebarTools.cs): the community wiki's sightseeing log list.

Final Fantasy XIV and its game data are (c) Square Enix Co., Ltd. This plugin is not affiliated with
or endorsed by Square Enix.
