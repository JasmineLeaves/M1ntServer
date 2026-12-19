"""Copy completed Dumper bodies into Resources without rewriting their contents."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path


def import_captures(captures: list[Path], output: Path, *, base_resources: Path | None = None) -> dict:
    output = output.resolve()
    chosen = {}
    sources = []
    if any((output / name).exists() for name in ("resource_manifest.jsonl", "resource_state.json", "dumper_import.json")):
        raise ValueError("Resources already has import metadata; import into a fresh directory")
    if not captures:
        raise ValueError("No new Dumper captures")
    base = base_resources.resolve() if base_resources else None
    inputs = ([base] if base else []) + [path.resolve() for path in captures]
    build = None
    for index, capture in enumerate(inputs):
        if output == capture or output in capture.parents or capture in output.parents:
            raise ValueError("Resources must be separate from original captures")
        state = json.loads((capture / "resource_state.json").read_bytes())
        if state.get("success") is not True or state.get("status") not in {"complete", "complete_with_unresolved"}:
            raise ValueError(f"Capture is not finished successfully: {capture}")
        is_base = base is not None and index == 0
        if not state.get("build_sha256") or (not is_base and build is not None and state["build_sha256"] != build):
            raise ValueError("All captures must belong to the same verified build")
        if is_base:
            base_build = state["build_sha256"]
        else:
            build = state["build_sha256"]
        if is_base:
            previous = json.loads((capture / "dumper_import.json").read_bytes())
            if (previous.get("format") != "MintServerDumperImport-v1"
                    or previous.get("latest_build_sha256", previous.get("build_sha256")) != base_build
                    or previous.get("resources") != state.get("resources")):
                raise ValueError(f"Base import identity or count differs from resource state: {capture}")
            sources.extend(previous["sources"])
            source_builds = {Path(row["capture"]): row["build_sha256"] for row in sources}
        else:
            sources.append({"capture": str(capture), "build_sha256": build, "status": state["status"]})
        seen = set()
        with (capture / "resource_manifest.jsonl").open(encoding="utf8") as stream:
            for line in stream:
                if not line.strip():
                    continue
                entry = json.loads(line)
                relative = Path(entry["file"])
                source = (capture / relative).resolve()
                # Some Windows exports interpreted UTF-8 filenames as GBK. The JSON
                # identity, body digest and output path still use the original manifest.
                if not is_base and not entry['file'].isascii() and not source.is_file():
                    try:
                        alternate = entry['file'].encode('utf-8').decode('gbk')
                    except UnicodeDecodeError:
                        alternate = entry['file']
                    source = (capture / alternate).resolve()
                    entry['source_file'] = alternate
                if (relative.is_absolute() or len(relative.parts) < 2 or relative.parts[0] != 'data'
                        or ".." in relative.parts or not source.is_relative_to(capture / "data")
                        or relative.parts[1].casefold() == "_offline_pak"):
                    raise ValueError(f"Unsafe body path: {relative}")
                if entry["object"] in seen:
                    raise ValueError(f"Duplicate resource identity: {entry['object']}")
                seen.add(entry["object"])
                if is_base:
                    original = Path(entry["source_capture"])
                    # Older imports recorded the complete file name, later imports the directory.
                    origin = original
                    if original.suffix == '.jsonl':
                        if original.parts[-len(relative.parts):] != relative.parts:
                            raise ValueError(f"Unexpected original resource path: {original}")
                        origin = original.parents[len(relative.parts) - 1]
                    if origin not in source_builds or entry.get('build_sha256', source_builds[origin]) != source_builds[origin]:
                        raise ValueError(f"Unknown base resource provenance: {original}")
                    entry['build_sha256'] = source_builds[origin]
                else:
                    entry.update(source_capture=str(capture), build_sha256=build)
                chosen[entry["object"]] = (entry, source, is_base)
        if state.get("resources", len(seen)) != len(seen):
            raise ValueError(f"Incomplete resource manifest: {capture}")
        if not is_base:
            sources[-1]["resources"] = len(seen)
            if sources[-1] in sources[:-1]:
                sources.pop()
    if not chosen:
        raise ValueError("No indexed Dumper bodies")
    output.mkdir(parents=True, exist_ok=True)
    destinations = set()
    manifest = []
    for identity, (entry, source, is_base) in sorted(chosen.items()):
        relative = Path(entry["file"])
        key = relative.as_posix().casefold()
        if key in destinations:
            raise ValueError(f"Output path collision: {relative}")
        destinations.add(key)
        target = output / relative
        if not target.resolve().is_relative_to(output):
            raise ValueError(f"Output path escapes Resources: {relative}")
        if target.exists():
            raise ValueError(f"Refusing to overwrite {target}")
        data = source.read_bytes()
        digest = hashlib.sha256(data).hexdigest()
        if (is_base or 'sha256' in entry) and entry.get('sha256') != digest:
            raise ValueError(f"Body hash mismatch: {source}")
        lines = iter(line for line in data.splitlines() if line.strip())
        header = json.loads(next(lines, b'{}'))
        if header.get("object") != identity or header.get('kind') != entry['kind']:
            raise ValueError(f"Body identity mismatch: {source}")
        count = 0
        for line in lines:
            if not isinstance(json.loads(line), dict):
                raise ValueError(f"Invalid resource record: {source}")
            count += 1
        if entry["kind"] in {"DataTable", "CurveTable"} and count != entry["records"]:
            raise ValueError(f"Incomplete table: {source}")
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        if hashlib.sha256(target.read_bytes()).hexdigest() != digest:
            raise ValueError(f"Copied body differs: {target}")
        manifest.append({**entry, "sha256": digest})
    result = {"format": "MintServerDumperImport-v1", "build_sha256": build,
              "sources": sources, "resources": len(manifest), "merge_policy": "later_capture_wins_by_object"}
    if base:
        result["build_sha256"] = previous["build_sha256"]
        result["latest_build_sha256"] = build
    (output / "resource_manifest.jsonl").write_text("".join(json.dumps(row, ensure_ascii=False) + "\n" for row in manifest), encoding="utf8")
    (output / "resource_state.json").write_text(json.dumps({
        "format": "EbonResources-v1", "status": "complete_with_unresolved", "success": True,
        "build_sha256": build, "resources": len(manifest),
        "unresolved": sum(row.get("unresolved", 0) for row in manifest),
        "rows": sum(row.get("records", 0) for row in manifest if row["kind"] in {"DataTable", "CurveTable"})
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf8")
    (output / "dumper_import.json").write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf8")
    return result


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--capture", action="append", type=Path, required=True)
    parser.add_argument("--base-resources", type=Path, help="Keep verified bodies and source history from an existing import")
    parser.add_argument("--out", type=Path, default=Path(__file__).resolve().parents[1] / "Resources")
    args = parser.parse_args()
    print(json.dumps(import_captures(args.capture, args.out, base_resources=args.base_resources), ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
