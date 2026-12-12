#!/usr/bin/env bash
#   analyzer-state.sh pull       copy the bucket into an empty Data Root
#   analyzer-state.sh push       mirror the Data Root, deleting what retention
#                                pruned; only after a successful run
#   analyzer-state.sh push-new   upload new and changed files, delete nothing;
#                                after a failed run
set -euo pipefail

: "${BPP_DATA_ROOT:?}" "${BPP_ANALYZER_STATE_BUCKET:?}" "${BPP_ANALYZER_STATE_PREFIX:?}"
: "${CLOUDFLARE_ACCOUNT_ID:?}"
: "${AWS_ACCESS_KEY_ID:?}" "${AWS_SECRET_ACCESS_KEY:?}"

# R2 rejects the default CRC checksums newer AWS CLI releases send.
export AWS_REQUEST_CHECKSUM_CALCULATION=when_required
export AWS_RESPONSE_CHECKSUM_VALIDATION=when_required
export AWS_DEFAULT_REGION=auto

# The bucket holds other data (bundles/); --delete must stay inside the prefix.
case "$BPP_ANALYZER_STATE_PREFIX" in
  '' | /* | */ | *..*)
    echo "::error::BPP_ANALYZER_STATE_PREFIX must be a relative prefix without a trailing slash"
    exit 2
    ;;
esac
remote="s3://${BPP_ANALYZER_STATE_BUCKET}/${BPP_ANALYZER_STATE_PREFIX}/"
account_id=$(printf '%s' "$CLOUDFLARE_ACCOUNT_ID" | tr '[:upper:]' '[:lower:]')
common=(
  --endpoint-url "https://${account_id}.r2.cloudflarestorage.com"
  --only-show-errors
  --no-progress
  # DirectoryLock, durable.atomic_replace and FactStore staging names.
  --exclude '.lock*'
  --exclude '*.tmp-*'
  --exclude 'duckdb-tmp/*'
)

upload() {
  local attempt
  for attempt in 1 2 3; do
    if aws s3 sync "$BPP_DATA_ROOT" "$remote" "$@" "${common[@]}"; then
      return 0
    fi
    if (( attempt < 3 )); then
      echo "::warning::Analyzer state sync failed (attempt $attempt/3), retrying" >&2
      sleep "$((attempt * 5))"
    fi
  done
  return 1
}

case "${1:-}" in
  pull)
    mkdir -p "$BPP_DATA_ROOT"
    if [ -n "$(ls -A "$BPP_DATA_ROOT")" ]; then
      echo "::error::$BPP_DATA_ROOT must be empty before a pull"
      exit 1
    fi
    aws s3 sync "$remote" "$BPP_DATA_ROOT" "${common[@]}"
    # An interrupted upload can leave files without a commit. Intake needs
    # the local directory absent to rebuild that hour. Keep all commits for verify.
    for hour in "$BPP_DATA_ROOT"/facts/hourly/source_hour=*; do
      if [[ -d "$hour" && ! -f "$hour/_commit.json" ]]; then
        rm -r -- "$hour"
      fi
    done
    ;;
  push|push-new)
    # Each sync must finish before any record referencing its files is uploaded.
    parquet=(--exclude '*' --include 'facts/hourly/source_hour=*/*.parquet')
    commits=(--exclude '*' --include 'facts/hourly/source_hour=*/_commit.json')
    upload "${parquet[@]}"
    upload "${commits[@]}"
    if [[ "$1" == push ]]; then
      # Retire old seals before their commits, and commits before their data.
      upload --exclude 'facts/hourly/*' --delete
      upload "${commits[@]}" --delete
      upload "${parquet[@]}" --delete
    else
      upload --exclude 'facts/hourly/*'
    fi
    ;;
  *)
    echo "usage: analyzer-state.sh pull|push|push-new" >&2
    exit 2
    ;;
esac
