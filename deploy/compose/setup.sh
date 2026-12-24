#!/usr/bin/env bash
# Writes .env from a preset: fills in your domain, generates the secrets, and looks up the address of
# this computer for a local installation. Changes nothing else and never replaces an existing .env.
#
# Usage: ./setup.sh local
#        ./setup.sh complete <domain>           a server that has nothing yet
#        ./setup.sh existing-meety <domain>     a server with Meety and a reverse proxy
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"

preset="presets/${1:-}.env.example"
domain="${2:-}"
if [ -z "${1:-}" ] || [ ! -f "$preset" ] || { [ "$1" != local ] && [ -z "$domain" ]; }; then
  sed -n 's/^# \{0,1\}//; 5,7p' "${BASH_SOURCE[0]}" >&2
  exit 2
fi
[ ! -e .env ] || { echo ".env exists already. Edit it, or move it away first." >&2; exit 1; }

# The address with which this computer reaches others.
own_address() {
  if grep -qi microsoft /proc/version 2>/dev/null && command -v powershell.exe >/dev/null; then
    powershell.exe -NoProfile -Command "(Get-NetIPConfiguration | Where-Object { \$_.IPv4DefaultGateway -and \$_.NetAdapter.Status -eq 'Up' } | Select-Object -First 1).IPv4Address.IPAddress" 2>/dev/null | tr -d '\r'
  elif [ "$(uname -s)" = Darwin ]; then
    ipconfig getifaddr "$(route -n get default | awk '/interface:/ {print $2}')"
  else
    ip -4 route get 1.1.1.1 | awk '{for (i = 1; i < NF; i++) if ($i == "src") {print $(i + 1); exit}}'
  fi
}

umask 077
text="$(cat "$preset")"
[ -z "$domain" ] || text="${text//example.com/$domain}"
fill() { if grep -q "^$1=\$" <<<"$text"; then text="$(sed "s|^$1=\$|$1=$2|" <<<"$text")"; fi; }
secret() { od -An -N32 -tx1 /dev/urandom | tr -d ' \n'; }

fill NEXUS_DATABASE_PASSWORD "$(secret)"
fill MEETY_LIVEKIT_API_SECRET "$(secret)"
fill MEETY_CREATION_CODE "$(secret | cut -c1-12)"
fill MEETY_SCHEDULING_SIGNING_SECRET "$(head -c32 /dev/urandom | base64)"
if [ "$1" != existing-meety ]; then fill NEXUS_MEETY_API_KEY "$(secret)"; fill NEXUS_MEETY_NOTIFICATION_SECRET "$(secret)"; fi
if [ "$1" = local ]; then fill MEETY_RTC_NODE_IP "$(own_address || true)"; fi
printf '%s\n' "$text" > .env

echo "Wrote $PWD/.env. It contains secrets: keep a copy in a safe place."
for name in NEXUS_MEETY_API_KEY $([ "$1" != local ] || echo MEETY_RTC_NODE_IP); do
  if grep -q "^$name=\$" .env; then echo "Still empty: $name"; fi
done
echo "Next: look through .env, then  docker compose up -d --wait  and  ./verify.sh"
