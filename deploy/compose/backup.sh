#!/usr/bin/env bash
# Saves the database of this installation, the files of messages and its .env as one set in backups/<time>/, while
# Nexus goes on. A set appears only when it is complete and checked: a run that fails or is cut off leaves the sets
# before it as they were. Keeps the last 14 sets; the 3 newest keep their files, older ones only database and .env.
# The folder contains secrets and everybody's names: copy it to another machine, to a safe place.
#
# Usage: ./backup.sh                 make a set: by hand, and every night with cron (doc/operations.md)
#        ./backup.sh check <set>     before a restore: is the set whole and unchanged?
# Only for the database in compose.database.yaml. Back up a PostgreSQL of your own with its own tools.
set -euo pipefail
umask 077
cd "$(dirname "${BASH_SOURCE[0]}")"
keep=14
keep_files=3

fail() { echo "$*" >&2; exit 1; }

# Exit code 0 if the set is whole: every part listed in its manifest is there with its checksum. Without files.tar
# it is a set of the database only; it says so.
check() {
  local set="${1%/}"
  if [ ! -f "$set/manifest" ] || [ ! -f "$set/SHA256SUMS" ]; then
    fail "$set is not a set of backup.sh: no manifest."
  fi
  local name
  while read -r _ name; do
    if [ ! -f "$set/$name" ]; then
      [ "$name" = files.tar ] && grep -qx 'files=removed' "$set/manifest" && continue
      fail "$set is incomplete: $name is missing."
    fi
  done < "$set/SHA256SUMS"
  (cd "$set" && sha256sum --check --quiet --ignore-missing SHA256SUMS) || fail "$set was changed since it was made: do not restore it."
  if [ -f "$set/files.tar" ]; then
    echo "$set is whole: database, files and .env of $(sed -n 's/^created=//p' "$set/manifest")."
  else
    echo "$set is whole, without files: database and .env of $(sed -n 's/^created=//p' "$set/manifest")."
  fi
}

if [ "${1:-}" = check ]; then
  [ $# -eq 2 ] || fail "Usage: ./backup.sh check backups/<set>"
  check "$2"
  exit 0
fi
[ $# -eq 0 ] || fail "Usage: ./backup.sh, or ./backup.sh check backups/<set>"

mkdir -p backups
exec 9> backups/.lock
flock --nonblock 9 || fail "Another backup is running; this one does nothing."

now="$(date -u +%Y-%m-%d-%H%M%S)"
set="backups/$now"
staging="backups/.$now.partial"
if [ -e "$set" ] || [ -e "$staging" ]; then
  fail "$set exists already; try again in a second."
fi
mkdir "$staging"
trap 'rm -rf -- "$staging"' EXIT

docker compose exec -T database pg_dump -U nexus -Fc nexus > "$staging/nexus.dump"
docker compose exec -T database pg_restore --list < "$staging/nexus.dump" > /dev/null # Can be read?
# After the database: a file uploaded meanwhile has no row there, and is not needed.
docker compose cp nexus:/var/lib/nexus/files - > "$staging/files.tar"
tar -tf "$staging/files.tar" > /dev/null
cp .env "$staging/nexus.env"

image="$(docker compose ps --format '{{.Image}}' nexus)"
revision="$(docker inspect --format '{{index .Config.Labels "org.opencontainers.image.revision"}}' "$image" 2>/dev/null || true)"
(cd "$staging" && sha256sum nexus.dump files.tar nexus.env > SHA256SUMS)
{
  echo "created=$(date -u -Iseconds)"
  echo "image=$image"
  echo "revision=${revision:-unknown}"
  echo "files=kept"
  (cd "$staging" && stat --format 'size %n=%s' nexus.dump files.tar nexus.env)
} > "$staging/manifest"
check "$staging" > /dev/null

mv -T "$staging" "$set"
trap - EXIT

# Only complete sets count: a folder without a manifest is not one, and stays.
mapfile -t sets < <(find backups -mindepth 1 -maxdepth 1 -type d -name '20*' -exec test -f '{}/manifest' ';' -print | sort -r)
for old in "${sets[@]:$keep}"; do
  rm -rf -- "$old"
done
for older in "${sets[@]:$keep_files:$((keep - keep_files))}"; do
  if [ -f "$older/files.tar" ]; then
    sed -i 's/^files=kept$/files=removed/' "$older/manifest"
    unlink "$older/files.tar"
  fi
done
echo "$(date -Is) $set"
