# TheaterLog

A private, account-free movie diary for small friend groups. Native **iOS 26 / SwiftUI**, an **Android .NET 10 MAUI** client, and a **.NET 10 isolated Azure Functions** API backed by Azure Table Storage.

## Features

- Create/join one private group, with separate membership records for future multi-group support.
- Search TMDB, view artwork and movie details, and see who has or has not watched a movie. Available release date, runtime and genres are always shown.
- Expand **More details** to load tagline, original title/language, US certification, directors, up to 10 cast members and a YouTube trailer. Extended details are saved locally for offline return visits; browsing, opening a movie and background hydration never fetch them.
- Save films to a private local wishlist under On Your Radar in Log, where crew-viewed badges show when other circle members have seen a film. Then explicitly share individual movies with your named circle; saving from a movie's toolbar asks whether to share it with your crew, and declining keeps it private. Circle keeps Watched and Wishlist separate; shared movies list everyone who added them. Open a film's details before recording each viewing.
- Mark movies as private Favorites independently of wishlist intent, viewings, and ratings; sort diary visits by date, rating, or Favorite status.
- Browse current and upcoming US theatrical releases on Discover, cached from TMDB for 24 hours per page and limited to valid release dates from 14 days ago onward in the device's local time zone; search by title for other films.
- Switch Discover to Recent Searches to revisit locally cached results from title searches; evicted movies drop out of the list, and recent results are cleared with local identity data.
- Log repeat movie viewings at home or the cinema with optional reactions, half-star ratings, reviews, date, and cinema name.
- Keep a personal diary, share with your current group, edit/delete entries, and browse recent group activity.
- Sort the diary by date seen (newest or oldest first), your rating (highest or lowest first), or Favorites on iOS and Android. Date and Favorites sorts keep year sections; rating sorts rank all visits, with unrated visits last and newest-seen tie-breaks. Favorites puts visits for favorited movies first within each year. The choice is saved on this device for your identity; demo mode keeps it in memory only.
- Save previously loaded movies offline and synchronize a persistent mutation queue when connectivity returns.
- Recover a synced diary without email or passwords using a recovery code.
- Rotate/disable group invitations, remove members, transfer ownership, leave/delete groups, and withdraw shared data.

No streaming integration, public profiles, followers, ads, GPS tracking, comments, or recommendations.

Wishlist crew-viewed badges use authorized per-movie circle statistics, not the paginated activity feed or wishlist shares. The current user is excluded, cached results are labeled when offline or a refresh fails, and unavailable data is not treated as an unseen movie. Refresh Log to check again; the private wishlist is never published by checking viewing status.

On iOS, temporary connectivity and server failures during automatic sync appear inline with a retry action rather than interrupting app resume with a disconnected alert. Changes remain saved locally and retry automatically. Actual credential revocation still opens the recovery guidance.

## Repository

See [Contributing](CONTRIBUTING.md) for development, review, and safe reporting
guidance.

| Location | Purpose |
| --- | --- |
| `ios/` | Swift package, native app, SwiftData persistence, Xcode project and XcodeGen definition, tests |
| `maui/` | Android MAUI app, portable client logic for future Windows support, and client tests |
| `shared/TheaterLog.Contracts/` | Framework-independent API request/response models shared by the .NET backend and MAUI client |
| `backend/TheaterLog.Api/` | Isolated Functions host, domain services, TMDB proxy, Table Storage |
| `backend/TheaterLog.Tests/` | Backend behavior and Azurite integration tests |
| `infra/main.bicep` | Flex Consumption, storage, managed identity, monitoring, optional budget |
| `docs/favorites.md` | Proposed Favorites product definition and open decisions |
| `docs/storage.md` | Storage architecture, Azure Table row layout, and local persistence |
| `docs/android-design.md` | Android Material 3 design tokens, components, fonts, and icon subsetting |
| `.github/workflows/` | Validation and manually approved Azure deployment |

### Marketing and store assets

Store listing copy, promotional screenshots, raw captures, and the asset generator live in the private [theaterlog-marketing repository](https://github.com/jamesmontemagno/theaterlog-marketing). See its [store asset instructions](https://github.com/jamesmontemagno/theaterlog-marketing/blob/main/store-assets/README.md) for regeneration, output sizes, and artwork-rights requirements. Run the generator from that repository; app recapture and build commands still run from a TheaterLog checkout.

The runtime app icon remains here at `ios/App/Assets.xcassets/AppIcon.appiconset/AppIcon.png`: both the iOS asset catalog and Android launcher build require it. Marketing keeps a separate snapshot as generator input; coordinate future icon changes between repositories.

## Run the backend

Requirements: .NET 10 SDK, Azure Functions Core Tools v4 with .NET 10 support, and Azurite (or a development Azure storage account).

From the repository root:

```sh
docker run --rm --name theaterlog-azurite \
  -p 127.0.0.1:10000:10000 -p 127.0.0.1:10001:10001 -p 127.0.0.1:10002:10002 \
  mcr.microsoft.com/azure-storage/azurite:3.35.0 \
  azurite --blobHost 0.0.0.0 --queueHost 0.0.0.0 --tableHost 0.0.0.0 --skipApiVersionCheck
```

In a second terminal, create **untracked** `backend/TheaterLog.Api/local.settings.json`:

```json
{
  "IsEncrypted": false,
  "Values": {
    "FUNCTIONS_WORKER_RUNTIME": "dotnet-isolated",
    "AzureWebJobsStorage": "UseDevelopmentStorage=true",
    "TMDB_API_TOKEN": "<your TMDB API read access token>"
  }
}
```

Then:

```sh
dotnet build backend/TheaterLog.slnx
cd backend/TheaterLog.Api
func start
```

The API prefix is `/api/v1`. Keep local settings, credentials, recovery codes, and populated deployment parameter files out of source control.

The emulator's version check is disabled for compatibility with current Azure SDK request headers; this does not alter production Azure validation.

For Azure, set `TABLE_SERVICE_URI` and grant the app's managed identity Storage Table Data Contributor. The template creates the `TheaterLog` table. Local Azurite creates it automatically; other development connection strings require `TABLE_AUTO_CREATE=true` or pre-created tables. `TABLE_NAME` optionally overrides the table name.

See [Storage architecture](docs/storage.md) for the partition and row-key layout, write concurrency, deletion cleanup, and iOS and Android local persistence.

## Run the Android app

The Android client is at feature parity with the iOS app: identity setup and recovery, movie search with recent searches and upcoming releases, movie details with circle statistics, a wishlist and private Favorites, repeat-viewing logging with reactions, ratings, reviews, venues, and private/shared visibility, editing and deleting visits with draft protection, a personal diary with date/rating/Favorites sorting, statistics and JSON export, circle creation, joining, and a paginated feed, and group administration (invites, member removal, ownership transfer, leaving, withdrawing shares). Changes are saved locally first and synchronized by an offline outbox; conflicts are presented for explicit resolution. Favorites remain device-local and private, like the personal wishlist. iOS continues to use the native Swift app. The launcher icon reuses the iOS app icon.

The UI is a dark-only, black-and-gold Material 3 design built in C# on .NET 10 MAUI's Material 3 controls: a bottom navigation bar with filled/outlined Material Symbols Rounded icons, Roboto Serif display type, edge-to-edge movie details with a collapsing app bar, snackbars, and the Material calendar date picker. Recents thumbnails are hidden and the recovery-code screen blocks screenshots. See [docs/android-design.md](docs/android-design.md) for tokens, components, and how to rebuild the icon font subsets. Font licenses (Apache 2.0 and SIL OFL 1.1) are packaged with the app and listed under **Settings → Licenses**.

Requirements: .NET 10 SDK, the `maui-android` workload, JDK 21, Android SDK API 36, and an Android 8 (API 26) or newer emulator/device. Install tooling after accepting the relevant Android SDK licenses:

```powershell
dotnet workload install maui-android
dotnet build maui\TheaterLog.App\TheaterLog.App.csproj -t:InstallAndroidDependencies -p:AcceptAndroidSdkLicenses=true
dotnet tool restore
dotnet build maui\TheaterLog.App\TheaterLog.App.csproj -c Debug
dotnet build maui\TheaterLog.App\TheaterLog.App.csproj -t:Run -c Debug
```

Start an emulator or connect a device before `-t:Run`. With multiple devices, add `-p:AdbTarget="-s <device-serial>"`. The Google Play package name is `com.refractored.theaterlog`. It can't change after the first upload to Play.

Debug builds default to the non-routable `https://localhost.invalid/api/v1`
placeholder, not the production service. Set a development endpoint with
`-p:TheaterLogApiUrl=https://your-function.azurewebsites.net/api/v1`; use a trusted
HTTPS endpoint reachable from the emulator/device. Release builds retain the
shipping production endpoint unless explicitly overridden. An existing endpoint
saved on the device still overrides the build default; use a separate development
package or clean emulator to avoid reusing a production preference.

If the configured endpoint is invalid, the app asks for one at startup and saves it as a device preference, which then overrides the build default. HTTP endpoints, embedded credentials, query strings, and redirects are rejected. Never embed a TMDB token or bypass TLS validation.

For a local HTTPS backend, Android Debug builds also trust explicitly installed user CA certificates. Install your disposable development CA on the emulator and use an endpoint whose certificate includes the host (typically `10.0.2.2`). Android ignores the network-security `debug-overrides` in Release: only system CAs are trusted, and cleartext remains disabled in both configurations. Remove disposable certificates when testing is finished.

The credential and recovery code are committed together in MAUI `SecureStorage` (Android Keystore-backed), so **Settings → Show recovery code** can reveal the code again; iOS shows it only once. Everything else lives in a versioned SQLite database in app-private storage, and Android backup is disabled. Each change commits in one transaction together with its outbox entry, using stable visit and mutation IDs **before** anything is sent, so saves, edits, and deletes work offline and survive restarts. The sync worker retries with backoff, never duplicates a visit, and keeps conflicting edits for review instead of overwriting them. See [docs/storage.md](docs/storage.md#android-local-persistence) for the schema.

### Android demo mode

Build with `-p:TheaterLogDemoMode=true` to produce an APK that always opens the demo, or launch a Debug build with the `demo` intent extra:

```sh
dotnet build maui/TheaterLog.App/TheaterLog.App.csproj -c Release -p:TheaterLogDemoMode=true
adb shell am start -n com.refractored.theaterlog/com.refractored.theaterlog.MainActivity --ez demo true   # Debug builds only
```

Like the Swift demo, it skips onboarding and opens the shared sample circle, movies, and visits from `DemoCatalog`. An in-process demo backend replaces the network, so the real outbox, sync, feed, statistics, and wishlist code paths run against an **in-memory SQLite store**. Secure storage, the real diary, and the server are never touched. Changes reset on each launch, and **Settings → Reset demo data** restores the samples. Identity recovery/deletion, circle administration, and revealing a recovery code are disabled, and a persistent banner identifies demo mode. Artwork still loads from TMDB over HTTPS when online.

Recovery currently follows the backend's actual `{ "recoveryCode": "..." }` request contract. The replacement-secret replay protocol described later in this README is not implemented by the current backend. If the recovery response is lost, the old code may already have rotated: do not blindly retry. Save the newly returned recovery code from Settings before resetting or moving devices.

### MAUI DevFlow

DevFlow has moved to [dotnet/maui-labs](https://github.com/dotnet/maui-labs/tree/main/src/DevFlow). The app references `Microsoft.Maui.DevFlow.Agent` only in Debug and registers it under `#if DEBUG`; Release does not reference or start the agent. The matching experimental `Microsoft.Maui.Cli` is pinned in `.config/dotnet-tools.json`. Restore it with `dotnet tool restore` rather than relying on a machine-wide tool.

The debug agent uses port 9223 via `maui/TheaterLog.App/.mauidevflow`. For an Android emulator/device:

```powershell
adb -s <device-serial> reverse tcp:19223 tcp:19223
adb -s <device-serial> forward tcp:9223 tcp:9223
dotnet tool run maui -- devflow agent status --agent-port 9223
dotnet tool run maui -- devflow ui tree --agent-port 9223
dotnet tool run maui -- devflow ui screenshot --agent-port 9223 --output screen.png
dotnet tool run maui -- devflow mcp
```

The repository includes a VS Code MCP server definition in `.vscode/mcp.json`. Copilot CLI can use the same local tool command:

```powershell
copilot mcp add maui-devflow --type stdio --command dotnet --args tool run maui -- devflow mcp
```

Run commands from the repository root so the local tool manifest is discovered. Stable `AutomationId` values identify setup, search, logging, diary, feed, and recovery controls. DevFlow can inspect app storage and sensitive screen content: use disposable development identities, never expose its port to untrusted networks, and do not capture credentials/recovery codes or private reviews. Remove forwarding afterward with `adb -s <device-serial> forward --remove tcp:9223` and `adb -s <device-serial> reverse --remove tcp:19223`.

### MAUI structure and future Windows support

`shared/TheaterLog.Contracts` targets plain `net10.0` and owns the API request/response models used by both the backend and MAUI, organized into separate files by API area. Backend-only storage models remain in the API; presentation helpers and persisted client state remain in the client. Moving the contracts does not change their JSON field names, required fields, or storage representation.

`maui/TheaterLog.Client` also targets plain `net10.0` and contains source-generated JSON, API access, the SQLite store, outbox sync, conflict handling, presentation math, and the demo backend. Its storage interfaces are implemented in `TheaterLog.App/Services`; the design system lives in `TheaterLog.App/Design` and screens in `TheaterLog.App/Pages`. Android-specific startup, manifests, and handler customizations stay in `Platforms/Android`. Client logic has no Android or MAUI dependency and can be tested without workloads. Debug APKs embed their assemblies, so they can be installed directly for emulator smoke tests without Visual Studio fast deployment.

Android is the only enabled MAUI target today. When Windows is added, extend the app to conditionally target `net10.0-windows10.0.19041.0`, add the WinUI startup/manifest under `Platforms/Windows`, set Windows minimum-version properties, and adapt navigation/window sizing. Reuse the same client, storage abstractions, and screens; do not add MAUI iOS/Mac Catalyst targets or require Apple workloads. Windows signing, packaging, and desktop UI validation belong to that later change.

```powershell
dotnet test maui\TheaterLog.Client.Tests\TheaterLog.Client.Tests.csproj -c Release
dotnet build maui\TheaterLog.App\TheaterLog.App.csproj -c Release
```

CI runs portable unit tests (including a setup → circle → shared viewing → restart lifecycle smoke test) when client source/tests, shared contracts, or relevant build/workflow configuration change. Android gets **one Release ARM64 build** when app/client source, resources (including the shared iOS app icon and TMDB logo image set), shared contracts, or relevant configuration change. Client-test-only changes do not rebuild Android, and app-only changes do not rerun portable client tests. Pull requests are checked against their base branch; pushes to `main` check the pushed commits, including deletions and renames. Documentation-only changes skip these jobs. Filtering is job-level: the workflow still runs and unrelated jobs report skipped checks. Existing job names are retained; no branch protection changes are needed.

Android CI uses Ubuntu 24.04 with its preinstalled Android SDK and JDK 21 and retains Release trimming/AOT validation. The `InstallAndroidDependencies` target provisions SDK dependencies; it is not a second full app build. Debug/DevFlow compilation remains available on demand rather than running alongside Release every time. NuGet packages are cached separately from the Android workload. Workload packs, manifests, and installation metadata live in an isolated SDK directory and are cached by exact SDK version, OS/architecture, and workload configuration, without fallback to incompatible workload caches. Each selected configuration restores its own dependencies. No emulator, Azure account, or TMDB token is required for the portable tests.

For a device smoke test, use a disposable identity and test backend: configure HTTPS, create/recover a diary, create/join a circle, search and open a movie, log private/shared repeat visits, refresh Diary/Circle, and relaunch. Interrupt a save and verify its persisted retry sends the same visit exactly once. Confirm Debug exposes DevFlow and Release does not. Screenshots should contain synthetic data only and never show recovery or invite codes; a local in-memory test backend does not validate Azure Table Storage or the live TMDB service.

The Android demo mode (above) uses the same sample catalog as the Swift app, so demo screenshots match across platforms without a backend. Use a disposable test backend when the smoke test must exercise the real API client and backend contracts.

### Android release builds

Run **Actions → Build & Sign - Android** to produce a Google Play App Bundle. Enter a version name such as `1.0.0` and, optionally, a version code; the run number is used when it is blank. The workflow writes them into `ApplicationDisplayVersion` and `ApplicationVersion` in `TheaterLog.App.csproj` before building (the change is not committed) and checks that the built manifest carries them. Google Play requires every upload to have a higher version code than the last.

The workflow runs only from `main` and waits for approval through the `production`
environment before accessing signing secrets. Configure that environment with a
main-only deployment branch policy and a required reviewer. The reviewer may
approve their own run when self-review is allowed by the environment policy.

The workflow publishes a Release AAB for `arm64-v8a` and `x86_64` against the production API with demo mode off. It signs the bundle with the upload key from four repository secrets: `ANDROID_PLAYSTORE_KEYSTORE` (the base64-encoded keystore), `ANDROID_PLAYSTORE_KEYSTORE_PASSWORD`, `ANDROID_PLAYSTORE_KEY_ALIAS` and `ANDROID_PLAYSTORE_KEY_PASSWORD`. It then verifies the signature and uploads the bundle as a run artifact. The run summary shows the upload certificate's SHA-256 fingerprint, which should match the upload key on Play Console's **App signing** page.

## Run the iOS app

Requirements: macOS and Xcode 26 or newer with an iOS 26 SDK/simulator. The Xcode project is checked in and ready to open. XcodeGen is needed only when regenerating the project after changing `ios/project.yml` or adding, removing, or renaming app/test source files or resources.

```sh
cd ios
open TheaterLog.xcodeproj
```

To regenerate the checked-in project after editing its XcodeGen definition or changing source/resource membership, install XcodeGen with `brew install xcodegen` and run `xcodegen generate` from `ios/`. Commit the resulting project changes with the source changes; Xcode Cloud uses this committed project.

Select the **TheaterLog** scheme and an iPhone simulator. Debug builds default to
`https://localhost.invalid/api/v1`; API operations show a configuration error until
you supply an endpoint. Override `THEATERLOG_API_URL` in Xcode with your
development HTTPS Functions URL, including `/api/v1`, or set
`settings.configs.Debug.THEATERLOG_API_URL` in `ios/project.yml` and regenerate
the project. Release builds retain the shipping endpoint. Do not commit a
personal deployment URL when a local build-setting override will suffice.
Select your Apple development team for physical-device builds.
`ios/project.yml` remains the source of truth; regenerate and commit the Xcode
project whenever you change the definition.

Use an HTTPS development endpoint reachable from the simulator/device. The shipping app does not disable App Transport Security or trust arbitrary TLS certificates. Never embed a TMDB token in the app.

### Demo mode

Set `AppConfiguration.demoMode` to `true` in `ios/App/DemoMode.swift`, then rebuild and launch. The flag defaults to `false`; keep it disabled for production builds.

Demo mode skips onboarding and opens a sample circle with movies, friends, ratings, reviews, theater locations, and repeat visits. Discover searches only the sample catalog. Logging, editing, deleting, private/shared visits, and movie statistics work locally without Azure, TMDB credentials, or connectivity. Sample poster and backdrop paths are included locally; artwork loads from TMDB over HTTPS and falls back to built-in placeholders when unavailable. An internet connection is needed to fetch artwork that is not already cached.

The demo uses a separate **in-memory SwiftData store** and never reads or writes Keychain credentials or the real diary. Changes reset on each launch; **Settings → Reset demo data** also restores the samples. Group administration, identity recovery/deletion, and server sync are disabled. A persistent banner identifies demo mode. Turn the flag off and rebuild to return to the normal app.

Debug UI tests can select the demo using `-ui-testing -ui-testing-demo`; other `-ui-testing` launches retain their existing isolated fixtures regardless of the hard-coded flag.

## Validate

```sh
dotnet test backend/TheaterLog.slnx --configuration Release
# With Azurite running:
AZURITE_TESTS=true dotnet test backend/TheaterLog.slnx --configuration Release
swift test --package-path ios
az bicep build --file infra/main.bicep --outfile /tmp/theaterlog-infra.json
```

On macOS, after generating the Xcode project:

```sh
xcodebuild test -project ios/TheaterLog.xcodeproj -scheme TheaterLog \
  -destination 'platform=iOS Simulator,name=iPhone 17' CODE_SIGNING_ALLOWED=NO
```

Choose an installed simulator name from `xcrun simctl list devices available`. CI selects an available iOS 26 iPhone automatically. Linux can validate the portable Swift core but cannot compile SwiftUI, SwiftData, Keychain Services, or simulator UI tests.

### Selective CI and on-demand validation

**iOS compilation is automatic; all iOS tests remain manual-only**, including portable Swift tests. Validate runs an **iOS build and archive** (`ios-build`) on macOS for pull requests and pushes to `main` that change iOS app/core source, resources, tests, package/project configuration, or relevant workflow tooling (`ios/`, `.github/workflows/ci.yml`, and `.github/scripts/`, excluding Markdown). Unrelated backend, MAUI, marketing, store assets, and documentation-only changes skip it. It builds the **committed Xcode project without regenerating it**, so missing source membership cannot be silently repaired by CI. The real app and its Swift core dependency compile in Debug for a generic iOS Simulator, then archive in Release for a generic iOS device, with signing disabled. It does not boot a simulator, build test bundles, or run tests. The unsigned archive validates compilation, not provisioning, export, App Store submission, or runtime behavior; run the full suite on the relevant branch before merging iOS changes and before an iOS release.

In **Actions → Validate → Run workflow**, select the branch/ref to test and explicitly enable the desired workloads. All manual inputs default to off/Skip and ignore automatic path routing:

| Input | Work performed |
| --- | --- |
| `run_maui_client` | Portable .NET client unit and lifecycle smoke tests |
| `android_configuration` | `Skip` (default), `Release` (without DevFlow), or `Debug` (with DevFlow); exactly one build |
| `run_backend` | Backend tests, Azurite/Table Storage integration and publish validation |
| `run_infra` | Bicep validation, without backend SDK setup, tests or publish |
| `run_ios_build` | Build the committed iOS app and Swift core in Debug and archive Release on macOS, without signing or running tests |
| `run_ios` | Full portable Swift, native unit and simulator UI suite on macOS, in the separate `ios-tests` job |

For example, `gh workflow run ci.yml --ref <branch> -f run_ios_build=true` runs only the iOS build/archive job plus the inexpensive routing job; `gh workflow run ci.yml --ref <branch> -f android_configuration=Debug` validates DevFlow without running Release or unrelated suites. Neither command signs, releases or deploys anything.

Run the full iOS suite separately in **Actions → Validate → Run workflow** by enabling `run_ios`, or use `gh workflow run ci.yml --ref <branch> -f run_ios=true`. This preserves the existing manual test input and command. The **iOS full test suite (manual)** (`ios-tests`) job is **workflow_dispatch-only**; pushes and pull requests never run it. Build-only and test-suite jobs are independently selectable.

Automatic backend tests/publish run only for `backend/`, shared .NET contracts or relevant .NET/CI configuration changes. Infrastructure validation runs only for `infra/` or CI configuration changes, within the existing `backend` job. MAUI and shared .NET build configuration is routed to its consumers; root `global.json`, MSBuild/NuGet configuration, `.github/workflows/ci.yml` and `.github/scripts/` changes rerun the relevant Linux checks. Unrelated iOS, marketing, store assets and documentation changes do not trigger Linux builds (except the app icon used by Android).

The manual iOS test job retains every test: it starts the simulator before project generation and portable tests, then waits for boot before running the full native test scheme (including every UI test and coverage). It skips unrelated Homebrew auto-updates and cleanup when installing XcodeGen; the build/archive job does not need XcodeGen. Build caching remains deferred because trials did not demonstrate net job savings. The automatic job avoids simulator startup and test execution; actual runtime and billed usage depend on runner setup, compilation, the change mix, and manual-run frequency.

## API contract

JSON uses camelCase. Dates use ISO 8601 UTC; movie release dates use `YYYY-MM-DD`. Errors have `code` and `message`. Private operations require bearer-token authentication through the HTTP Authorization header; identifiers alone never grant access.

| Method | Route (under `/api/v1`) | Operation |
| --- | --- | --- |
| POST | `/identity` | Create anonymous identity; returns credential and recovery code |
| POST | `/identity/recover` | Recover stable identity and rotate credentials/codes |
| GET / DELETE | `/me` | Current identity/group or delete personal data |
| POST | `/groups` | Create group and owner membership |
| POST | `/groups/join` | Join using invite code and display name |
| GET / DELETE | `/groups/{id}` | Read group / owner deletes group |
| DELETE | `/groups/{id}/membership` | Leave group |
| DELETE | `/groups/{id}/members/{identityId}` | Owner removes a member |
| PUT | `/groups/{id}/owner` | Transfer ownership |
| PUT | `/groups/{id}/invite` | Rotate (`enabled: true`) or disable invite code |
| DELETE | `/groups/{id}/shares` | Withdraw caller's group sharing, retaining diary |
| GET | `/movies/search?q=...&page=1` | Paginated TMDB search |
| GET | `/movies/upcoming?page=1` | Upcoming US theatrical releases from TMDB, cached for 24 hours per page |
| GET | `/movies/{movieId}` | Movie metadata |
| GET | `/movies/{movieId}/details` | On-demand extended details, shared seven-day backend cache |
| GET / PUT / DELETE | `/viewings/{id}` | Read current viewing, create/update, or delete with tombstone |
| GET | `/diary?cursor=...&limit=...` | Paginated personal diary |
| GET | `/sync?cursor=...&limit=...` | Incremental changes, including tombstones |
| GET | `/groups/{id}/feed?cursor=...&limit=...` | Paginated current group activity |
| GET | `/groups/{id}/movies/{movieId}/stats` | Ratings, reviews, seen/not-seen |
| PUT / DELETE | `/groups/{id}/viewings/{ownerId}/{viewingId}/reaction` | Set (`{"kind":"popcorn"}`), swap, or clear your emoji reaction on a friend's shared visit; returns its `reactions` |

Each visit has a client-generated ID. Writes carry a stable `mutationId`; edits/deletions also carry `expectedVersion`. Reusing a mutation identifier with different content is invalid. A version conflict must be resolved explicitly, not silently overwritten. Deleted entries cannot be resurrected; another visit needs a new ID.

Upcoming pages refresh independently, so adjacent pages can briefly reflect different TMDB update times.

Extended movie details use a separate version-1 contract (`movieId`, `schemaVersion`, `tagline`, `originalTitle`, `originalLanguage`, `usCertification`, `directors`, `cast`, `youtubeTrailerKey`, `fetchedAt`). Optional fields may be null; cast and directors may be empty. Only expanding **More details** or tapping its retry button can request this endpoint. Both apps show identity-scoped saved details immediately, reuse fresh details without networking for 30 days from `fetchedAt`, and refresh stale data on demand. A failed refresh keeps saved details visible with an inline retry; a 404 is cached as unavailable for one day without automatic retries. Extended data has a hard 180-day retention limit, including saved movies, to remain within TMDB's six-month caching restriction; expired content is removed on startup/cache access without fetching anything. Basic movie lookup, feed/list loading and hydration remain separate.

Recovery requests include `recoveryCode`, `replacementCredential`, and `replacementRecoveryCode`. The client generates and saves the replacement secrets in Keychain before sending the request. Retrying that exact attempt returns the same credentials after a lost response rather than rotating again or locking the person out. Secrets are high-entropy and bound to the existing identity; the server stores only verifiers.

Sharing records include both group ID and membership incarnation. Leaving/removal invalidates old sharing even if the same person rejoins. A diary is owned by the identity, not by the group. Group ratings use each member's latest nonempty shared rating (half-stars divided by two), so repeat visits do not overweight that person.

The initial service bounds groups to 20 members and pages to 100 items. Movie statistics return up to 100 recent reviews; seen/not-seen and latest-rating calculations use dedicated indexes rather than that review sample. These limits keep per-request work predictable for small private groups.

## Offline behavior and privacy

- Local entries and pending mutations are durable. Network retries must not duplicate visits.
- Previously loaded metadata/artwork remains available within cache limits; uncached search requires connectivity.
- Foreground/connectivity-triggered sync is the primary mechanism. iOS background execution is not guaranteed.
- Private caches are scoped to identity/group and cleared on identity changes or detected membership loss.
- Wishlist movies are saved locally with the identity and cleared when private identity data is reset.
- Removal cannot remotely erase content from a device while that device remains offline.
- Recovery restores **server-synced** data, not unsynced edits on a lost phone. Both clients require acknowledgment that importing a code invalidates it and deactivates the previous device credential; other devices using that credential cannot sync until recovered again. Save the replacement recovery code.
- Save the recovery code somewhere private. Reveal it to use the adjacent copy icon; iOS limits the clipboard copy to this device and expires it after two minutes, while Android marks it sensitive to hide clipboard previews. Losing both it and the device credential means losing access; there is no email-based reset.
- An owner must transfer ownership or delete the group before leaving/deleting their identity.
- Viewing location is a home/cinema choice with an optional cinema name; the app does not track precise location.

## Deploy to Azure

Use **Flex Consumption**, not legacy Linux Consumption: .NET 10 requires the isolated worker and is supported by Flex. Confirm availability in your chosen region:

```sh
az login
az functionapp list-flexconsumption-runtimes --location <region> --runtime dotnet-isolated
```

See Microsoft's [isolated-worker guide](https://learn.microsoft.com/azure/azure-functions/dotnet-isolated-process-guide) and [Flex Consumption support matrix](https://learn.microsoft.com/azure/azure-functions/flex-consumption-plan#supported-language-stack-versions).

The manual **Deploy Azure** workflow runs only from `main`, waits for the
`production` environment's approval, checks regional runtime availability,
tests/publishes the backend, provisions Bicep, and deploys the compiled package.

1. Create the target resource group and an Azure deployment identity with GitHub OIDC federation for this repository's `production` environment.
2. Give that deployment identity resource-management permissions and permission to create the template's scoped role assignments. Do not grant those control-plane permissions to the running application.
3. Protect the GitHub `production` environment with required reviewers and allowed deployment branches.
4. Set environment variables:
   - `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`
   - `AZURE_RESOURCE_GROUP`, `AZURE_FUNCTION_APP_NAME`, `AZURE_LOCATION`
   - `AZURE_BUDGET_START_DATE`: first day of the initial deployment month, `YYYY-MM-01`; retain on redeployment.
   - `AZURE_BUDGET_EMAIL`: optional alert recipient; leave empty to omit the budget.
5. Set environment secret `TMDB_API_TOKEN`.
6. Run **Deploy Azure**, then configure the iOS API URL from the deployment output.

There are no publish-profile credentials. Storage shared-key access and anonymous blob access are disabled. The app uses managed identity for tables, Functions host storage, deployment packages, and Application Insights ingestion. RBAC propagation can delay an initial deployment; retry once assignments have propagated.

### Cost controls

- No always-ready instances, Redis, API Management, or database server.
- Flex starts at 512 MB with bounded concurrency and a 40-instance scale ceiling.
- Log Analytics uses 30-day retention and a daily ingestion quota.
- Optional monthly resource-group budget defaults to 10 in the subscription's billing currency, with 80% actual and 100% forecast alerts.
- **Budgets and ingestion quotas are not hard spending caps.** Monitor storage/transaction growth, abuse, and telemetry costs; size memory/concurrency using observed load.

### Release checklist

- Run iOS simulator/UI tests on macOS and the backend's Azurite suite.
- Exercise two physical devices: join, offline log, reconnect, edit/delete, removal, and recovery.
- Verify regional deployment, TLS, managed identity, rate limits, and monitoring in an Azure subscription.
- Supply signing, your bundle identifier, privacy policy/support URLs, App Store metadata, and TestFlight configuration before distribution. An original app icon is included.
- Review telemetry and retention against your privacy disclosures; never log credentials, invitation/recovery codes, reviews, or theater locations.

## Movie data

First-party source code is licensed under [MIT](LICENSE). See
[Third-party notices](THIRD-PARTY-NOTICES.md) for icon and font licenses and the
separate terms for TMDB data, artwork, and trademarks. MIT does not grant rights
to redistribute movie posters or backdrops.

This application uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB. Movie information and artwork are provided by [The Movie Database](https://www.themoviedb.org/). Review TMDB's current [API Terms of Use](https://www.themoviedb.org/api-terms-of-use), attribution/logo, and licensing requirements before distributing the app.

Extended metadata uses one TMDB request with appended credits, release dates and videos after an explicit user action. Certification is labelled **US** and is not a worldwide age rating. Trailer links open YouTube only when a valid video key is available. Region-specific streaming/watch providers are intentionally excluded from v1: adding them would require a region/freshness policy and [JustWatch attribution](https://developer.themoviedb.org/reference/movie-watch-providers). Existing TMDB logo and notice attribution remain required; see [TMDB's attribution FAQ](https://developer.themoviedb.org/docs/faq).