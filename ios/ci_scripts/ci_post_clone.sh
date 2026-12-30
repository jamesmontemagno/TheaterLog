#!/bin/sh
# Xcode Cloud: write the backend URL and Sentry DSN from workflow environment variables into Info.plist.
set -eu

PLIST="$CI_PRIMARY_REPOSITORY_PATH/ios/TheaterLog-Info.plist"

if [ -n "${THEATERLOG_API_URL:-}" ]; then
  case "$THEATERLOG_API_URL" in
    https://*/api/v1) ;;
    *) echo "THEATERLOG_API_URL must be an https URL ending in /api/v1." >&2; exit 1 ;;
  esac
  plutil -replace THEATERLOG_API_URL -string "$THEATERLOG_API_URL" "$PLIST"
  echo "Configured backend URL for this build."
elif [ "${CI_XCODEBUILD_ACTION:-}" = "archive" ]; then
  echo "THEATERLOG_API_URL is not set; archives need the backend URL." >&2
  exit 1
else
  echo "THEATERLOG_API_URL is not set; building without a backend URL."
fi

if [ -z "${SENTRY_DSN:-}" ]; then
  echo "SENTRY_DSN is not set; building without Sentry."
  exit 0
fi

case "$SENTRY_DSN" in
  https://*) ;;
  *) echo "SENTRY_DSN must be an https DSN." >&2; exit 1 ;;
esac

plutil -replace SENTRY_DSN -string "$SENTRY_DSN" "$PLIST"
echo "Configured Sentry DSN for this build."
