#!/usr/bin/env bash
# Tries deploy/compose/backup.sh without Docker: a stand-in for docker answers its commands. Checks that a set
# appears only whole, that a failed or overlapping run changes nothing, that rotation keeps whole sets, and that
# "check" refuses a changed or mixed set.
#
# Usage: ci/backup-check.sh
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
mkdir -p "$work/bin" "$work/install" "$work/files/files"
cp "$root/deploy/compose/backup.sh" "$work/install/"
echo 'NEXUS_SECRET=example' > "$work/install/.env"
echo 'a file' > "$work/files/files/one"
real_date="$(command -v date)"

cat > "$work/bin/docker" <<EOF
#!/usr/bin/env bash
set -euo pipefail
case "\$*" in
  "compose exec -T database pg_dump"*) echo "dump \$(cat "$work/counter")" ;;
  "compose exec -T database pg_restore --list") cat > /dev/null; [ ! -e "$work/fail" ] ;;
  "compose cp nexus:/var/lib/nexus/files -") tar -cf - -C "$work/files" files ;;
  "compose ps --format"*) echo registry.example/meety-nexus:test ;;
  "inspect"*) echo 0123456789abcdef ;;
  *) echo "unexpected: docker \$*" >&2; exit 2 ;;
esac
EOF
# One second later on every run, so that many runs need no waiting.
cat > "$work/bin/date" <<EOF
#!/usr/bin/env bash
if [ "\$*" = "-u +%Y-%m-%d-%H%M%S" ]; then
  n=\$((\$(cat "$work/counter") + 1)); echo "\$n" > "$work/counter"
  "$real_date" -u -d "2026-12-22 03:20:00 UTC + \$n seconds" +%Y-%m-%d-%H%M%S
else
  "$real_date" "\$@"
fi
EOF
chmod +x "$work/bin/docker" "$work/bin/date"
echo 0 > "$work/counter"
export PATH="$work/bin:$PATH"
cd "$work/install"

ok() { echo "ok    $*"; }
bad() { echo "FAIL  $*" >&2; exit 1; }
tree() { (cd backups && find . -type f ! -name .lock -print0 | sort -z | xargs -0 sha256sum); }
sets() { find backups -mindepth 1 -maxdepth 1 -type d -name '20*' | sort; }

./backup.sh > /dev/null
first="$(sets)"
[ "$(echo "$first" | wc -l)" = 1 ] && ./backup.sh check "$first" | grep -q 'is whole: database, files' || bad "a first set"
grep -qx 'revision=0123456789abcdef' "$first/manifest" || bad "the manifest names the image"
ok "a set is made whole, with its manifest"

before="$(tree)"
touch "$work/fail"
if ./backup.sh 2> /dev/null; then bad "a failed run ends with an error"; fi
rm "$work/fail"
[ "$(tree)" = "$before" ] && [ -z "$(find backups -name '.*.partial')" ] || bad "a failed run changes nothing"
ok "a failed run leaves the sets as they were, and no partial one"

exec 8> backups/.lock
flock 8
if ./backup.sh 2> /dev/null; then bad "a second run at the same time ends with an error"; fi
flock --unlock 8
[ "$(tree)" = "$before" ] || bad "an overlapping run changes nothing"
ok "a run while another one runs does nothing"

for _ in $(seq 16); do ./backup.sh > /dev/null; done
mapfile -t all < <(sets | sort -r)
[ "${#all[@]}" = 14 ] || bad "14 sets are kept, not ${#all[@]}"
for i in "${!all[@]}"; do
  if [ "$i" -lt 3 ]; then
    ./backup.sh check "${all[$i]}" | grep -q 'database, files' || bad "the 3 newest keep their files"
  else
    ./backup.sh check "${all[$i]}" | grep -q 'without files' || bad "older sets keep database and .env: ${all[$i]}"
  fi
done
ok "rotation keeps 14 whole sets, the 3 newest with files"

cp -r "${all[0]}" "$work/changed"
echo changed >> "$work/changed/nexus.env"
if ./backup.sh check "$work/changed" > /dev/null 2>&1; then bad "a changed set is refused"; fi
cp -r "${all[0]}" "$work/mixed"
cp "${all[1]}/nexus.dump" "$work/mixed/nexus.dump"
if ./backup.sh check "$work/mixed" > /dev/null 2>&1; then bad "a mixed set is refused"; fi
rm "$work/changed/files.tar"
if ./backup.sh check "$work/changed" > /dev/null 2>&1; then bad "a set without its files is refused"; fi
ok "check refuses a changed set, a mixed set and missing files"
