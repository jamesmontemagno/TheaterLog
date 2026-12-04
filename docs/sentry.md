# Sentry

The Sentry organization has separate projects for the Azure Functions backend, the native iOS app, and the MAUI app: `theaterlog-server`, `theaterlog-ios`, and `theaterlog-maui`.

The SDKs are opt-in until a DSN is configured. Do not commit DSNs or authentication tokens:

- **Backend:** set `SENTRY_DSN` as an environment variable locally or as an Azure Function App setting.
- **MAUI:** set `SENTRY_DSN` in the build environment. MSBuild includes it as `TheaterLogSentryDsn` metadata in the app.
- **iOS:** pass `SENTRY_DSN` as an Xcode build setting so it is written to the app's `Info.plist`, for example `xcodebuild ... SENTRY_DSN="$SENTRY_DSN"`.

Sentry is configured for errors, tracing, metrics, and logs with default PII disabled. Exception messages and stack traces are sent with error events and may still contain application data. Session replay, screenshots, and user identification are off because the apps display private diary and group content. Do not enable those features until their data is scrubbed and reviewed.

Tracing samples every request (`TracesSampleRate = 1.0`); lower it once traffic grows. API paths can contain identifiers, so automatic HTTP instrumentation stays off and spans, metrics, and logs use identifier-free names only:

- **Backend:** `RequestTrace` (`backend/TheaterLog.Api/SentryTelemetry.cs`) starts one `http.server` transaction per request named by the safe operation (for example `groups.feed.get`), continues the client's `sentry-trace` header, wraps TMDB calls in `http.client` spans without their paths (search text is user input), and emits `theaterlog.api.request` and `theaterlog.api.duration` metrics plus one structured log per request. Only TheaterLog's own `ILogger` categories and framework warnings become Sentry logs.
- **MAUI and iOS:** `SentryHttpTelemetry` (`maui/TheaterLog.App/Services/SentryHttpTelemetry.cs`) and `SentryTransport` (`ios/App/TheaterLogApp.swift`) trace each API call as a route template such as `GET /api/v1/groups/*/feed`, send the `sentry-trace` header to the API only, and emit `theaterlog.client.request` and `theaterlog.client.duration` metrics plus a structured log. Unknown path segments are always replaced with `*`; query strings and bodies are never recorded.

The backend's Deploy Azure workflow reads `SENTRY_DSN` from the GitHub `production` environment secret and provisions it as an Azure Function App setting. It sets `SENTRY_ENVIRONMENT=production` and `SENTRY_RELEASE` to the deployed commit SHA. Server-side HTTP failures (500 and above) are logged with their exceptions for Sentry capture; expected client errors are not reported.

For iOS, read the DSN from the `theaterlog-ios` project's Client Keys settings and pass it to the build with `SENTRY_DSN=<dsn>`; merely setting a shell variable does not override the empty Xcode build setting. In Xcode Cloud, add a `SENTRY_DSN` environment variable to the workflow instead; `ios/ci_scripts/ci_post_clone.sh` writes it into `Info.plist`. For MAUI, use the `theaterlog-maui` DSN in the build environment; the Android release workflow reads it from the `SENTRY_MAUI_DSN` repository secret. SDK initialization is skipped in iOS demo and isolated test runs.

iOS uses the prebuilt `Sentry` product, which bundles the SDK's privacy manifest. Automatic network tracking, network breadcrumbs, and failed-request capture are disabled so API URLs and query values are not attached to events or spans.

Commit `ios/TheaterLog.xcodeproj/project.xcworkspace/xcshareddata/swiftpm/Package.resolved` when changing Swift package dependencies. Xcode Cloud requires this lockfile, and GitHub's iOS build, archive, and test commands use `-onlyUsePackageVersionsFromResolvedFile` to enforce the same pinned resolution.

Release builds upload debug symbols when a build-only `SENTRY_AUTH_TOKEN` (a Sentry organization token with `org:ci` access) is available; it is never committed or embedded in an app. In Xcode Cloud, add it as a secret `SENTRY_AUTH_TOKEN` environment variable; `ios/ci_scripts/ci_post_xcodebuild.sh` uploads the archive's dSYMs to `theaterlog-ios`. The Android release workflow passes the `SENTRY_AUTH_TOKEN` repository secret to `dotnet publish`, and `TheaterLog.App.csproj` then uploads the Release PDBs to `theaterlog-maui`. Without the token, both builds skip the upload. No production test-error endpoint is included.

Temporary demo events: each platform reports one handled, non-crashing error and one warning so the Sentry projects have events to triage. The backend reports a missing `X-Client-Build` warning and logs a `FormatException` on `GET /me`; the iOS and MAUI apps report a missing-sync-timestamp warning and capture a parse error at launch when Sentry is enabled. Remove the `ReportDemoError`/`reportDemoError` helpers in `backend/TheaterLog.Api/Api.cs`, `maui/TheaterLog.App/App.cs`, and `ios/App/TheaterLogApp.swift` after the demo.
