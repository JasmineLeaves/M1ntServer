#!/usr/bin/env python3
"""Build CUE4Parse JSON mappings from an EbonCore-Dumper types.jsonl capture.

Preserves CPF_Transient (0x2000) fields so transient UObject/DataTable properties
deserialize cleanly offline in CUE4Parse.
"""

from __future__ import annotations

import argparse
import json
import os
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_REFLECTION_ROOT = Path(os.environ.get("EBONCORE_DUMPER_REFLECTION", "")) if os.environ.get("EBONCORE_DUMPER_REFLECTION") else None

SKIP_FIELD_FLAGS = 0x800000000 | 0x80000000000000  # Keep CPF_Transient (0x2000).


def make_prop(detail: dict | None, fallback_type: str = "", fallback_target: str | None = None) -> dict:
    info = detail or {}
    prop_type = info.get("type") or fallback_type
    target = info.get("target") or fallback_target
    mapped: dict[str, object] = {"type": prop_type}

    if prop_type == "StructProperty" and target:
        mapped["struct"] = target.split(".")[-1]
    elif prop_type == "EnumProperty":
        if target:
            mapped["enum"] = target.split(".")[-1]
        mapped["enumAsByte"] = False
        underlying = info.get("underlying")
        if underlying:
            mapped["inner"] = make_prop(underlying)
    elif prop_type == "ByteProperty" and target:
        mapped["enum"] = target.split(".")[-1]
        mapped["enumAsByte"] = True
    elif prop_type in ("ArrayProperty", "SetProperty"):
        inner = info.get("inner")
        if inner:
            mapped["inner"] = make_prop(inner)
    elif prop_type == "MapProperty":
        if info.get("key"):
            mapped["inner"] = make_prop(info["key"])
        if info.get("value"):
            mapped["value"] = make_prop(info["value"])
    return mapped


def build_mappings(types_path: Path, output_path: Path) -> dict[str, int]:
    types: list[dict] = []
    enums: list[dict] = []
    with types_path.open("r", encoding="utf-8") as handle:
        for line in handle:
            if not line.strip():
                continue
            row = json.loads(line)
            kind = row.get("kind")
            if kind in ("class", "struct"):
                fields = sorted(row.get("fields") or [], key=lambda item: item.get("offset", 0))
                props = []
                for field in fields:
                    if field.get("kind") not in (None, "property"):
                        continue
                    flags = int(field.get("flags") or "0", 0)
                    if flags & SKIP_FIELD_FLAGS:
                        continue
                    props.append({
                        "name": field["name"],
                        "array": max(1, int(field.get("array_dim") or 1)),
                        "mapping": make_prop(
                            field.get("detail"),
                            fallback_type=field.get("type") or "",
                            fallback_target=field.get("target"),
                        ),
                    })
                entry: dict[str, object] = {
                    "name": row["path"].split(".")[-1],
                    "super": row["super"].split(".")[-1] if row.get("super") else None,
                    "properties": props,
                }
                types.append(entry)
            elif kind == "enum":
                enums.append({
                    "name": row["path"].split(".")[-1],
                    "values": [
                        {
                            "name": entry["name"].split("::")[-1],
                            "value": entry["value"],
                        }
                        for entry in (row.get("enum_values") or [])
                    ],
                })

    output_path.parent.mkdir(parents=True, exist_ok=True)
    with output_path.open("w", encoding="utf-8") as handle:
        json.dump({"types": types, "enums": enums}, handle, ensure_ascii=False)
    return {"types": len(types), "enums": len(enums)}


def find_latest_types_jsonl(reflection_root: Path) -> Path:
    candidates = sorted(
        (p / "types.jsonl" for p in reflection_root.iterdir() if p.is_dir() and (p / "types.jsonl").is_file()),
        key=lambda p: p.stat().st_mtime,
        reverse=True,
    )
    if not candidates:
        raise FileNotFoundError(f"No types.jsonl found under {reflection_root}")
    return candidates[0]


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--types", type=Path, help="Input EbonCore-Dumper types.jsonl path")
    parser.add_argument("--reflection-root", type=Path, default=DEFAULT_REFLECTION_ROOT,
                        help="Reflection root directory containing capture folders (or set EBONCORE_DUMPER_REFLECTION)")
    parser.add_argument(
        "--output",
        type=Path,
        default=ROOT / "Resources" / "data" / "_offline_pak" / "mappings_1514.json",
        help="Output CUE4Parse JSON mappings path",
    )
    args = parser.parse_args()
    if args.types is not None:
        types_path = args.types
    elif args.reflection_root is not None:
        types_path = find_latest_types_jsonl(args.reflection_root)
    else:
        parser.error("Provide --types or --reflection-root (or set EBONCORE_DUMPER_REFLECTION).")
    counts = build_mappings(types_path, args.output)
    print(f"Wrote {args.output} from {types_path}: {counts['types']} types, {counts['enums']} enums")


if __name__ == "__main__":
    main()
