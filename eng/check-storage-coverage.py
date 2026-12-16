"""Check one Core Cobertura run, including compiler-generated async methods."""

import argparse
import re
import sys
import xml.etree.ElementTree as ET
from collections import Counter
from pathlib import Path


def check(report: Path) -> int:
    core = Path(__file__).resolve().parents[1] / "src" / "MiniRP.Core"
    families = ("VersionBlocks", "ConversationStorage", "ConversationVersions",
                "WorkspaceTransfer", "InteractiveRun", "RunTraceJournal")
    files = {path.name for path in core.glob("*.cs") if path.name.split(".")[0] in families}
    files.update(f"{family}.cs" for family in families)
    lines, branches = Counter(), Counter()
    errors = set()
    for _, item in ET.iterparse(report):
        if item.tag != "class":
            continue
        name = item.get("filename", "").replace("\\", "/").rsplit("/", 1)[-1]
        if name in files and item.get("name", "").startswith("MiniRP.Core."):
            for line in item.findall("lines/line"):
                location = f"{name}:{line.attrib['number']}"
                lines[name] += 1
                if int(line.get("hits", "0")) <= 0:
                    errors.add(f"{location} unexecuted line")
                if line.get("branch", "").lower() != "true":
                    continue
                coverage = line.get("condition-coverage", "")
                counts = re.search(r"\((\d+)/(\d+)\)", coverage)
                if not counts or int(counts[2]) == 0 or counts[1] != counts[2]:
                    errors.add(f"{location} incomplete branch coverage {coverage}")
                else:
                    branches[name] += int(counts[2])
        item.clear()
    for name in files:
        if not lines[name] or not branches[name]:
            errors.add(f"{name} missing line or branch data")
    if errors:
        for message in sorted(errors):
            print(message, file=sys.stderr)
        return 1
    print(f"All reported lines and {branches.total()} branch outcomes covered in {len(files)} files.")
    return 0


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("report", type=Path)
    sys.exit(check(parser.parse_args().report))
