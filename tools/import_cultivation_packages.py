"""Build a local cultivation supplement from parsed packages, preserving the original dump."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path


def _resolve_table_path(source: Path, name: str) -> Path | None:
    pkg = source / (name + ".package.json")
    if pkg.is_file():
        return pkg
    for ext in (".json", ".jsonl"):
        direct = source / (name + ext)
        if direct.is_file():
            return direct
    for ext in (".json", ".jsonl"):
        candidates = sorted(
            (p for p in source.rglob(f"{name}{ext}") if "_offline_pak" not in p.parts or "_offline_pak" in source.parts),
            key=lambda p: (len(p.parts), str(p)),
        )
        if candidates:
            return candidates[0]
    return None


def build_supplement(source: Path, dump: Path, image: Path | None = None, module_sha256: str | None = None) -> dict:
    provenance = json.loads((dump / "dumper_import.json").read_text(encoding="utf8"))
    if image is not None:
        with image.open("rb") as stream:
            module_hash = hashlib.file_digest(stream, "sha256").hexdigest()
        if module_hash != provenance["build_sha256"]:
            raise ValueError("Client module and imported dump have different fingerprints")
    effective_sha256 = module_sha256 or provenance["build_sha256"]
    tables = {}
    sources = []

    def read(name):
        path = _resolve_table_path(source, name)
        if path is None:
            raise ValueError(f"Expected a nonempty {name} table")
        raw = path.read_bytes()
        sha = hashlib.sha256(raw).hexdigest()
        if path.suffix == ".jsonl":
            lines = [json.loads(line) for line in raw.decode("utf-8-sig").splitlines() if line.strip()]
            if not lines or lines[0].get("kind") != "DataTable":
                raise ValueError(f"Expected a nonempty {name} table")
            rows = {entry["row"]: entry["values"] for entry in lines[1:] if "row" in entry and "values" in entry}
            if not rows:
                raise ValueError(f"Expected a nonempty {name} table")
            sources.append({"File": str(path.resolve()), "Sha256": sha, "Package": lines[0]["object"].rsplit(".", 1)[0], "Rows": len(rows)})
            return lines[0]["object"], rows
        exports = json.loads(raw.decode("utf-8-sig"))
        candidates = [row for row in exports if isinstance(row, dict) and row.get("Type") == "DataTable" and row.get("Name") == name]
        if len(candidates) != 1 or not candidates[0].get("Rows"):
            raise ValueError(f"Expected a nonempty {name} table")
        table = candidates[0]
        sources.append({"File": str(path.resolve()), "Sha256": sha,
                        "Package": table["Package"], "Rows": len(table["Rows"])})
        return table["Package"] + "." + name, table["Rows"]

    def unwrap_element_data(element):
        if isinstance(element, dict) and "_type" in element and "value" in element and isinstance(element["value"], dict):
            return element["value"]
        return element

    for name in ("DT_PlayerPackData", "DT_PlayerModifyPackData"):
        identity, rows = read(name)
        tables[identity] = rows
    identity, rows = read("DT_CharacterAbilityConfig")
    skill_types = {"Passive": 1, "Proactive": 2, "City": 4}
    skills = {}
    for character, row in rows.items():
        skills[character] = {}
        for field in ("CharacterAbilityList", "PassiveAbilityList", "CityList"):
            entries = []
            for entry in row.get(field) or ():
                key = entry.get("Key", entry.get("key"))
                value = entry.get("Value", entry.get("value")) or {}
                ability_type = value.get("AbilityType")
                if isinstance(ability_type, dict):
                    type_name = str(ability_type.get("name", "")).split("::")[-1]
                else:
                    type_name = str(ability_type).split("::")[-1]
                entries.append({"key": key, "value": {
                    "AbilityType": {"name": "ECharacterAbilityType::" + type_name, "value": skill_types[type_name]},
                    "LevelsCostItems": value["LevelsCostItems"]}})
            skills[character][field] = entries
    tables[identity] = skills
    identity, rows = read("DT_ItemConfig")
    cards = {}
    for item in ("CharacterUpMaterial_lv1", "CharacterUpMaterial_lv2", "CharacterUpMaterial_lv3"):
        data = unwrap_element_data(rows[item]["ElementData"])
        if not isinstance(data, dict) or set(data) != {"EXP", "CostGold"} or data["EXP"] <= 0:
            raise ValueError(f"Invalid consumable experience data for {item}")
        cards[item] = {"ElementData": {"_type": "/Script/HTGame.ConsumableItemData", "value": data}}
    tables[identity] = cards
    identity, rows = read("DT_Character")
    tables[identity] = {character: {"ElementData": {"_type": "/Script/HTGame.CharacterItemData", "value": {
        "AwakenAwards": [{"key": int(entry.get("Key", entry.get("key"))), "value": entry.get("Value", entry.get("value"))}
                         for entry in (unwrap_element_data(row["ElementData"]).get("AwakenAwards") or ())]
    }}} for character, row in rows.items()}
    return {"Format": "MintServerCultivationResources-v1", "ModuleSha256": effective_sha256,
            "Source": "Offline cooked packages with PatchPaks mounted; reflected schemas; existing dump retained",
            "Sources": sources, "Tables": tables}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--resources", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--image", type=Path, required=False, default=None)
    parser.add_argument("--module-sha256", default=None)
    args = parser.parse_args()
    result = build_supplement(args.source, args.resources, args.image, module_sha256=args.module_sha256)
    temporary = args.output.with_name(args.output.name + ".import-tmp")
    temporary.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf8", newline="\n")
    temporary.replace(args.output)
    print(f"Wrote {len(result['Tables'])} cultivation tables from {len(result['Sources'])} package exports")


if __name__ == "__main__":
    main()
