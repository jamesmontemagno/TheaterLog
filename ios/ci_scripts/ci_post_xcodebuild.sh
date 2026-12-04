#!/bin/sh
# Xcode Cloud: upload the archive's dSYMs to Sentry so iOS crashes are symbolicated.
set -eu

if [ -z "${CI_ARCHIVE_PATH:-}" ]; then
  echo "No archive in this action; skipping dSYM upload."
  exit 0
fi

if [ -z "${SENTRY_AUTH_TOKEN:-}" ]; then
  echo "SENTRY_AUTH_TOKEN is not set; skipping dSYM upload."
  exit 0
fi

if ! command -v sentry-cli >/dev/null 2>&1; then
  export INSTALL_DIR="$CI_DERIVED_DATA_PATH/sentry-cli"
  mkdir -p "$INSTALL_DIR"
  curl -sSfL https://sentry.io/get-cli/ | bash
  PATH="$INSTALL_DIR:$PATH"
fi

sentry-cli debug-files upload --include-sources \
  --org refractored-llc --project theaterlog-ios \
  "$CI_ARCHIVE_PATH"
echo "Uploaded dSYMs to Sentry."
