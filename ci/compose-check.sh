#!/bin/sh
# Checks deploy/compose without starting anything: every preset gives a complete configuration, the
# defaults are safe, and every variable is documented. Runs in CI in the image docker:cli.
#
# Usage: sh ci/compose-check.sh
set -eu

root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root/deploy/compose"
failed=0
ok() { echo "ok    $1"; }
fail() { echo "FAIL  $1"; failed=1; }

# The configuration of a preset whose secrets are set. The environment wins over the file.
rendered() {
  value=placeholder-0123456789-0123456789-0123
  NEXUS_DATABASE_PASSWORD="$value" NEXUS_MEETY_API_KEY="$value" NEXUS_MEETY_NOTIFICATION_SECRET="$value" MEETY_LIVEKIT_API_SECRET="$value" \
    docker compose --env-file "$1" config
}

for preset in presets/*.env.example; do
  name="$(basename "$preset" .env.example)"
  if docker compose --env-file "$preset" config -q 2>/dev/null; then fail "$name: starts without its secrets"; else ok "$name: asks for its secrets"; fi
  if ! configuration="$(rendered "$preset")"; then fail "$name: is not complete"; continue; fi
  ok "$name: is complete"

  # A published port without this line is open to everybody.
  inside="$(echo "$configuration" | grep -B3 -E 'target: (8090|8091)$' | grep -c 'host_ip: 127.0.0.1' || true)"
  if [ "$inside" = 2 ]; then ok "$name: Nexus and its administration are open to this machine only"; else fail "$name: a port of Nexus is open to everybody"; fi
  if echo "$configuration" | grep -q 'target: 5432'; then fail "$name: the database has a published port"; else ok "$name: the database has no published port"; fi
  if echo "$configuration" | grep -q 'docker.sock'; then socket=yes; else socket=no; fi
  if [ "$name" = complete ]; then expected=yes; else expected=no; fi
  if [ "$socket" = "$expected" ]; then ok "$name: access to Docker: $socket"; else fail "$name: access to Docker: $socket"; fi
done

for variable in $(cat compose*.yaml | grep -oE '\$\{[A-Z_]+' | tr -d '${' | sort -u); do
  grep -q "\`$variable\`" "$root/doc/configuration.md" || fail "doc/configuration.md does not explain $variable"
done

exit "$failed"
