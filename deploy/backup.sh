#!/bin/bash
# Dumps the leaderboard database (pg_dump's custom format) and keeps the last KEEP_DAYS days of dumps.
#   deploy/backup.sh [folder]        default folder: ~/backups/offbeat
# Nightly from cron, e.g.: 30 3 * * * /home/you/offbeat/deploy/backup.sh >> ~/backups/offbeat/backup.log 2>&1
# Restore: see docs/server.md.
set -euo pipefail
cd "$(dirname "$0")"

folder="${1:-$HOME/backups/offbeat}"
keep_days="${KEEP_DAYS:-14}"
mkdir -p "$folder"
chmod 700 "$folder"

file="$folder/offbeat-$(date +%Y%m%d-%H%M%S).dump"
# A failed dump leaves nothing behind.
trap 'rm -f "$file.partial"' EXIT
# Written to a temporary name first, so a failed dump never looks like a good one.
docker compose -f compose.yaml --env-file .env exec -T database pg_dump -U offbeat -d offbeat -Fc > "$file.partial"
mv "$file.partial" "$file"
chmod 600 "$file"

find "$folder" -name 'offbeat-*.dump' -mtime "+$keep_days" -delete
echo "$(date -Iseconds) backed up to $file ($(du -h "$file" | cut -f1))"
