"""Rewrite the `changelog` field of build.yaml for a release build.

Usage: python set-changelog.py <build.yaml> <changelog-file>

Only the top-level `changelog:` block is replaced; the rest of the file is kept
as is, so no YAML library is needed.
"""
import sys

build_yaml, changelog_file = sys.argv[1], sys.argv[2]

with open(changelog_file, encoding="utf-8") as f:
    changelog = f.read().strip() or "No changes listed."

with open(build_yaml, encoding="utf-8") as f:
    lines = f.read().splitlines()

out = []
skipping = False
for line in lines:
    if line.startswith("changelog:"):
        out.append("changelog: |")
        out.extend("  " + entry for entry in changelog.splitlines())
        skipping = True
        continue
    if skipping and (line.startswith((" ", "\t")) or not line.strip()):
        continue
    skipping = False
    out.append(line)

with open(build_yaml, "w", encoding="utf-8") as f:
    f.write("\n".join(out) + "\n")
