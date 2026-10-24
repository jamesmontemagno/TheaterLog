"""Preserve unchanged checkout/XcodeGen input mtimes for incremental CI builds."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess


def prepare_inputs(root: Path, manifest: Path, paths: list[str]) -> int:
    previous = json.loads(manifest.read_text()) if manifest.exists() else {}
    current = {}
    restored = 0
    for relative in paths:
        path = root / relative
        if not path.is_file() or path.is_symlink():
            continue
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        cached = previous.get(relative)
        # Fresh checkouts and XcodeGen reset mtimes even when bytes are identical.
        if cached is not None and cached["sha256"] == digest:
            os.utime(path, ns=(path.stat().st_atime_ns, cached["mtime_ns"]))
            restored += 1
        current[relative] = {
            "sha256": digest,
            "mtime_ns": path.stat().st_mtime_ns,
        }
    manifest.write_text(json.dumps(current, sort_keys=True))
    print(f"Restored timestamps for {restored}/{len(current)} unchanged iOS inputs")
    return restored


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("manifest", type=Path)
    args = parser.parse_args()
    tracked = subprocess.check_output(
        ["git", "ls-files", "-z", "--", "ios"], cwd=args.root
    ).decode().split("\0")
    prepare_inputs(args.root, args.manifest, [path for path in tracked if path])


if __name__ == "__main__":
    main()
