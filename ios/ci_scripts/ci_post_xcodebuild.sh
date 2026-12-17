#!/bin/sh
# Xcode Cloud: upload the archive's dSYMs to Sentry so iOS crashes are symbolicated.
set -eu

if [ "${CI_XCODEBUILD_ACTION:-}" != "archive" ] || [ "${CI_XCODEBUILD_EXIT_CODE:-1}" != "0" ]; then
  echo "No archive in this action; skipping dSYM upload."
  exit 0
fi

if [ -z "${SENTRY_AUTH_TOKEN:-}" ]; then
  echo "SENTRY_AUTH_TOKEN is not set; skipping dSYM upload."
  exit 0
fi

if [ ! -d "${CI_ARCHIVE_PATH:-}/dSYMs" ] ||
   [ -z "$(find "$CI_ARCHIVE_PATH/dSYMs" -type d -name '*.dSYM' -print -quit)" ]; then
  echo "Archive dSYMs not found; cannot upload symbols." >&2
  exit 1
fi

if ! command -v sentry-cli >/dev/null 2>&1; then
  export INSTALL_DIR="$CI_DERIVED_DATA_PATH/sentry-cli"
  export SENTRY_CLI_VERSION=3.8.2
  mkdir -p "$INSTALL_DIR"
  curl -sSfL https://sentry.io/get-cli/ -o "$INSTALL_DIR/install.sh"
  sh "$INSTALL_DIR/install.sh"
  PATH="$INSTALL_DIR:$PATH"
fi

sentry-cli debug-files upload --type dsym --wait \
  --org refractored-llc --project theaterlog-ios \
  "$CI_ARCHIVE_PATH/dSYMs"
echo "Uploaded dSYMs to Sentry."
