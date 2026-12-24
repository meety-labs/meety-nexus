#!/usr/bin/env bash
# Check of the container image and of deploy/compose, following the documentation: a new installation
# on this computer, a call in real browsers, backup and restore, the steps after an incident, and a
# database on another server. Removes everything again. Run it after changing the Dockerfile or
# deploy/compose, and before a release. Needs Docker with Compose, curl, python3 and Node.js; not part
# of CI, whose steps have no Docker.
#
# Usage: ci/image-check.sh
#        ci/image-check.sh pictures    only takes the pictures in doc/images from a new installation
#   NEXUS_IMAGE, NEXUS_VERSION     check this image instead of building one
#   NEXUS_CHECK_BROWSER            see ci/browser-tests.sh; "none" leaves the browsers out
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
status=0
expect() { if [ "$2" = "$3" ]; then echo "ok    $1 ($3)"; else echo "FAIL  $1: expected $2, got $3"; status=1; fi; }
step() { printf '\n==== %s\n' "$1"; }

if [ -z "${NEXUS_VERSION:-}" ]; then
  step "build the image"
  export NEXUS_IMAGE=meety-nexus NEXUS_VERSION=check
  docker build -q -t "$NEXUS_IMAGE:$NEXUS_VERSION" --build-arg SOURCE_REVISION_ID="$(git -C "$root" rev-parse HEAD)" "$root" 2>/dev/null
fi

# A copy, so that an installation in the working tree stays as it is.
work="$(mktemp -d)"
cp -r "$root/deploy/compose/." "$work" && rm -f "$work/.env"
cd "$work"
trap 'cd "$work" && docker compose down -v --remove-orphans >/dev/null 2>&1; rm -rf "$work"' EXIT
start() { docker compose up -d --wait >/dev/null 2>&1 || { docker compose ps; docker compose logs --tail 20 nexus; exit 1; }; }
nexus() { ./nexus "$@"; }

step "a new installation"
./setup.sh local
sed -i 's/^COMPOSE_PROJECT_NAME=.*/COMPOSE_PROJECT_NAME=meety-nexus-check/' .env
# The pictures show everything that can be switched on. No mail and no wake is sent for them.
if [ "${1:-}" = pictures ]; then
  printf '%s\n' NEXUS_SMTP_HOST=mail.example.com NEXUS_SMTP_FROM=nexus@example.com NEXUS_EMAIL_SIGN_IN=true NEXUS_GRAVATAR=true \
    NEXUS_WEB_PUSH=true NEXUS_WEB_PUSH_SUBJECT=mailto:nexus@example.com \
    "NEXUS_WEB_PUSH_PRIVATE_KEY=$(openssl ecparam -name prime256v1 -genkey -noout | openssl pkcs8 -topk8 -nocrypt -outform DER | base64 | tr -d '\n')" >>.env
fi
start
./verify.sh || status=1

if [ "${1:-}" = pictures ]; then
  step "pictures"
  codes=()
  for person in "alice:Alice Berg" "bob:Bob Lindqvist" "carla:Carla Rossi" "david:David Kim" "emma:Emma Novak"; do
    nexus user create "${person%%:*}" --name "${person#*:}" --email "${person%%:*}@example.com" >/dev/null
    [ "${person%%:*}" = emma ] || codes+=("$(nexus code create "${person%%:*}" | sed -nE 's/^Code for .*: (.*)$/\1/p')")
  done
  export NEXUS_E2E_URL=http://127.0.0.1:8090 NEXUS_E2E_PICTURE_CODES="${codes[*]}" NEXUS_E2E_PICTURES=/pictures
  NEXUS_E2E_ADMIN_LINK="$(nexus admin create operator | sed -nE 's/.*(http[^ ]+#setup=[^ ]+).*/\1/p')"
  export NEXUS_E2E_ADMIN_LINK
  cd "$root/src/Meety.Nexus.E2E" && npm ci --no-audit >/dev/null
  playwright="$(sed -nE 's/.*"@playwright\/test": "([^"]+)".*/\1/p' package.json)"
  docker run --rm --network host --ipc host --user "$(id -u):$(id -g)" -e HOME=/tmp -e TZ=Europe/Stockholm \
    $(compgen -e | sed -n 's/^NEXUS_E2E_/-e &/p') -v "$PWD:/work:ro" -v "$root/doc/images:/pictures" -w /work \
    "mcr.microsoft.com/playwright:v$playwright-noble" node_modules/.bin/playwright test --config pictures/playwright.config.ts --output /tmp/results
  exit
fi

if [ "${NEXUS_CHECK_BROWSER:-}" != none ]; then
  step "browsers"
  . "$root/ci/browser-tests.sh"
  browser_tests http://127.0.0.1:8090 http://127.0.0.1:8091 http://127.0.0.1:8080 || status=1
fi

step "backup and restore (doc/operations.md)"
api() { curl -s -o /dev/null -w '%{http_code}' "http://127.0.0.1:8090/api/v1/$1" -H "Authorization: Bearer $2"; }
device_of() {
  nexus user create "$1" >/dev/null
  # The browsers have just used up the attempts of this address: --retry waits as long as the server says,
  # and --fail leaves out the refusal.
  curl -s --fail --retry 5 http://127.0.0.1:8090/api/v1/devices -H 'Content-Type: application/json' \
    -d "{\"code\":\"$(nexus code create "$1" | sed -nE 's/^Code for .*: (.*)$/\1/p')\",\"deviceName\":\"check\"}" \
    | python3 -c 'import json,sys; print(json.load(sys.stdin)["token"])'
}
before="$(device_of before-backup)"
./backup.sh
after="$(device_of after-backup)"
nexus user delete before-backup --yes >/dev/null
expect "deleted after the backup" 401 "$(api me "$before")"
set="$(find backups -mindepth 1 -maxdepth 1 -type d -name '20*')"
./backup.sh check "$set" >/dev/null
docker compose exec -T database createdb -U nexus nexus_restored
docker compose exec -T database pg_restore -U nexus -d nexus_restored --exit-on-error < "$set/nexus.dump"
meety() { curl -s -b meety-jar -c meety-jar -o "${out:-/dev/null}" -w '%{http_code}' -H 'Origin: http://127.0.0.1:8080' -H 'Content-Type: application/json' "http://127.0.0.1:8080/api/$1" "${@:2}"; }
meety identity -X PUT -d '{"displayName":"Check"}' >/dev/null
out=meeting meety conferences -X POST -d '{}' >/dev/null
running="$(python3 -c 'import json; print(json.load(open("meeting"))["key"])')"
docker compose stop nexus 2>/dev/null
expect "without Nexus: a meeting goes on in Meety" 200 "$(meety "conferences/$running/join" -X POST)"
expect "without Nexus: a meeting begins in Meety" 201 "$(meety conferences -X POST -d '{}')"
docker compose exec -T database psql -q -U nexus -d postgres \
  -c 'ALTER DATABASE nexus RENAME TO nexus_before_restore' -c 'ALTER DATABASE nexus_restored RENAME TO nexus'
start
expect "signed in as at the time of the backup" 200 "$(api me "$before")"
expect "what came after the backup is gone" 401 "$(api me "$after")"
nexus cleanup --yes

step "the example client (doc/client-api.md)"
example() { NEXUS_URL=http://127.0.0.1:8090 NEXUS_TOKEN="$1" timeout 60 python3 "$root/doc/api/example-client.py" "${@:2}"; }
nexus user create example >/dev/null
recipient="$(example "" sign-in "$(nexus code create example | sed -nE 's/^Code for .*: (.*)$/\1/p')")"
example "$recipient" listen > listen.txt &
caller_link="$(example "$before" call example | tail -1)"
wait $! || true
# Each side gets a link of its own to the same meeting.
if [[ "$caller_link" == http://127.0.0.1:8080/join#* && "$(tail -1 listen.txt)" == http://127.0.0.1:8080/join#* ]]; then echo "ok    both get a link"; else echo "FAIL  no link for both"; echo "$caller_link"; cat listen.txt; status=1; fi

step "after an incident (doc/operations.md)"
code="$(nexus code create before-backup | sed -nE 's/^Code for .*: (.*)$/\1/p')"
setup="$(nexus admin create incident | sed -nE 's/.*#setup=([^ ]+).*/\1/p')"
admin() { curl -s -b jar -c jar -o /dev/null -w '%{http_code}' "http://127.0.0.1:8091/admin/v1/$1" -H 'Origin: http://127.0.0.1:8091' "${@:2}"; }
keys() { docker compose exec -T database psql -At -U nexus -d nexus -c 'SELECT md5(k::text) FROM data_protection_keys k'; }
password='{"name":"incident","password":"only for this check"}'
expect "administrator signed in" 201 "$(admin setup -H 'Content-Type: application/json' -d "{\"code\":\"$setup\",\"password\":\"only for this check\"}")"
old_key="$(keys)"
nexus revoke-all --yes
nexus keys renew --yes
nexus admin reset incident >/dev/null
expect "old sign-in refused" 401 "$(api me "$before")"
expect "old code refused" 400 "$(curl -s -o /dev/null -w '%{http_code}' http://127.0.0.1:8090/api/v1/devices -H 'Content-Type: application/json' -d "{\"code\":\"$code\",\"deviceName\":\"check\"}")"
expect "old password refused" 400 "$(admin session -H 'Content-Type: application/json' -d "$password")"
./verify.sh | tail -1
# Only push registrations use a key, and this installation has no push.
if [ -z "$old_key" ]; then echo "SKIP  no key to renew"
elif [ -z "$(comm -12 <(sort <<<"$old_key") <(keys | sort))" ]; then echo "ok    the old keys are gone"
else echo "FAIL  an old key is still there"; status=1; fi

step "a second server on the same database stops"
code=0; docker compose run --rm --no-deps -T nexus >/dev/null 2>&1 || code=$?
expect "exit code" 4 "$code"

step "a database on another server, with TLS"
docker compose down -v --remove-orphans >/dev/null 2>&1
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=database.example -addext subjectAltName=DNS:database.example \
  -keyout server.key -out server.crt 2>/dev/null
chmod 644 server.key server.crt
cat > elsewhere.yaml <<'Y'
services:
  nexus:
    volumes: ["./server.crt:/etc/nexus/database-ca.crt:ro"]
  elsewhere:
    image: postgres:18.7
    environment: { POSTGRES_USER: nexus, POSTGRES_DB: nexus, POSTGRES_PASSWORD: elsewhere }
    volumes: ["./server.crt:/server.crt:ro", "./server.key:/server.key:ro"]
    networks: { edge: { aliases: [database.example, wrong-name.example] } }
    entrypoint: ["bash", "-c", "install -o postgres -m 600 /server.key /tmp/key && exec docker-entrypoint.sh postgres -c ssl=on -c ssl_cert_file=/server.crt -c ssl_key_file=/tmp/key"]
    healthcheck: { test: ["CMD", "pg_isready", "-h", "127.0.0.1", "-U", "nexus"], interval: 2s, retries: 30 }
Y
sed -i 's/^COMPOSE_FILE=.*/COMPOSE_FILE=compose.yaml:compose.meety.yaml:elsewhere.yaml/; /^NEXUS_DATABASE_PASSWORD=/d' .env
connection='Host=database.example;Database=nexus;Username=nexus;Password=elsewhere;SSL Mode=VerifyFull;Root Certificate=/etc/nexus/database-ca.crt'
echo "NEXUS_DATABASE_CONNECTION=$connection" >> .env
docker compose up -d --wait elsewhere >/dev/null 2>&1
start
./verify.sh | tail -1
expect "encrypted connections" t "$(docker compose exec -T elsewhere psql -At -U nexus -c "SELECT bool_and(ssl) AND count(*) > 0 FROM pg_stat_ssl s JOIN pg_stat_activity a USING (pid) WHERE application_name LIKE 'meety-nexus%'")"
code=0; docker compose stop nexus >/dev/null 2>&1
# At its start the server tries the database for a minute, also when the certificate is refused;
# starting the container comes on top.
began=$SECONDS
timeout 180 docker compose run --rm --no-deps -T -e "Nexus__Database__ConnectionString=${connection/database.example/wrong-name.example}" nexus >/dev/null 2>&1 || code=$?
echo "      stopped after $((SECONDS - began)) s"
expect "a certificate for another name is refused, exit code" 3 "$code"

[ "$status" = 0 ] && printf '\n==== everything passed\n'
exit "$status"
