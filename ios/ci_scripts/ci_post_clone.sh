#!/bin/sh
# Xcode Cloud: write the Sentry DSN from the SENTRY_DSN environment variable into Info.plist.
set -eu

if [ -z "${SENTRY_DSN:-}" ]; then
  echo "SENTRY_DSN is not set; building without Sentry."
  exit 0
fi

case "$SENTRY_DSN" in
  https://*) ;;
  *) echo "SENTRY_DSN must be an https DSN." >&2; exit 1 ;;
esac

plutil -replace SENTRY_DSN -string "$SENTRY_DSN" "$CI_PRIMARY_REPOSITORY_PATH/ios/TheaterLog-Info.plist"
echo "Configured Sentry DSN for this build."