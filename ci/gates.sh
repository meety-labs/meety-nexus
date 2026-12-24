#!/usr/bin/env bash
# Quality gates: the same script runs locally and in CI.
#
# Usage: ci/gates.sh [all|dotnet|web] [branch] [repository-url]
#   dotnet  restore (locked), build, format check, tests, image pins, the backup script. Needs the .NET SDK and, for the tests,
#           Docker, or servers named by NEXUS_IT_POSTGRES and NEXUS_IT_MEETY
#   web     npm ci, format check, lint, import circles, type check, unit tests, production build,
#           boundaries of the client package, audit; type check
#           of the browser tests (ci/apphost-check.sh runs them)
set -euo pipefail

section="${1:-all}"
branch="${2:-}"
repository_url="${3:-}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

step() { printf '\n== %s\n' "$1"; }

run_dotnet() {
  cd "$root/src"
  local props=(-p:ContinuousIntegrationBuild=true)
  [ -n "$branch" ] && props+=("-p:SourceBranch=$branch")
  [ -n "$repository_url" ] && props+=("-p:RepositoryUrl=$repository_url")
  step "dotnet restore (locked)"; dotnet restore Meety.Nexus.slnx --locked-mode
  step "dotnet build";            dotnet build Meety.Nexus.slnx -c Release --no-restore "${props[@]}"
  step "dotnet format";           dotnet format Meety.Nexus.slnx --verify-no-changes --no-restore
  # Each integration test has a server and a database: more than 16 at once overload the one PostgreSQL.
  local threads; threads="$(nproc 2>/dev/null || echo 4)"; [ "$threads" -le 16 ] || threads=16
  step "dotnet test";             dotnet test --solution Meety.Nexus.slnx -c Release --no-build --timeout 10m --output Detailed --max-threads "$threads"
  # Tests, CI, the development stack and an installation run the same PostgreSQL, LiveKit and Meety.
  step "image pins agree"
  local image pins
  # Before a release of Meety, its branch image from the project registry (feature-*, fix-*) may stand in for it.
  for image in postgres livekit/livekit-server '(russlank|registry\.digixoil\.se)/meety'; do
    local tag='v?[0-9]+\.[0-9.]*[0-9]'
    case "$image" in *meety) tag='(v?[0-9]+\.[0-9.]*[0-9]|(feature|fix)-[a-z0-9-]+)' ;; esac
    # The AppHost writes image and tag as two values, its settings on two lines.
    pins="$(cat "$root"/.woodpecker/*.yaml "$root"/src/*/*.cs "$root/src/Meety.Nexus.AppHost/appsettings.json" "$root"/deploy/compose/compose*.yaml | tr -d '\r\n' \
      | grep -oE "$image(:|\", \"|\", *\"Tag\": \")$tag" | sed -E 's/", .*"/:/' | sort | uniq -c || true)"
    if [ "$(printf '%s\n' "$pins" | grep -c .)" -ne 1 ] || [ "$(printf '%s\n' "$pins" | awk '{print $1}')" -ne 4 ]; then
      printf 'expected the same image of %s in CI, tests, development stack and deploy/compose, found:\n%s\n' "$image" "$pins" >&2
      exit 1
    fi
    printf '%s\n' "$pins"
  done
  for image in mcr.microsoft.com/dotnet/sdk node; do
    pins="$(cat "$root"/.woodpecker/*.yaml "$root/Dockerfile" | grep -oE "[ =]$image:[0-9][^ ]*" | tr -d ' =' | sort -u)"
    [ "$(printf '%s\n' "$pins" | grep -c .)" -eq 1 ] || { printf 'expected the same image in CI and Dockerfile, found:\n%s\n' "$pins" >&2; exit 1; }
    printf '%s\n' "$pins"
  done
  step "backup script";           "$root/ci/backup-check.sh"
}

check_web_application() {
  printf '\n==== %s\n' "$1"
  cd "$root/src/$1"
  step "npm ci";     npm ci --no-audit
  step "format";     npm run format:check
  step "API types";  npm run api-types:check
  step "lint";       npm run lint
  step "circles";    node "$root/ci/import-cycles.mjs" src
  step "typecheck";  npm run typecheck
  step "unit tests"; npm test
  step "build";      npx vite build --outDir dist
  if [ -f scripts/pack-client.mjs ]; then
    step "client package"; node scripts/pack-client.mjs --check
  fi
  step "npm audit";  npm audit --omit=dev --audit-level=high
}

run_web() {
  check_web_application Meety.Nexus.Web
  check_web_application Meety.Nexus.Admin
  cd "$root/src/Meety.Nexus.E2E"
  step "browser tests: npm ci";    npm ci --no-audit
  step "browser tests: typecheck"; npm run typecheck
}

case "$section" in
  all)    run_dotnet; run_web ;;
  dotnet) run_dotnet ;;
  web)    run_web ;;
  *)      echo "unknown section: $section (all|dotnet|web)" >&2; exit 2 ;;
esac

step "gates passed ($section)"
