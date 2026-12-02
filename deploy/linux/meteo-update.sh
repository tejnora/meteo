#!/usr/bin/env bash
# Installs the latest GitHub release of the Meteo server (or the given tag) and restarts the service.
#
#   meteo-update.sh            – latest release, does nothing when it is already installed
#   meteo-update.sh v1.2.0     – a specific version (also for going back to an older one)
#   meteo-update.sh --loop     – checks every 15 minutes, for an init without timers (OpenRC service meteo-update)
#
# Layout:  $METEO_HOME/releases/<tag>/   unpacked releases (the last $METEO_KEEP are kept)
#          $METEO_HOME/current           symlink to the running one
#          $METEO_HOME/tmp/              downloads – on the same disk as the releases (the system disk may be small)
# After the switch it waits until the server answers; if it does not, it switches back and restarts the old version.
# Needs: curl or wget, grep, awk, tar, sha256sum and systemd or OpenRC – nothing to install on a usual distribution.
# For a private repository set GITHUB_TOKEN (read access to the repository), e.g. in /etc/meteo/update.env.
set -euo pipefail

# settings (systemd loads the file itself; under OpenRC and by hand it is read here)
if [[ -r /etc/meteo/update.env ]]; then set -a; . /etc/meteo/update.env; set +a; fi

REPO="${METEO_REPO:-tejnora/meteo}"
BASE="${METEO_HOME:-/opt/meteo}"
SERVICE="${METEO_SERVICE:-meteo}"
KEEP="${METEO_KEEP:-3}"
HEALTH_URL="${METEO_HEALTH_URL:-http://127.0.0.1:5180/api/forecast}"
SUFFIX="linux-arm64.tar.gz"

LOG_DIR="$BASE/log"

log() { echo "$(date '+%F %T') $*"; }

# --loop: the update check every 15 minutes (OpenRC has no timers); also keeps the log files under OpenRC small
if [[ "${1:-}" == "--loop" ]]; then
  sleep 120
  while :; do
    "$0" || true
    for f in "$LOG_DIR"/*.log; do
      # copy and truncate: the service keeps the file open in append mode
      [[ -f "$f" && $(stat -c %s "$f") -gt 10485760 ]] && cp "$f" "$f.1" && : > "$f"
    done
    sleep 900
  done
fi

# HTTP: GET <url> <accept> [output file] – curl, or wget where curl is missing
headers=()
[[ -n "${GITHUB_TOKEN:-}" ]] && headers=("Authorization: Bearer ${GITHUB_TOKEN}")
http_get() {
  local h args=()
  if command -v curl >/dev/null; then
    for h in "${headers[@]}" "Accept: $2"; do args+=(-H "$h"); done
    curl -fsSL "${args[@]}" -o "${3:--}" "$1"
  else
    for h in "${headers[@]}" "Accept: $2"; do args+=("--header=$h"); done
    wget -q "${args[@]}" -O "${3:--}" "$1"
  fi
}

api() { http_get "https://api.github.com/repos/${REPO}/$1" "application/vnd.github+json"; }

# assets are downloaded through the API (works for public and private repositories)
download() { http_get "$1" "application/octet-stream" "$2"; }

restart_service() {
  if [[ -d /run/systemd/system ]]; then systemctl restart "$SERVICE"; else rc-service "$SERVICE" restart; fi
}

if [[ $# -ge 1 ]]; then release=$(api "releases/tags/$1"); else release=$(api "releases/latest"); fi
# The API JSON is read with grep/awk (no jq to install): its string fields "key": "value", in document order.
tag=$(grep -oE '"tag_name": *"[^"]*"' <<<"$release" | head -n1 | cut -d'"' -f4)
# API URL of the asset with this exact name – an asset object lists its "url" before its "name"
asset_url() {
  grep -oE '"(url|name)": *"[^"]*"' <<<"$release" | awk -F'"' -v want="$1" '
    $2 == "url" && $4 ~ /\/releases\/assets\// { u = $4 }
    $2 == "name" && $4 == want && u != "" { print u; exit }'
}
[[ -n "$tag" && "$tag" != "null" ]] || { log "Release nenalezen."; exit 1; }

current=""
[[ -L "$BASE/current" ]] && current=$(basename "$(readlink -f "$BASE/current")")
if [[ "$tag" == "$current" ]]; then
  log "Verze $tag už běží."
  exit 0
fi
# a version that did not start is not tried again automatically (only when given explicitly)
if [[ $# -eq 0 && -f "$BASE/failed" && "$(cat "$BASE/failed")" == "$tag" ]]; then
  log "Verze $tag dříve nenaběhla – přeskakuji (ručně: meteo-update.sh $tag)."
  exit 0
fi

archive_url=$(asset_url "meteo-$tag-$SUFFIX")
sum_url=$(asset_url "meteo-$tag-$SUFFIX.sha256")
[[ -n "$archive_url" && -n "$sum_url" ]] || { log "Release $tag nemá balík *-$SUFFIX."; exit 1; }

log "Instaluji $tag (běží: ${current:-nic})"
mkdir -p "$BASE/tmp"
tmp=$(mktemp -d "$BASE/tmp/update.XXXXXX")
trap 'rm -rf "$tmp"' EXIT
archive="$tmp/meteo-$tag-$SUFFIX"
download "$archive_url" "$archive"
download "$sum_url" "$tmp/sum"
# the checksum file names the archive – compare only the hash
[[ "$(cut -d' ' -f1 "$tmp/sum")" == "$(sha256sum "$archive" | cut -d' ' -f1)" ]] || { log "Kontrolní součet nesedí."; exit 1; }

mkdir -p "$BASE/releases"
rm -rf "$BASE/releases/$tag" "$tmp/x"
mkdir "$tmp/x"
tar -xzf "$archive" -C "$tmp/x"
mv "$tmp/x/meteo" "$BASE/releases/$tag"

switch_to() { ln -sfn "releases/$1" "$BASE/current.new" && mv -T "$BASE/current.new" "$BASE/current"; }

switch_to "$tag"
restart_service

for _ in $(seq 1 60); do
  if http_get "$HEALTH_URL" "*/*" /dev/null 2>/dev/null; then
    log "Verze $tag běží."
    rm -f "$BASE/failed"
    # keep the newest $KEEP releases (and always the running one)
    ls -1t "$BASE/releases" | tail -n +"$((KEEP + 1))" | while read -r old; do
      [[ "$old" != "$tag" ]] && rm -rf "${BASE:?}/releases/$old"
    done
    exit 0
  fi
  sleep 2
done

log "Verze $tag neodpovídá."
echo "$tag" > "$BASE/failed"
if [[ -n "$current" && -d "$BASE/releases/$current" ]]; then
  log "Vracím $current."
  switch_to "$current"
  restart_service
fi
exit 1
