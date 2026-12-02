#!/usr/bin/env bash
# Installs the latest GitHub release of the Meteo server (or the given tag) and restarts the service.
#
#   meteo-update.sh            – latest release, does nothing when it is already installed
#   meteo-update.sh v1.2.0     – a specific version (also for going back to an older one)
#
# Layout:  $METEO_HOME/releases/<tag>/   unpacked releases (the last $METEO_KEEP are kept)
#          $METEO_HOME/current           symlink to the running one
#          $METEO_HOME/tmp/              downloads – on the same disk as the releases (the system disk may be small)
# After the switch it waits until the server answers; if it does not, it switches back and restarts the old version.
# Needs: curl, jq, tar, sha256sum, systemctl. For a private repository set GITHUB_TOKEN (read access to the repository).
set -euo pipefail

REPO="${METEO_REPO:-tejnora/meteo}"
BASE="${METEO_HOME:-/opt/meteo}"
SERVICE="${METEO_SERVICE:-meteo}"
KEEP="${METEO_KEEP:-3}"
HEALTH_URL="${METEO_HEALTH_URL:-http://127.0.0.1:5180/api/forecast}"
SUFFIX="linux-arm64.tar.gz"

log() { echo "$(date '+%F %T') $*"; }

auth=()
[[ -n "${GITHUB_TOKEN:-}" ]] && auth=(-H "Authorization: Bearer ${GITHUB_TOKEN}")

api() { curl -fsSL "${auth[@]}" -H "Accept: application/vnd.github+json" "https://api.github.com/repos/${REPO}/$1"; }

# assets are downloaded through the API (works for public and private repositories)
download() { curl -fsSL "${auth[@]}" -H "Accept: application/octet-stream" -o "$2" "$1"; }

if [[ $# -ge 1 ]]; then release=$(api "releases/tags/$1"); else release=$(api "releases/latest"); fi
tag=$(jq -r '.tag_name' <<<"$release")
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

archive_url=$(jq -r --arg s "$SUFFIX" '.assets[] | select(.name | endswith($s)) | .url' <<<"$release")
sum_url=$(jq -r --arg s "$SUFFIX.sha256" '.assets[] | select(.name | endswith($s)) | .url' <<<"$release")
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
systemctl restart "$SERVICE"

for _ in $(seq 1 60); do
  if curl -fsS -o /dev/null "$HEALTH_URL"; then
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
  systemctl restart "$SERVICE"
fi
exit 1
