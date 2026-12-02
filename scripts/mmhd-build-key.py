#!/usr/bin/env python3
"""Identify the local build inputs, including staged, unstaged and new source files."""
import hashlib
import os
import subprocess
import sys
from pathlib import Path


def git(*args):
    return subprocess.check_output(["git", *args])


paths = {
    "api": ["MusicHoarder.Api", "MusicHoarder.ServiceDefaults", "global.json", "nuget.config",
            "frontend/src/lib/library/discogs-taxonomy.json", "docker/mmhd", "scripts/build-mmhd-api.sh"],
    "frontend": ["frontend"],
}[sys.argv[1]]
digest = hashlib.sha256(git("ls-tree", "-z", "HEAD", "--", *paths))
digest.update(git("diff", "--binary", "--no-ext-diff", "--no-renames", "HEAD", "--", *paths))
for name in sorted(filter(None, git("ls-files", "-z", "--others", "--exclude-standard", "--", *paths).split(b"\0"))):
    digest.update(name + b"\0")
    digest.update(hashlib.sha256(Path(os.fsdecode(name)).read_bytes()).digest())
print(digest.hexdigest()[:20])
