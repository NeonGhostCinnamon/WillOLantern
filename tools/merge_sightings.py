"""Adds the monsters seen inside instances to the ones bundled with Lantern.

Walk through dungeons, Bozja and so on with Lantern running, then:

    python tools/merge_sightings.py                      your own saved sightings
    python tools/merge_sightings.py friend.json ...      files other players sent

Only instance zones are kept, spots already there are skipped, and only the zone, monster,
position and level are copied. Build Lantern afterwards so it carries them.
"""
import argparse
import json
import os
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
BUNDLED = ROOT / "Data" / "instance_sightings.json"
OWN = Path(os.environ.get("APPDATA", "")) / "XIVLauncher" / "pluginConfigs" / "WillOLantern" / "seen_monsters.json"
# Sightings closer together than this count as one spot, as in SeenMonsters.cs.
SAME_PLACE = 15.0

# Towns, the Gold Saucer, open field zones, inns and housing (from the game's TerritoryType list): not instances,
# and the open world already has its own spawn list. Add the new ones after an expansion.
NOT_INSTANCES = {
    *range(128, 142), 144, *range(145, 149), *range(152, 157), *range(177, 181), 250, *range(282, 285),
    *range(339, 348), *range(384, 387), *range(397, 403), 418, 419, *range(423, 426), 429, 478,
    *range(573, 576), *range(608, 611), *range(612, 615), *range(620, 623), 628, 629, 635, 641,
    *range(649, 656), 759, *range(813, 821), 843, *range(956, 964), *range(979, 986), 990, 999,
    *range(1185, 1193), 1205,
}


def read(path):
    data = json.loads(Path(path).read_text(encoding="utf-8-sig"))
    if not isinstance(data, list):
        raise ValueError("not a list of sightings")
    return data


def clean(entry):
    """Just the fields Lantern needs, or None if the entry isn't a sighting."""
    try:
        return {
            "Territory": int(entry["Territory"]),
            "NameId": int(entry["NameId"]),
            "X": round(float(entry["X"]), 2),
            "Y": round(float(entry["Y"]), 2),
            "Z": round(float(entry["Z"]), 2),
            "Level": int(entry.get("Level", 0)),
        }
    except (KeyError, TypeError, ValueError):
        return None


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("files", nargs="*", default=[str(OWN)], help="seen_monsters.json files")
    parser.add_argument("--into", default=str(BUNDLED), help="the bundled file to add to")
    args = parser.parse_args()

    into = Path(args.into)
    merged = read(into) if into.exists() else []
    spots = {}
    for s in merged:
        spots.setdefault((s["Territory"], s["NameId"]), []).append((s["X"], s["Z"]))

    failed = False
    for name in args.files:
        try:
            entries = read(name)
        except (OSError, ValueError) as error:
            print(f"{name}: skipped, {error}")
            failed = True
            continue

        added = open_world = known = bad = 0
        for entry in entries:
            s = clean(entry)
            if s is None or s["Territory"] <= 0 or s["NameId"] <= 0:
                bad += 1
            elif s["Territory"] in NOT_INSTANCES:
                open_world += 1
            else:
                near = spots.setdefault((s["Territory"], s["NameId"]), [])
                if any((x - s["X"]) ** 2 + (z - s["Z"]) ** 2 < SAME_PLACE ** 2 for x, z in near):
                    known += 1
                    continue
                near.append((s["X"], s["Z"]))
                merged.append(s)
                added += 1

        print(f"{name}: {added} added, {known} already there, {open_world} outside instances, {bad} unreadable")

    merged.sort(key=lambda s: (s["Territory"], s["NameId"], s["X"], s["Z"]))
    # One spot a line, so a new merge reads clearly in git.
    body = ",\n".join(json.dumps(s, separators=(",", ":")) for s in merged)
    into.write_text(f"[\n{body}\n]\n" if merged else "[]\n", encoding="utf-8", newline="\n")
    print(f"{into.name}: {len(merged)} spots in {len({s['Territory'] for s in merged})} instances")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
