#!/usr/bin/env bash
# Build the checked-out fork revision and start the configured stack.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
compose=(docker compose)
docker compose version >/dev/null 2>&1 || compose=(docker-compose)
export MH_VERSION="$(scripts/mmhd-version.sh)"
if [[ ! -f .env ]] || ! grep -Eq '^COMPOSE_FILE=.*docker-compose\.mmhd\.yml' .env; then
  if [[ ${1:-} == --if-changed ]]; then
    echo "Local MMHD Compose configuration unavailable; skipping scheduled deployment." >&2
    exit 1
  fi
  exec "${compose[@]}" up -d --build --wait
fi

# Serialize scheduled and manual deployments. The lock is released on exit or crash.
mkdir -p .mmhd-local
if [[ ${MMHD_DEPLOY_LOCKED:-} != 1 ]]; then
  exec python3 -c 'import fcntl, os, sys
lock = open(".mmhd-local/deploy.lock", "a")
fcntl.flock(lock, fcntl.LOCK_EX)
os.set_inheritable(lock.fileno(), True)
os.environ["MMHD_DEPLOY_LOCKED"] = "1"
os.execv(sys.argv[1], sys.argv[1:])' "$0" "$@"
fi

api_key=$(python3 scripts/mmhd-build-key.py api)
web_key=$(python3 scripts/mmhd-build-key.py frontend)
export MMHD_API_IMAGE="local/mmhd-api:dev-$api_key"
export MMHD_FRONTEND_BUILD="./.mmhd-local/releases/dev-$web_key/frontend"
bundle="${MMHD_FRONTEND_BUILD#./}"

# The timer uses this fast path. Verify both the recorded configuration and the live containers.
if [[ ${1:-} == --if-changed ]] &&
  grep -Fxq "MMHD_API_IMAGE=$MMHD_API_IMAGE" .env &&
  grep -Fxq "MMHD_FRONTEND_BUILD=$MMHD_FRONTEND_BUILD" .env &&
  [[ $(docker inspect -f '{{.Config.Image}} {{.State.Status}}' musichoarder-api-1 2>/dev/null) == "$MMHD_API_IMAGE running" ]] &&
  [[ $(docker inspect -f '{{range .Mounts}}{{if eq .Destination "/app/build"}}{{.Source}}{{end}}{{end}} {{.State.Status}}' musichoarder-frontend-1 2>/dev/null) == "$PWD/$bundle running" ]]; then
  exit 0
fi

if ! docker image inspect "$MMHD_API_IMAGE" >/dev/null 2>&1; then
  MMHD_BUILD_TAG=local/mmhd-api:building MH_VERSION="$MH_VERSION.dev.$api_key" scripts/build-mmhd-api.sh
  [[ $(python3 scripts/mmhd-build-key.py api) == "$api_key" ]] || { echo "API changed during build; retrying next cycle." >&2; exit 1; }
  docker tag local/mmhd-api:building "$MMHD_API_IMAGE"
fi
if [[ ! -d "$bundle" ]]; then
  # Build apart from the interactive checkout so concurrent frontend checks cannot replace its output.
  work=".mmhd-local/frontend-work"
  mkdir -p "$work" "$(dirname "$bundle")"
  rsync -a --delete --exclude=node_modules --exclude=.svelte-kit --exclude=build frontend/ "$work/"
  ( cd "$work" && bun install --ignore-scripts --frozen-lockfile && bun run build )
  [[ $(python3 scripts/mmhd-build-key.py frontend) == "$web_key" ]] || { echo "Frontend changed during build; retrying next cycle." >&2; exit 1; }
  mv "$work/build" "$bundle"
fi
"${compose[@]}" up -d --no-deps --pull never --wait api frontend
# Persist the two successful selections for ordinary Compose restarts.
umask 077
env_file=$(realpath .env)
tmp=$(mktemp "$(dirname "$env_file")/.mmhd-local/env.XXXXXX")
trap 'rm -f "$tmp"' EXIT
awk '!/^(MMHD_API_IMAGE|MMHD_FRONTEND_BUILD)=/' .env > "$tmp"
printf '\nMMHD_API_IMAGE=%s\nMMHD_FRONTEND_BUILD=%s\n' "$MMHD_API_IMAGE" "$MMHD_FRONTEND_BUILD" >> "$tmp"
mv "$tmp" "$env_file"
