#!/usr/bin/env bash
# Saves the database of this installation, the files of messages and its .env to backups/, and keeps the
# last 14 of the database and .env and the last 3 of the files, which can be large. Nexus goes on meanwhile. Ends with an error and leaves the older ones alone if something fails. The folder
# contains secrets and everybody's names: copy it to another machine, to a safe place.
#
# Usage: ./backup.sh            by hand, or every night with cron (doc/operations.md)
# Only for the database in compose.database.yaml. Back up a PostgreSQL of your own with its own tools.
set -euo pipefail
umask 077
cd "$(dirname "${BASH_SOURCE[0]}")"
mkdir -p backups
now="$(date +%Y-%m-%d-%H%M)"
docker compose exec -T database pg_dump -U nexus -Fc nexus > "backups/$now.partial"
docker compose exec -T database pg_restore --list < "backups/$now.partial" > /dev/null # Can be read?
mv "backups/$now.partial" "backups/$now.dump"
# After the database: a file uploaded meanwhile has no row there, and is not needed.
docker compose cp nexus:/var/lib/nexus/files - > "backups/$now.files.partial"
mv "backups/$now.files.partial" "backups/$now.files.tar"
cp .env "backups/$now.env"
for kind in dump env; do
  find backups -maxdepth 1 -name "20*.$kind" | sort -r | tail -n +15 | while read -r old; do unlink "$old"; done
done
find backups -maxdepth 1 -name "20*.files.tar" | sort -r | tail -n +4 | while read -r old; do unlink "$old"; done
echo "$(date -Is) backups/$now.dump"
