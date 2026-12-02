#!/usr/bin/env bash
set -eu
cd "$(dirname "$0")/.."
owner=11111111-1111-1111-1111-111111111111
scratch=$(mktemp -d "${TMPDIR:-/tmp}/vnpxop6s.XXXXXX")
trap 'rm -rf "$scratch"' EXIT
dotnet run --no-build --project tests -- --snapshot > "$scratch/before"
for run in 1 2; do
  dotnet run --no-build --project command -- "$owner" > "$scratch/$run.json"
done
dotnet run --no-build --project tests -- --snapshot > "$scratch/after"
cmp "$scratch/before" "$scratch/after"
cmp "$scratch/1.json" "$scratch/2.json"
python3 - "$scratch/1.json" <<'PY'
import json, pathlib, sys
report = pathlib.Path(sys.argv[1]).read_text()
data = json.loads(report)
assert data['songCount'] == 4 and len(data['fingerprint']) == 64
assert data['compilationTrackCount'] == 2
assert all(song['OriginalLabel'] == 'Original' and song['IsManuallyApproved'] for song in data['songs'] if song['Album'] == 'Example')
assert all(song['Genre'] == 'Jazz' and song['Tags'] == ['Fusion'] for song in data['songs'] if song['Album'] == 'Example')
assert data['ambiguousEditionCount'] == 2
assert next(a for a in data['albums'] if a['album'] == 'SEPARATE EDITIONS')['conflicts'] == {'MusicBrainzReleaseGroupId': ['group-a', 'group-b']}
assert next(a for a in data['albums'] if a['album'] == 'EXAMPLE')['conflicts']['Label'] == ['First', 'Second']
assert 'Other-only' not in report
assert data['aliases'][0]['AliasKey'] == 'variant'
print('InventoryRepeatIsStable and InventorySeparatesOwnersAndConflicts passed')
PY
dotnet run --no-build --project tests -- --move-path
trap 'dotnet run --no-build --project tests -- --restore-path; rm -rf "$scratch"' EXIT
dotnet run --no-build --project command -- "$owner" > "$scratch/moved.json"
python3 - "$scratch/1.json" "$scratch/moved.json" <<'PYTHON'
import json, sys
with open(sys.argv[1]) as original, open(sys.argv[2]) as moved:
    assert json.load(original)['fingerprint'] != json.load(moved)['fingerprint']
print('InventoryFingerprintTracksFileMoves passed')
PYTHON
