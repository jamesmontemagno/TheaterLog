# TheaterLog

A private, account-free movie log for small friend groups. Native **iOS 26 / SwiftUI**, an **Android .NET 10 MAUI** client, and a **.NET 10 isolated Azure Functions** API backed by Azure Table Storage.

## Features

- Create or join up to **five private circles** in total, with up to 20 people in each. Tap the circle name on the Circle tab to switch. Use **Settings → Manage Circles** for members, invites, ownership and notifications.
- Search TMDB, view artwork and movie details, and see who has or has not watched a movie. Available release date, runtime and genres are always shown.
- Expand **More details** to load tagline, original title/language, US certification, directors, up to 10 cast members and a YouTube trailer. Extended details are saved locally for offline return visits; browsing, opening a movie and background hydration never fetch them.
- Save films to a private local wishlist under On Your Radar in Log, where crew-viewed badges show when other circle members have seen a film. Then explicitly share individual movies with your named circle; saving from a movie's toolbar asks whether to share it with your crew, and declining keeps it private. Circle keeps Watched and Wishlist separate; shared movies list everyone who added them and include distinct actual-viewing context. Open a film's details before recording each viewing.
- Mark movies as private Favorites independently of wishlist intent, viewings, and ratings; sort log visits by date, rating, or Favorite status.
- Browse current and upcoming US theatrical releases on Discover, cached from TMDB for 24 hours per page and limited to valid release dates from 14 days ago onward in the device's local time zone; search by title for other films.
- Switch Discover to Searches to revisit locally cached results from title searches; evicted movies drop out of the list, and recent results are cleared with local identity data.
- Circle members also get a **Circle Matches** segment on Discover: films other current members rated 4 stars or higher on any visit shared with the circle (not just the loaded feed page), one card per film with each member's best rating. Films you've logged, including private and not-yet-synced visits, are hidden. This is a filter over your private circle's shared ratings, not an algorithmic or public recommendation.
- Log repeat movie viewings at home or the cinema with optional reactions, half-star ratings, reviews, and date. Add a cinema name, or for an at-home viewing pick TV, Blu-ray/DVD, Netflix, Hulu, Disney+, or Apple TV+ or type your own; both are optional.
- Keep a personal log, share with your current group, edit/delete entries, and browse recent group activity. React to friends' shared visits with an emoji, and reply inline to any shared visit; replies show under the visit in the Circle feed and on film details.
- **Circle → Watched** loads 15 visits at a time. Tap **Load earlier visits** for the next page; a spinner shows while it loads. Long reviews show three lines with **Read full review** to expand them in place; tapping the rest of the card still opens the movie. Pull down to refresh just the newest 15, or use the toolbar to sync the whole account. While you're reading older pages, automatic sync still checks membership and saves changes, but waits to replace the list until you refresh or leave Watched. Switching to a circle whose Watched list hasn't loaded on this device in the last five minutes refreshes its visits and wishlist right away, with a **Refreshing visits…** indicator. A circle refreshed more recently shows its saved pages without a network request.
- **Year in review ("Wrapped")** for your log and for each circle, played as animated full-screen story cards on iOS and Android. Swipe or tap through. Cards cover visits, films and (for the log) hours watched, your busiest month, cinema vs home and favorite places, top rated, rewatches or films the circle saw together, top genres (log), how it felt, the circle's biggest moviegoers and chatter, and your first and latest film of the year. Numbers roll up, bars grow, posters pop in and confetti falls. Motion is skipped when the system's reduce-motion setting is on. Share any card as an image. Open it from **Year in review** on the My Log tab, or from the circle menu (iOS) or toolbar (Android) on the Circle tab. A banner highlights it through December and January, and January looks back at the previous year. The log year is computed on the device from local visits, counting a visit shared with several circles once. The circle year comes from the server and covers every visit currently shared with the circle that year, by current members.
- Sort the log by date seen (newest or oldest first), your rating (highest or lowest first), or Favorites on iOS and Android. Date and Favorites sorts keep year sections; rating sorts rank all visits, with unrated visits last and newest-seen tie-breaks. Favorites puts visits for favorited movies first within each year. The choice is saved on this device for your identity; demo mode keeps it in memory only.
- Save previously loaded movies offline and synchronize a persistent mutation queue when connectivity returns.
- Recover a synced log without email or passwords using a recovery code.
- Rename groups (owner), rotate/disable group invitations, remove members, transfer ownership, leave/delete groups, and withdraw shared data.
- Opt in per device and per circle to movie-log, wishlist-addition, reaction and reply notifications, even for inactive circles. Delivery defaults off until APNs/FCM v1 and Azure Notification Hubs are provisioned; see [push policy and setup](docs/push-notifications.md).

No streaming integration, public profiles, followers, ads, GPS tracking, or algorithmic recommendations; Circle Matches only lists your own circle's 4+ star shared ratings. Replies stay inside your private circle.

**One log, one active circle.** Creating or joining selects that circle on this device. New visits default to sharing with the active circle. The editor lists every circle, so you can pick several or turn them all off to keep a visit private. With no selection, visits are private. Each chosen circle receives its own copy of the visit. The copies share a `shareSetId`, so the log shows one entry, and edits and deletes apply to every copy. Editing a visit can add or remove circles. Switching changes Watched, Wishlist, Circle Matches and movie statistics, not the audience of existing visits or pending saves. When you add a movie to your wishlist, choose which circles see it (the active circle is preselected); the movie page lets you change that later.

The app remembers your choice across launches. After recovery with several circles, or if your active circle disappears, choose a circle before sharing again. You can manage another circle without making it active. Tapping an alert for another circle switches to that circle (so new shares go there) and briefly shows **Switched to …**; if an editor or form is open, the switch waits until you close it.

Log's personal wishlist crew-viewed badges use authorized per-movie circle statistics, not the paginated activity feed or wishlist shares. The current user is excluded, cached results are labeled when offline or a refresh fails, and unavailable data is not treated as an unseen movie. Refresh Log to check again; the private wishlist is never published by checking viewing status.

Circle wishlist cards on iOS and Android show **Seen by** context separately from the complete **Shared by** attribution. The current viewer is included in the viewing count because this reflects actual circle viewings, not other-member recommendations; accessible labels list each viewer, with "You" for the current viewer. A successful check with no viewings says **No crew members have seen this yet**. Only positive stale results are retained and labeled cached during offline or failed refreshes; loading, unknown, and failed checks never become evidence that nobody has watched.

These checks use authorized per-movie circle statistics for actual shared viewings, never wishlist shares or a partial activity page. They run for visible circle wishlist cards, refresh when returning to or selecting the Circle Wishlist, after sync and manual/pull refresh, and when viewing or membership state changes. One movie remains one card, complete sharing attribution stays intact, and checking viewing status never publishes the personal wishlist.

On iOS, temporary connectivity and server failures during automatic sync appear inline with a retry action rather than interrupting app resume with a disconnected alert. Changes remain saved locally and retry automatically. Actual credential revocation still opens the recovery guidance.

## Repository

| Location | Purpose |
| --- | --- |
| `ios/` | Swift package, native app, SwiftData persistence, Xcode project and XcodeGen definition, tests |
| `maui/` | Android MAUI app, portable client logic for future Windows support, and client tests |
| `shared/TheaterLog.Contracts/` | Framework-independent API request/response models shared by the .NET backend and MAUI client |
| `backend/TheaterLog.Api/` | Isolated Functions host, domain services, TMDB proxy, Table Storage |
| `backend/TheaterLog.Tests/` | Backend behavior and Azurite integration tests |
| `infra/main.bicep` | Flex Consumption, storage, managed identity, monitoring, optional budget |
| `website/` | Static theaterlog.app site (landing, privacy, support, `.well-known` credential associations) for GitHub Pages |
| `docs/favorites.md` | Proposed Favorites product definition and open decisions |
| `docs/storage.md` | Storage architecture, Azure Table row layout, and local persistence |
| `docs/android-design.md` | Android Material 3 design tokens, components, fonts, and icon subsetting |
| `.github/workflows/` | Validation and manually approved Azure deployment |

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

The Android client is at feature parity with the iOS app: identity setup and recovery, movie search with recent searches and upcoming releases, movie details with circle statistics, a wishlist and private Favorites, repeat-viewing logging with reactions, ratings, reviews, venues, and private/shared visibility, editing and deleting visits with draft protection, a personal log with date/rating/Favorites sorting, statistics and JSON export, circle creation, joining, and a paginated feed, and group administration (renaming, invites, member removal, ownership transfer, leaving, withdrawing shares). Changes are saved locally first and synchronized by an offline outbox; conflicts are presented for explicit resolution. Favorites remain device-local and private, like the personal wishlist. iOS continues to use the native Swift app. The launcher icon reuses the iOS app icon.

The UI is a cinematic Material 3 design built in C# on .NET 10 MAUI's Material 3 controls: a bottom navigation bar with filled/outlined Material Symbols Rounded icons, Roboto Serif display type, edge-to-edge movie details with a collapsing app bar, snackbars, and the Material calendar date picker. **Settings → Appearance** offers **Automatic**, **Light**, **Dark** (Midnight Marquee), and opt-in **Retro Web ’98**. Recents thumbnails are hidden and the recovery-code screen blocks screenshots. See [docs/android-design.md](docs/android-design.md) for tokens, components, and how to rebuild the icon font subsets. Font licenses (Apache 2.0 and SIL OFL 1.1) are packaged with the app and listed under **Settings → Licenses**.

Requirements: .NET 10 SDK, the `maui-android` workload, JDK 21, Android SDK API 36, and an Android 8 (API 26) or newer emulator/device. Install tooling after accepting the relevant Android SDK licenses:

```powershell
dotnet workload install maui-android
dotnet build maui\TheaterLog.App\TheaterLog.App.csproj -t:InstallAndroidDependencies -p:AcceptAndroidSdkLicenses=true
dotnet tool restore
dotnet build maui\TheaterLog.App\TheaterLog.App.csproj -c Debug
dotnet build maui\TheaterLog.App\TheaterLog.App.csproj -t:Run -c Debug
```

Start an emulator or connect a device before `-t:Run`. With multiple devices, add `-p:AdbTarget="-s <device-serial>"`. The Google Play package name is `com.refractored.theaterlog`. It can't change after the first upload to Play.

The backend URL is not committed. Supply your deployed **HTTPS** `/api/v1` endpoint with `-p:TheaterLogApiUrl=https://your-function.azurewebsites.net/api/v1` or a `THEATERLOG_API_URL` environment variable; use a trusted HTTPS endpoint reachable from the emulator/device. If no valid endpoint is configured, the app asks for one at startup and saves it as a device preference, which then overrides the build default. HTTP endpoints, embedded credentials, query strings, and redirects are rejected. Never embed a TMDB token or bypass TLS validation.

For a local HTTPS backend, Android Debug builds also trust explicitly installed user CA certificates. Install your disposable development CA on the emulator and use an endpoint whose certificate includes the host (typically `10.0.2.2`). Android ignores the network-security `debug-overrides` in Release: only system CAs are trusted, and cleartext remains disabled in both configurations. Remove disposable certificates when testing is finished.

The credential and recovery code are committed together in MAUI `SecureStorage` (Android Keystore-backed), so **Settings → Show recovery code** can reveal the code again. Everything else lives in a versioned SQLite database in app-private storage, and Android backup is disabled. Each change commits in one transaction together with its outbox entry, using stable visit and mutation IDs **before** anything is sent, so saves, edits, and deletes work offline and survive restarts. The sync worker retries with backoff, never duplicates a visit, and keeps conflicting edits for review instead of overwriting them. See [docs/storage.md](docs/storage.md#android-local-persistence) for the schema.

### Android demo mode

Build with `-p:TheaterLogDemoMode=true` to produce an APK that always opens the demo, or launch a Debug build with the `demo` intent extra:

```sh
dotnet build maui/TheaterLog.App/TheaterLog.App.csproj -c Release -p:TheaterLogDemoMode=true
adb shell am start -n com.refractored.theaterlog/com.refractored.theaterlog.MainActivity --ez demo true   # Debug builds only
```

Like the Swift demo, it skips onboarding and opens the shared sample circle, fictional movies, and visits from `DemoCatalog`. An in-process demo backend replaces the API, so the real outbox, sync, feed, statistics, and wishlist code paths run against an **in-memory SQLite store**. Secure storage, the real log, and the server are never touched. Changes reset on each launch, and **Settings → Reset demo data** restores the samples. Identity recovery/deletion, circle administration, and revealing a recovery code are disabled, and a persistent banner identifies demo mode. Fictional poster and backdrop artwork loads from TheaterLog's website over HTTPS and may need a connection if it is not cached.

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

Run commands from the repository root so the local tool manifest is discovered. Stable `AutomationId` values identify setup, search, logging, log, feed, and recovery controls. DevFlow can inspect app storage and sensitive screen content: use disposable development identities, never expose its port to untrusted networks, and do not capture credentials/recovery codes or private reviews. Remove forwarding afterward with `adb -s <device-serial> forward --remove tcp:9223` and `adb -s <device-serial> reverse --remove tcp:19223`.

### MAUI structure and future Windows support

`shared/TheaterLog.Contracts` targets plain `net10.0` and owns the API request/response models used by both the backend and MAUI, organized into separate files by API area. Backend-only storage models remain in the API; presentation helpers and persisted client state remain in the client. Moving the contracts does not change their JSON field names, required fields, or storage representation.

`maui/TheaterLog.Client` also targets plain `net10.0` and contains source-generated JSON, API access, the SQLite store, outbox sync, conflict handling, presentation math, and the demo backend. Its storage interfaces are implemented in `TheaterLog.App/Services`; the design system lives in `TheaterLog.App/Design` and screens in `TheaterLog.App/Pages`. Android-specific startup, manifests, and handler customizations stay in `Platforms/Android`. Client logic has no Android or MAUI dependency and can be tested without workloads. Debug APKs embed their assemblies, so they can be installed directly for emulator smoke tests without Visual Studio fast deployment.

Android is the only enabled MAUI target today. When Windows is added, extend the app to conditionally target `net10.0-windows10.0.19041.0`, add the WinUI startup/manifest under `Platforms/Windows`, set Windows minimum-version properties, and adapt navigation/window sizing. Reuse the same client, storage abstractions, and screens; do not add MAUI iOS/Mac Catalyst targets or require Apple workloads. Windows signing, packaging, and desktop UI validation belong to that later change.

```powershell
dotnet test maui\TheaterLog.Client.Tests\TheaterLog.Client.Tests.csproj -c Release
dotnet build maui\TheaterLog.App\TheaterLog.App.csproj -c Release
```

CI runs portable unit tests (including a setup → circle → shared viewing → restart lifecycle smoke test) when client source/tests, shared contracts, or relevant build/workflow configuration change. Android gets **one Release ARM64 build** when app/client source, resources (including the shared iOS app icon), shared contracts, or relevant configuration change. Client-test-only changes do not rebuild Android, and app-only changes do not rerun portable client tests. Pull requests are checked against their base branch; pushes to `main` check the pushed commits, including deletions and renames. Documentation-only changes skip these jobs. Filtering is job-level: the workflow still runs and unrelated jobs report skipped checks. Existing job names are retained; no branch protection changes are needed.

Android CI uses Ubuntu 24.04 with its preinstalled Android SDK and JDK 21 and retains Release trimming/AOT validation. The `InstallAndroidDependencies` target provisions SDK dependencies; it is not a second full app build. Debug/DevFlow compilation remains available on demand rather than running alongside Release every time. NuGet packages are cached separately from the Android workload. Workload packs, manifests, and installation metadata live in an isolated SDK directory and are cached by exact SDK version, OS/architecture, and workload configuration, without fallback to incompatible workload caches. Each selected configuration restores its own dependencies. No emulator, Azure account, or TMDB token is required for the portable tests.

For a device smoke test, use a disposable identity and test backend: configure HTTPS, create/recover a log, create/join a circle, search and open a movie, log private/shared repeat visits, refresh My Log/Circle, and relaunch. Interrupt a save and verify its persisted retry sends the same visit exactly once. Confirm Debug exposes DevFlow and Release does not. Screenshots should contain synthetic data only and never show recovery or invite codes; a local in-memory test backend does not validate Azure Table Storage or the live TMDB service.

The Android demo mode (above) uses the same sample catalog as the Swift app, so demo screenshots match across platforms without a backend. Use a disposable test backend when the smoke test must exercise the real API client and backend contracts.

### Android release builds

Run **Actions → Build & Sign - Android** to produce a Google Play App Bundle. Enter a version name such as `1.0.0` and, optionally, a version code; the run number is used when it is blank. The workflow writes them into `ApplicationDisplayVersion` and `ApplicationVersion` in `TheaterLog.App.csproj` before building (the change is not committed) and checks that the built manifest carries them. Google Play requires every upload to have a higher version code than the last.

The workflow publishes a Release AAB for `arm64-v8a` and `x86_64` against the production API with demo mode off; the API URL comes from the `THEATERLOG_API_URL` repository secret, and the run fails if it is missing. It signs the bundle with the upload key from four repository secrets: `ANDROID_PLAYSTORE_KEYSTORE` (the base64-encoded keystore), `ANDROID_PLAYSTORE_KEYSTORE_PASSWORD`, `ANDROID_PLAYSTORE_KEY_ALIAS` and `ANDROID_PLAYSTORE_KEY_PASSWORD`. It then verifies the signature and uploads the bundle as a run artifact. The run summary shows the upload certificate's SHA-256 fingerprint, which should match the upload key on Play Console's **App signing** page.

## Run the iOS app

Requirements: macOS and Xcode 26.2 or newer with an iOS 26.2 SDK or newer. The deployment target remains iOS 26.0. The Xcode project is checked in and ready to open. XcodeGen is needed only when regenerating the project after changing `ios/project.yml` or adding, removing, or renaming app/test source files or resources.

```sh
cd ios
open TheaterLog.xcodeproj
```

To regenerate the checked-in project after editing its XcodeGen definition or changing source/resource membership, install XcodeGen with `brew install xcodegen` and run `xcodegen generate` from `ios/`. Commit the resulting project changes with the source changes; Xcode Cloud uses this committed project.

Select the **TheaterLog** scheme and an iPhone simulator. The backend URL is not committed: copy `ios/Config/Local.xcconfig.example` to `ios/Config/Local.xcconfig` (gitignored) and set `THEATERLOG_API_URL` to the HTTPS Functions URL, including `/api/v1`, or pass `THEATERLOG_API_URL=...` to `xcodebuild`. In Xcode Cloud, add a `THEATERLOG_API_URL` workflow environment variable; `ios/ci_scripts/ci_post_clone.sh` writes it into `Info.plist` and fails archives without it. Select your Apple development team for physical-device builds. `ios/project.yml` remains the source of truth; regenerate and commit the Xcode project whenever you change the definition.

Use an HTTPS development endpoint reachable from the simulator/device. The shipping app does not disable App Transport Security or trust arbitrary TLS certificates. Never embed a TMDB token in the app.

In **Settings → Appearance**, choose **Automatic** (the default), **Light**, **Dark** (Midnight Marquee), or **Retro Web ’98**: a navy starfield with neon accents, square cards, and retro typography. Automatic follows the device's Light/Dark appearance, never Retro. The choice is saved on this device and applies immediately. Existing explicit Midnight or Retro choices are retained. Light uses warm ivory and a deeper gold for readable actions; Dark retains Cinema Black and Marquee Gold. iOS supplies semantic foreground colors, native form surfaces, tab bars, navigation, disabled controls, and prominent confirmation buttons.

### Appearance and accessibility

Both platforms default to Automatic, support explicit Light/Dark overrides, and keep Retro opt-in. iOS follows system changes live without recreating the view hierarchy. Android refreshes its C#-built pages at a main-tab or Settings navigation boundary; open forms and detail flows retain their palette until closed so a scheduled change does not discard input. The preference is device-local and survives restart and identity changes.

Acceptance checks for each platform:

- Exercise onboarding, Circle/feed, Discover/search, film details, Log/editor and date picker, My Log, wishlist, Settings, recovery, empty/loading/offline/error states, and sheets/dialogs in Light and Dark. Check Retro remains selected across system changes.
- Switch the device appearance while Automatic is selected, including background/resume and scheduled transitions. Explicit Light/Dark must not follow it; Automatic must never select Retro. Restart to confirm persistence.
- Require 4.5:1 contrast for normal text and 3:1 for large text and meaningful controls. Check ratings, placeholder artwork, selected reactions, chips, disabled states, and text over images, not just page backgrounds.
- Verify large Dynamic Type / Android font scaling, VoiceOver / TalkBack reading order and selected-appearance announcements, platform touch targets, and text/icon cues for sync, errors, privacy, and selected states rather than color alone.
- Check iOS Increase Contrast with semantic system foregrounds, forms, and materials; check Android's system high-contrast text and color-correction settings. No separate app-specific high-contrast mode is introduced; broader accessibility settings remain follow-up scope for #26.

### Demo mode

Set `AppConfiguration.demoMode` to `true` in `ios/App/DemoMode.swift`, then rebuild and launch. The flag defaults to `false`; keep it disabled for production builds.

Demo mode skips onboarding and opens a sample circle with fictional movies, friends, ratings, reviews, theater locations, and repeat visits. Discover searches only the sample catalog. Logging, editing, deleting, private/shared visits, and movie statistics work locally without Azure or TMDB credentials. Fictional poster and backdrop artwork loads from TheaterLog's website over HTTPS and falls back to built-in placeholders when unavailable; an internet connection is needed if the artwork is not cached.

The demo uses a separate **in-memory SwiftData store** and never reads or writes Keychain credentials or the real log. Changes reset on each launch; **Settings → Reset demo data** also restores the samples. Group administration, identity recovery/deletion, and server sync are disabled. A persistent banner identifies demo mode. Turn the flag off and rebuild to return to the normal app.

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
| POST | `/identity` | Create anonymous identity with `{}` (or `{"automatedTest":true}` for test environments); returns credential and recovery code |
| POST | `/identity/recover` | Recover stable identity and rotate credentials/codes |
| GET / DELETE | `/me` | Current identity and circle memberships, or delete personal data after transferring or deleting all owned circles |
| POST | `/groups` | Create group and owner membership |
| POST | `/groups/join` | Join using invite code and display name |
| GET / DELETE | `/groups/{id}` | Read group / owner deletes group |
| DELETE | `/groups/{id}/membership` | Leave group |
| DELETE | `/groups/{id}/members/{identityId}` | Owner removes a member |
| PUT | `/groups/{id}/owner` | Transfer ownership |
| PUT | `/groups/{id}/name` | Owner renames the group (`{"name":"..."}`, 1-80 characters) |
| PUT | `/groups/{id}/invite` | Rotate (`enabled: true`) or disable invite code |
| DELETE | `/groups/{id}/shares` | Withdraw caller's group sharing, retaining log |
| GET | `/movies/search?q=...&page=1` | Paginated TMDB search |
| GET | `/movies/upcoming?page=1` | Upcoming US theatrical releases from TMDB, cached for 24 hours per page |
| GET | `/movies/{movieId}` | Movie metadata |
| GET | `/movies/{movieId}/details` | On-demand extended details, shared seven-day backend cache |
| GET / PUT / DELETE | `/viewings/{id}` | Read current viewing, create/update, or delete with tombstone |
| GET | `/diary?cursor=...&limit=...` | Paginated personal log |
| GET | `/sync?cursor=...&limit=...` | Incremental changes, including tombstones |
| GET | `/groups/{id}/feed?cursor=...&limit=...` | Paginated current group activity |
| GET | `/groups/{id}/movies/{movieId}/stats` | Ratings, reviews, seen/not-seen |
| GET | `/groups/{id}/wrapped?membershipId=...&year=...&offsetMinutes=...` | The circle's year in review ("Wrapped") for one local calendar year; see [storage](docs/storage.md#circle-wrapped-api) |
| PUT / DELETE | `/groups/{id}/viewings/{ownerId}/{viewingId}/reaction` | Set (`{"kind":"popcorn"}`), swap, or clear your emoji reaction on a friend's shared visit; returns its `reactions` |
| PUT / DELETE | `/groups/{id}/viewings/{ownerId}/{viewingId}/comments/{commentId}` | Reply (`{"text":"..."}`, 1-500 characters) to any shared visit in your circle, including your own, or delete a reply you wrote or one on your visit; returns its `comments` |

Each visit has a client-generated ID. Writes carry a stable `mutationId`; edits/deletions also carry `expectedVersion`. Reusing a mutation identifier with different content is invalid. A version conflict must be resolved explicitly, not silently overwritten. Deleted entries cannot be resurrected; another visit needs a new ID.

Upcoming pages refresh independently, so adjacent pages can briefly reflect different TMDB update times.

Extended movie details use a separate version-1 contract (`movieId`, `schemaVersion`, `tagline`, `originalTitle`, `originalLanguage`, `usCertification`, `directors`, `cast`, `youtubeTrailerKey`, `fetchedAt`). Optional fields may be null; cast and directors may be empty. Only expanding **More details** or tapping its retry button can request this endpoint. Both apps show identity-scoped saved details immediately, reuse fresh details without networking for 30 days from `fetchedAt`, and refresh stale data on demand. A failed refresh keeps saved details visible with an inline retry; a 404 is cached as unavailable for one day without automatic retries. Extended data has a hard 180-day retention limit, including saved movies, to remain within TMDB's six-month caching restriction; expired content is removed on startup/cache access without fetching anything. Basic movie lookup, feed/list loading and hydration remain separate.

Recovery requests include `recoveryCode`, `replacementCredential`, and `replacementRecoveryCode`. The client generates and saves the replacement secrets in Keychain before sending the request. Retrying that exact attempt returns the same credentials after a lost response rather than rotating again or locking the person out. Secrets are high-entropy and bound to the existing identity; the server stores only verifiers.

Deploy the API before the multi-circle apps. `GET /me` returns `{ "identityId": "...", "group": null, "groups": [] }` for a solo log. Each `groups` entry has `id`, `name`, `ownerId`, `membershipId` (the caller's incarnation), `members` (identity ID and display name), and `joinCode` (null unless the caller owns the circle and invites are enabled). `group` is the first surviving entry in join/create order or null for older clients, **not** a server-side selection. New clients prefer `groups`, including an empty list, and use the single `group` when connecting to an older service. Duplicate joins, a full circle and exceeding five memberships return HTTP 409.

Sharing records include both group ID and membership incarnation. Leaving/removal invalidates old sharing even if the same person rejoins. A log is owned by the identity, not by the group. Group ratings use each member's latest nonempty shared rating (half-stars divided by two), so repeat visits do not overweight that person.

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
- **Settings → Show recovery code** reopens the code saved in device-only secure storage. Older iPhone installs that never saved the code still need the original copy; opening Settings does not generate or rotate a code.
- After revealing the code, **Save to Passwords** (iOS 26.2+, `ASCredentialDataManager`) and **Save to password manager** (Android Credential Manager) hand it to the system password manager as `TheaterLog recovery code · <identity ID>` for `theaterlog.app`. The identity-scoped account keeps different logs separate and lets a rotated code update the same log's entry. An older entry without an identity ID is not updated automatically. iOS needs the `webcredentials:theaterlog.app` associated domain, verified by the website's `apple-app-site-association`; Android declares the site's `assetlinks.json` in its manifest. See [Website](#website).
- An owner must transfer ownership or delete the group before leaving/deleting their identity.
- Viewing location is a home/cinema choice with an optional free-text detail (such as TV or a streaming service) or cinema name; the app does not track precise location.
- Sentry error-monitoring setup and DSN configuration are documented in [docs/sentry.md](docs/sentry.md); default PII, screenshots, replay, and request tracing are disabled.

## Website

Circle owners can share a `https://theaterlog.app/join/#code=…` invite link. On supported signed installs, the link opens the Join circle form with the code filled in; the recipient still chooses a display name and confirms. The code remains available for manual entry. If the app is not installed, the join page offers the beta downloads and lets the recipient copy the code for use after setup. An invite is valid only until the owner rotates or disables it. Treat invite links as private: anyone with the code can join.

`website/` is the static site for [theaterlog.app](https://theaterlog.app): the landing page, privacy policy, support page, and the credential association files in `website/.well-known/`. It has no build step; preview it with `python3 -m http.server 8765` from `website/`.

Homepage images in `website/images/` use the demo UI from [`store-assets/`](store-assets/README.md) and the [marketing workspace](https://github.com/jamesmontemagno/theaterlog-marketing), **not the real films in the raw captures**. When refreshing them, remove status and demo bars, keep the original controls and use only fictional titles, posters, backdrops, synopses and sample activity:

- `ios/source-captures/iphone-circle-detail.png`: *Tideglass* on the detail screen and matching review ticket.
- `ios/source-captures/ipad-circle.png`: Priya’s *The Ninth Landing* and Sam’s *Bramblewick* review rows.
- `android/source-captures/phone-diary.png`: the year and entries for *Tideglass*, *Bramblewick* and *Last Stop, Saturn*.

Keep artwork consistent across screens. Export WebP at roughly twice the display width and update the HTML dimensions and alt text. For `share.png`, resize the store generator’s `marketing_art((2400, 1260))` to 1200 × 630. Retain the app’s TMDB attribution; never publish personal data or invite codes.

The **Deploy Website** workflow (`.github/workflows/pages.yml`) validates the association JSON and publishes `website/` to GitHub Pages on pushes to `main` that touch it. One-time setup: **Settings → Pages → Source: GitHub Actions**, custom domain `theaterlog.app`, then **Enforce HTTPS**. DNS already points the apex and `www` at GitHub Pages.

- `apple-app-site-association` lists `8P95D2238B.com.refractored.theaterlog` under `webcredentials` and restricts Universal Links to `/join/`. Apple fetches it through its CDN; confirm with `curl https://app-site-association.cdn-apple.com/a/v1/theaterlog.app` after deploying.
- `assetlinks.json` grants `delegate_permission/common.get_login_creds` and `delegate_permission/common.handle_all_urls` to `com.refractored.theaterlog` with the four SHA-256 certificate fingerprints from Play Console's credential-sharing setup, including the Play app-signing and upload keys. Check it with Google's [Statement List tester](https://developers.google.com/digital-asset-links/tools/generator). Update the list if a signing key changes. Debug builds signed with another key do not automatically verify as App Links.

## Deploy to Azure

Use **Flex Consumption**, not legacy Linux Consumption: .NET 10 requires the isolated worker and is supported by Flex. Confirm availability in your chosen region:

```sh
az login
az functionapp list-flexconsumption-runtimes --location <region> --runtime dotnet-isolated
```

See Microsoft's [isolated-worker guide](https://learn.microsoft.com/azure/azure-functions/dotnet-isolated-process-guide) and [Flex Consumption support matrix](https://learn.microsoft.com/azure/azure-functions/flex-consumption-plan#supported-language-stack-versions).

The manual **Deploy Azure** workflow checks regional runtime availability, tests/publishes the backend, provisions Bicep, and deploys the compiled package.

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

To explore aggregate API activity, errors, and current totals for viewing logs, circles, and accounts in Copilot, see the [TheaterLog App Analytics canvas](./.github/extensions/theaterlog-app-analytics/README.md). Each teammate selects their Azure resources privately using their own Azure CLI sign-in.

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

This application uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB. Movie information and artwork are provided by [The Movie Database](https://www.themoviedb.org/). Review TMDB's current [API Terms of Use](https://www.themoviedb.org/api-terms-of-use), attribution/logo, and licensing requirements before distributing the app.

Extended metadata uses one TMDB request with appended credits, release dates and videos after an explicit user action. Certification is labelled **US** and is not a worldwide age rating. Trailer links open YouTube only when a valid video key is available. Region-specific streaming/watch providers are intentionally excluded from v1: adding them would require a region/freshness policy and [JustWatch attribution](https://developer.themoviedb.org/reference/movie-watch-providers). Existing TMDB logo and notice attribution remain required; see [TMDB's attribution FAQ](https://developer.themoviedb.org/docs/faq).

## License

The source code is licensed under the [MIT License](LICENSE). The license does not grant rights to use the TheaterLog name or app icon, and it does not cover third-party artwork, including movie posters and backdrops shown in screenshots or provided through TMDB. That artwork remains subject to the rights of its respective owners.