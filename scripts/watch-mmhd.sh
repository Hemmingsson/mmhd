#!/usr/bin/env bash
# Enable checkout deployments at login on the Mac that hosts the local Compose stack.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
[[ $(uname) == Darwin && -f .env ]] && grep -Eq '^COMPOSE_FILE=.*docker-compose\.mmhd\.yml' .env || {
  echo "Run this on the Mac with the local MMHD Compose configuration." >&2
  exit 1
}
label=local.musichoarder-dev-deploy
plist="$HOME/Library/LaunchAgents/$label.plist"
mkdir -p "$HOME/Library/LaunchAgents" .mmhd-local
python3 - "$plist" "$label" <<'PY'
import os
import plistlib
import sys

root = os.getcwd()
with open(sys.argv[1], "wb") as f:
    plistlib.dump({
        "Label": sys.argv[2],
        "ProgramArguments": [root + "/scripts/install-mmhd.sh", "--if-changed"],
        "WorkingDirectory": root,
        "EnvironmentVariables": {"PATH": os.environ["PATH"]},
        "RunAtLoad": True,
        "StartInterval": 30,
        "StandardOutPath": root + "/.mmhd-local/dev-watcher.log",
        "StandardErrorPath": root + "/.mmhd-local/dev-watcher.log",
    }, f)
PY
domain="gui/$(id -u)"
launchctl bootout "$domain/$label" 2>/dev/null || true
launchctl bootstrap "$domain" "$plist"
