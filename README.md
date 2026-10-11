# TheaterLog

A private, account-free movie diary for small friend groups. Native **iOS 26 / SwiftUI**, local **SwiftData**, and a **.NET 10 isolated Azure Functions** API backed by Azure Table Storage.

## Features

- Create/join one private group, with separate membership records for future multi-group support.
- Search TMDB, view artwork and movie details, and see who has or has not watched a movie.
- Save films to a local wishlist; they appear under On Your Radar in Log. Open a film's details before recording each viewing.
- Browse current and upcoming US theatrical releases on Discover, cached from TMDB for 24 hours per page and limited to valid release dates from 14 days ago onward in the device's local time zone; search by title for other films.
- Switch Discover to Recent Searches to revisit locally cached results from title searches; evicted movies drop out of the list, and recent results are cleared with local identity data.
- Log repeat movie viewings at home or the cinema with optional reactions, half-star ratings, reviews, date, and cinema name.
- Keep a personal diary, share with your current group, edit/delete entries, and browse recent group activity.
- Save previously loaded movies offline and synchronize a persistent mutation queue when connectivity returns.
- Recover a synced diary without email or passwords using a recovery code.
- Rotate/disable group invitations, remove members, transfer ownership, leave/delete groups, and withdraw shared data.

No streaming integration, public profiles, followers, ads, GPS tracking, comments, or recommendations.

## Repository

| Location | Purpose |
| --- | --- |
| `ios/` | Swift package, native app, SwiftData persistence, Xcode project and XcodeGen definition, tests |
| `backend/TheaterLog.Api/` | Isolated Functions host, domain services, TMDB proxy, Table Storage |
| `backend/TheaterLog.Tests/` | Backend behavior and Azurite integration tests |
| `infra/main.bicep` | Flex Consumption, storage, managed identity, monitoring, optional budget |
| `docs/storage.md` | Storage architecture, Azure Table row layout, and local persistence |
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

See [Storage architecture](docs/storage.md) for the partition and row-key layout, write concurrency, deletion cleanup, and iOS local persistence.

## Run the iOS app

Requirements: macOS and Xcode 26 or newer with an iOS 26 SDK/simulator. The Xcode project is checked in and ready to open. XcodeGen is needed only when regenerating the project after changing `ios/project.yml`.

```sh
cd ios
open TheaterLog.xcodeproj
```

To regenerate the checked-in project after editing its XcodeGen definition, install XcodeGen with `brew install xcodegen` and run `xcodegen generate` from `ios/`.

Select the **TheaterLog** scheme and an iPhone simulator. Set `THEATERLOG_API_URL` in `ios/project.yml` to the HTTPS Functions URL, including `/api/v1`, and regenerate the project (or override that build setting in Xcode). Select your Apple development team for physical-device builds. `ios/project.yml` remains the source of truth; regenerate and commit the Xcode project whenever you change the definition.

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
| GET / PUT / DELETE | `/viewings/{id}` | Read current viewing, create/update, or delete with tombstone |
| GET | `/diary?cursor=...&limit=...` | Paginated personal diary |
| GET | `/sync?cursor=...&limit=...` | Incremental changes, including tombstones |
| GET | `/groups/{id}/feed?cursor=...&limit=...` | Paginated current group activity |
| GET | `/groups/{id}/movies/{movieId}/stats` | Ratings, reviews, seen/not-seen |

Each visit has a client-generated ID. Writes carry a stable `mutationId`; edits/deletions also carry `expectedVersion`. Reusing a mutation identifier with different content is invalid. A version conflict must be resolved explicitly, not silently overwritten. Deleted entries cannot be resurrected; another visit needs a new ID.

Upcoming pages refresh independently, so adjacent pages can briefly reflect different TMDB update times.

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
- Recovery restores **server-synced** data, not unsynced edits on a lost phone. It revokes the previous device credential and rotates the recovery code.
- Save the recovery code somewhere private. Losing both it and the device credential means losing access; there is no email-based reset.
- An owner must transfer ownership or delete the group before leaving/deleting their identity.
- Viewing location is a home/cinema choice with an optional cinema name; the app does not track precise location.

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

This product uses the TMDB API but is not endorsed or certified by TMDB. Movie information and artwork are provided by [The Movie Database](https://www.themoviedb.org/). Review TMDB's current API usage, attribution/logo, and licensing requirements before distributing the app.