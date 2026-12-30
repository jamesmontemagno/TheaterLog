# Storage architecture

TheaterLog has two persistence layers: the iOS and Android apps each keep a durable local copy for offline use, and the backend stores synchronized data in Azure Table Storage. The local stores are not replicas of the Azure table's physical row layout.

```mermaid
flowchart LR
    subgraph Device["iOS or Android device"]
        App["SwiftUI / .NET MAUI app"]
        Local[("SwiftData or SQLite<br/>drafts, caches, pending writes")]
        Sync["Sync worker + outbox"]
        App <--> Local
        App --> Sync
        Sync <--> Local
    end

    Sync -->|"HTTPS /api/v1"| API["Azure Functions API"]
    API --> Services["Directory, diary, group, movie services"]
    Services --> Store["IStore"]
    Store --> TableStore["TableStore"]
    TableStore --> Table[("Azure Table: TheaterLog")]

    Table --> Directory["directory partition<br/>identities, groups, invites, cleanup jobs"]
    Table --> Identity["one partition per identity<br/>diary, history, sync, sharing indexes"]
    Table --> Movies["movies partition<br/>TMDB cache"]
    Table --> Throttle["throttle partition<br/>rate-limit counters"]
    Table --> Maintenance["maintenance partition<br/>cache-sweep checkpoint"]
```

## Azure Table row shape

The backend uses one Azure table, `TheaterLog` by default. Every entity has:

| Azure field | Meaning |
| --- | --- |
| `PartitionKey` | The data namespace. Most personal rows use the identity UUID; shared directory and service data use named partitions. |
| `RowKey` | The record key. Prefixes and sortable suffixes support point lookups and range queries. |
| `Json` | The record serialized with `Json.Options` (camelCase JSON). This is the authoritative payload. |
| `Timestamp` / `ETag` | Azure-managed metadata. The ETag is used for conditional writes. |

`IStore` exposes point reads, a row-key range query within one partition, and batched writes. A query uses an inclusive lower bound and an exclusive upper bound. `TableStore` maps writes without an ETag to inserts, writes with an ETag to conditional replacements, and deletes to conditional deletes. Azure conflicts are returned to services as API conflicts.

Optional projection columns let the [analytics canvas](../.github/extensions/theaterlog-app-analytics/README.md) filter test activity and check shared activity against live circle rosters without reading credential hashes or reply text. `Write.Put` projects:

- `AutomatedTest` (boolean, only when true) from the identity's `automatedTest` flag.
- `CommentAuthorId` from a reply's `authorIdentityId`. Reaction keys already identify the reactor.
- `AuthorMembershipId`, `GroupId` and `OwnerMembershipId` from a reaction's or reply's membership incarnations, matching the visibility checks in the circle feed.

These columns are written on the source row, replaced with it and deleted with it. Older identities are untagged. Reactions and replies written before these columns existed are checked only against the visit's live share and current roster.

The test flag is self-reported at account creation only. Recovery and membership edits preserve it. It does not change the identity UUID, credentials, access, throttling, or API telemetry.

## Partitions and row-key families

| Partition key | Row-key family | Stored data |
| --- | --- | --- |
| `directory` | `i_<identityId>` | Identity ID, credential hash, recovery-code hash and ordered `memberships` array of `{ groupId, membershipId }` pairs. Raw credentials and recovery codes are not stored. |
| `directory` | `pd_<identityId>_<platformTokenHash>` | Push device token/platform, `consents` with per-kind opt-in times for each subscribed circle/incarnation, credential hash and 30-day expiry. Maximum five device registrations per identity, not per circle. |
| `directory` | `pc_<platformTokenHash>` | Current token owner's device-row key, atomically committed with registration; old identities cannot deliver to a reassigned token. |
| `directory` | `pr_<identityId>` | Device-registration cleanup marker, committed with identity deletion. |
| `directory` | `g_<groupId>` | Group state and roster, including each member's membership incarnation. The group record also contains the active invite code and its hash. |
| `directory` | `j_<inviteHash>` | Invite lookup from a hashed invite code to a group ID. |
| `directory` | `q_<...>`, `z_<identityId>` | Viewing-deletion jobs and deleted-identity cleanup markers. |
| Identity UUID | `h` | Per-identity change sequence and, during identity deletion, a flag that blocks late writes. |
| Identity UUID | `v_<viewingId>` | Current authoritative viewing, including a redacted tombstone after deletion. |
| Identity UUID | `d_<viewingId>` | Current diary listing projection. Deleted viewings are removed from this projection. |
| Identity UUID | `e_<20-digit-sequence>` | Ordered change history used by incremental sync. |
| Identity UUID | `m_<mutationId>` | Idempotency record, so a retry of the same mutation can return its prior result. |
| Identity UUID | `pn_<mutationId>` | Circle push outbox event committed with its source mutation: source/incarnation, recipient-incarnation snapshot, creation time, successful-device checkpoints, retry time and worker lease. Expires after 24 hours. No review or movie title. |
| Identity UUID | `a_<viewingId>_<sequence>` | References to that viewing's history and mutation rows, used to scrub copies after deletion. |
| Identity UUID | `s_...`, `t_...`, `r_...` | Denormalized viewing rows indexed for group feeds, per-movie seen/review queries, and latest ratings. Keys include the group and membership incarnation. |
| Identity UUID | `w_<groupId>_<membershipId>_s_<10-digit-movieId>` | Versioned shared-wishlist state, including unshared tombstones. Independent of private wishlist and viewing data. |
| Identity UUID | `w_<groupId>_<membershipId>_a_<10-digit-movieId>` | Active wishlist index; removed atomically with unsharing. |
| Identity UUID | `w_<groupId>_<membershipId>_n_<10-digit-movieId>` | Current wishlist-addition mutation ID, preserved across redundant shared saves and removed on unshare. Fences push events from earlier remove/re-add cycles. |
| Identity UUID | `w_<groupId>_<membershipId>_m_<mutationId>` | Exact wishlist mutation fingerprint and original result for safe lost-response retries. |
| Identity UUID | `wf_<groupId>_<membershipId>` | Small permanent retirement fence blocking late writes during bounded cleanup. |
| `directory` | `wc_<identityId>_<membershipId>` | Retired wishlist-incarnation cleanup job, committed with membership revocation. |
| Identity UUID | `k_<viewingId>_<reactorIdentityId>` | A circle member's emoji reaction to this identity's shared viewing (one per reactor), with the reactor's and owner's membership incarnations. Lives in the **owner's** partition. |
| Identity UUID | `c_<viewingId>_<commentId>` | A circle member's reply to this identity's shared viewing (the owner may reply too), with the author's and owner's membership incarnations, trimmed text (1-500 characters), and server creation time. `commentId` is a client-generated lowercase UUID. Lives in the **owner's** partition. |
| `directory` | `cc_<identityId>_<membershipId>` | Retired-membership reply cleanup job, committed with membership revocation: the owners still to sweep and a resume key. |
| `movies` | `movie_<id>`, `upcoming_us_<page>`, `search_<hash>` | TMDB response cache entries with expiration times. Oversized responses are not cached. |
| `movies` | `details_v1_<id>` | Compact version-1 extended details with a seven-day expiry; JSON `null` represents a one-day unavailable marker. Raw appended TMDB JSON is never persisted. |
| `movies` | `details_lock_<id>` | Short, conditional-write lease for an extended-details cache fill. Uses the same `CacheValue` envelope as cache rows so maintenance can reclaim abandoned leases. |
| `throttle` | `<category>_<keyHash>` | Rate-limit counter and time window. |
| `maintenance` | `movieCache` | Cursor checkpoint for the bounded movie-cache expiration sweep. |
| `maintenance` | `pushCursor` | Last scanned directory identity key for the bounded push worker, which runs every five minutes. |

The identity partition is the unit of diary storage and querying. Prefixes make it possible to read a page or index with a row-key range instead of scanning all records. The `s_`, `t_`, and `r_` rows duplicate viewing JSON intentionally: Azure Table Storage does not provide relational joins or arbitrary secondary indexes.

### Extended movie cache fills

Only authenticated `GET /movies/{id}/details` invokes the extended TMDB lookup; it shares the identity's existing movie rate bucket and the global `tmdbUpstream` throttle. Basic lookups, lists, search, upcoming pages and client background hydration never request appended details. Successful responses include `movieId`, `schemaVersion: 1`, `fetchedAt`, optional tagline/original title/language/US certification/YouTube trailer key, up to five directors and ten cast members. Strings and image paths are bounded and validated before serialization. The complete stored envelope is limited to 30,000 UTF-16 characters, below Azure Table's 64 KiB string-property limit.

A worker acquires the per-movie lease using an insert or ETag-conditional replacement, then rechecks the cache. Contending workers wait for the shared result for a bounded interval and surface a temporary-unavailable error if still busy. Cache publication and lease removal commit together; the lease ETag fences a late worker. An expiration sweep racing the old cache replacement retries the same mapped result, not HTTP. A crashed worker's lease expires after 30 seconds; upstream HTTP is limited to 12 seconds. This prevents ordinary concurrent duplicate fills across identities and function instances, but cannot guarantee exactly-once upstream execution if a process crashes after HTTP succeeds and before the cache commits. Transient errors are not cached and do not loop; 404 results are cached for one day. Identifier-free `movies.details` and `movies.details.upstream` events distinguish endpoint traffic from actual upstream attempts.

## Write, conflict, and deletion behavior

For a viewing mutation, the service checks the client's `expectedVersion`, reads the current rows, and submits the new canonical record, sequence head, history, idempotency record, diary projection, and affected indexes in a single-partition transaction. A storage ETag protects against concurrent writes; the viewing `Version` is the separate app-level value sent by the client. A stable `mutationId` makes safe retries possible.

Transactions cannot span partitions. Group membership and invite data are kept together in `directory`; diary data and its indexes are kept together in each identity partition. Operations that need to touch both areas use staged work rather than pretending to be one atomic transaction. Viewing deletion records a job in `directory`, writes a redacted tombstone in the owner's partition, removes live projections and sharing indexes, and cleans historical copies. Identity deletion revokes access first, then purges that identity's partition in bounded cleanup batches.

An identity can have five circles total. The identity reference and group roster must agree on identity, group and membership incarnation. Legacy identity rows with no `memberships` use the original `groupId` and the live roster's incarnation. Membership changes write the array and clear the legacy field. An empty array is authoritative. Create/join retries re-read the identity and roster after ETag conflicts; adding or retiring a membership updates both projections atomically. Withdrawing shares replaces only that incarnation, preserving membership order.

Deleting a circle removes its invite, updates each identity and queues two cleanup jobs per member (at most 62 writes). Identity deletion checks ownership in **every** circle before committing anything; it removes the identity, queues its purge and push cleanup, updates each roster and queues the two retirement jobs per circle (at most 18 writes). Both fit a single directory transaction. Membership incarnations are part of share-index keys. Leaving and rejoining creates a new incarnation, so old shared rows are not returned as part of the new membership. Group queries read member partitions and recheck the live roster before returning results.

Log and wishlist push events use the source transaction and stable mutation ID, not a best-effort post-save enqueue. Reply events commit atomically with the reply in the visit owner's partition and use a deterministic ID derived from visit and reply IDs. Delivery claims an event with an ETag-conditional three-minute lease, then rechecks the live source, actor and recipient memberships, device consent, credential generation and token ownership before each send. Alert names and titles are resolved at delivery and aren't copied into outbox rows. Success checkpoints prevent ordinary retry duplicates; a crash after provider acceptance can resend. Device registration uses an atomic directory transaction that guards the unchanged identity and group rows, so recovery/deletion/membership changes cannot race a stale registration into eligibility. Expired/retired registrations are removed by the cursor worker; identity deletion queues cleanup independently of the private partition purge. See [push policy and provisioning](push-notifications.md).

## Circle feed reads

The feed retains cursor pagination (default 30, maximum 100 items). Member share-index queries run with at most eight concurrent operations, reading at most `limit + 1` rows per member before merging in activity-key order and rechecking the live roster. Only the selected page is enriched: distinct movie metadata is prefetched with the same concurrency cap, then up to eight visits at a time load their reactions and replies. Each visit reads reactions and replies sequentially, keeping storage concurrency capped at eight. Indexed result slots preserve ordering and cursor boundaries regardless of completion order.

Per-movie statistics reuse the bounded page-enrichment path. Missing or temporarily unavailable movie metadata still produces a "Movie unavailable" placeholder without hiding the visit. Storage rows, response shapes, page sizes, and cursor formats are unchanged.

## Circle Matches API

`GET /groups/{groupId}/matches?membershipId={membershipId}&limit=30&cursor=...` returns
`{ "items": [{ "movie": { ... }, "ratings": [{ "identityId": "...", "displayName": "...", "ratingHalfStars": 9 }], "latestAt": "..." }], "nextCursor": null }`.
It shares the authenticated 60-per-minute movie bucket. No new rows are written: each request reads every other live member's complete `r_<groupId>_<membershipId>_` rating index (all rated, currently shared, non-deleted visits under that incarnation) and the caller's `d_` diary rows, in batches of 1000 with at most eight member queries in flight. Visits rated at least 8 half-stars qualify. Movies with any active caller visit, private ones included, are excluded; the live roster and the caller's membership incarnation are rechecked after the reads, so departed or rejoined members contribute nothing from old incarnations. Each movie appears once with every member's best qualifying rating, ordered by rating then roster order. Pages are ordered by newest qualifying `updatedAt`, then movie ID; only the returned page fetches movie metadata, with the usual "Movie unavailable" fallback. Cursors are scoped to the circle and caller membership incarnation. Because the full history is re-read per page, cost grows with the circle's rated history; this suits small private circles, and a materialized index would be needed for much larger histories.

## Circle Wrapped API

`GET /groups/{groupId}/wrapped?membershipId={membershipId}&year=2026&offsetMinutes=-300` returns the circle's year in review (`shared/TheaterLog.Contracts/WrappedModels.cs`): `year`, `visits`, `films`, `months` (12 counts, January first), `cinemaVisits`, `homeVisits`, `cinemas` and `homeWays` (top 3 `{ "name", "count" }` each), `ratedVisits`, `averageRating` (stars), `topRated` and `mostWatched` (top 5 `{ "movie", "visits", "viewers", "ratings", "averageRating" }`), `reactions` (the loggers' own reaction keys), `reviews`, `first` and `latest` (`{ "movie", "seenDate", "displayName" }`), `members` (`{ "identityId", "displayName", "visits", "films", "averageRating", "favorite" }` ranked by visits, films, then roster order), `emojiReactions`, `replies` and `mostTalkedAbout` (a feed item). `minutes` and `genres` are always null for a circle; the diary Wrapped computes them on the device.

`year` is required (1900–2200). `offsetMinutes` (−840…840, default 0) is the caller's UTC offset on January 1 of that year, so year and month boundaries follow the caller's local calendar. Requests share the authenticated 60-per-minute movie bucket and reauthorize the caller's membership incarnation (stale incarnation: 409; outsiders: 403). No rows are written. Each current member's `s_<groupId>_<membershipId>_` share index is read in full and filtered by seen date (batches of 1000, at most eight member queries in flight). Reactions (`k_`) and replies (`c_`) are read only for members with visits that year and counted with the same visibility rules as the feed. The live roster is rechecked after the reads, so departed or rejoined members contribute nothing from old incarnations. Ratings use each person's best rating of a film, averaged across people. "Most watched" only lists films with more than one visit, ranked by distinct people then visits. Visits without a location count as cinema visits but not as a named cinema. Home visits use the apps' `Home` / `At home` / `At home · <detail>` locations. Only ranked films, member favorites, first/latest and the most-talked-about visit fetch movie metadata, with the usual "Movie unavailable" fallback. As with Circle Matches, cost grows with the circle's shared history, which suits small private circles.

## Circle wishlist API

The private device wishlist is never uploaded implicitly. Sharing does not create a viewing or affect statistics.

`GET /groups/{groupId}/wishlist?membershipId={membershipId}&limit=30&cursor=...` returns
`{ "items": [{ "movie": { ... }, "members": [{ "identityId": "...", "displayName": "..." }] }], "nextCursor": null }`.
Pages are ordered by ascending numeric movie ID. Each page fans out over at most 20 current member partitions, takes at most `limit + 1` active rows per member, merges distinct movie IDs, and point-reads every current member for the selected IDs. Consequently a movie appears once and contains every sharing member even when their independent pages differ. Cursors are scoped to the caller's circle and membership incarnation. Concurrent additions before an already-consumed cursor require refreshing from the start, as with the existing live feed.

Fan-out queries and movie attribution/metadata work use bounded concurrency (at most eight operations at once), while preserving numeric result order and the final live-membership check. Active shares are re-read rather than trusting earlier query candidates, so a removal during pagination is not reintroduced from the candidate cache.

`GET /groups/{groupId}/wishlist/{movieId}?membershipId={membershipId}` returns the caller's
`{ "movieId": 42, "membershipId": "...", "shared": false, "version": null }` when never shared, or its current versioned state.
`PUT /groups/{groupId}/wishlist/{movieId}` accepts
`{ "membershipId": "...", "shared": true, "expectedVersion": null, "mutationId": "<UUID>" }`
and returns that state with a new UUID version. Unsharing uses the same route with `shared: false`.
Clients must persist and replay the exact prepared payload until confirmed; a version conflict requires an explicit refresh/retry, not overwriting another device's changes. Reusing an ID with a different payload is a conflict. Replaying a successful add after a later removal returns the original receipt without resurrecting the share.

Every wishlist read/write reauthorizes the active incarnation, including receipt replay. Membership withdrawal rotates the incarnation; leave, removal, deletion, and identity deletion revoke the roster first. Their atomic directory writes queue bounded cleanup. Maintenance fences the old incarnation in the identity partition, serialized with writers through the identity head ETag, then removes up to 100 old rows per job per tick and finally removes the job. Only the small fence remains; stale requests cannot recreate retired data. Shared-wishlist writes do not advance the diary change sequence.

## Viewing reactions

The initial reaction write also queues a push event in the same transaction, addressed only to the log owner. The reaction row and event share an instance ID. Changing the emoji preserves the instance ID without creating a new event; deleting and re-adding creates a different ID. Delivery checks the ID against the live reaction before including its emoji.

Emoji reactions (`k_` rows) are written by another member into the log owner's partition, in one transaction with a conditional, unchanged rewrite of the owner's `v_<viewingId>` row. That ETag guard makes a reaction fail if it races an edit, unshare, deletion, or identity purge, and reactions never touch the owner's `h` sequence or sync history. A reaction is returned only while the reactor's membership incarnation is live and its recorded owner incarnation and group match the viewing's current share; display names come from the live roster. A viewing mutation that deletes the log or changes its share target removes its `k_` rows in the same transaction, and viewing-deletion jobs sweep any remainder.

## Viewing replies

Replies (`c_` rows) follow the reaction model: any current member, including the log's author, writes into the owner's partition in one transaction with the same conditional, unchanged rewrite of `v_<viewingId>`, so a reply cannot land after an edit, unshare, deletion, or identity purge and never touches the owner's `h` sequence or sync history. That guard also serializes concurrent replies. `PUT .../comments/{commentId}` is idempotent: retrying the same author and text replays, while reusing the ID for anything else is a conflict. Replies are immutable; the reply's author or the log's author may delete one, and deleting a missing reply succeeds.

A reply is returned only while its author's membership incarnation is live and its recorded owner incarnation and group match the viewing's current share, oldest first, with display names from the live roster. Each log keeps at most 30 `c_` rows: posting prunes replies that can no longer be shown (departed authors or an earlier share) in the same transaction, and a full thread rejects new replies with `409 comment_limit`. The bound lets a viewing mutation that deletes the log or changes its share target remove every `c_` row in the same transaction as its reactions; viewing-deletion jobs sweep any remainder. Every membership retirement (leaving, removal, unshare-all, group deletion, or identity deletion) also queues a `cc_` job in the same directory transaction; the maintenance timer then erases, in bounded pages that resume across runs, the replies that incarnation wrote on the roster's visits and the replies on the member's own visits shared under it, so reply text does not outlive the membership.

## Circle selection and local persistence

The selected circle belongs to the device and identity, not the directory. The clients distinguish selection from the complete membership list. Switching can change which cached feed is visible but must not invalidate another active membership's shares or pending work. The diary and its sync cursor remain identity-wide. Feed pages, wishlist snapshots, pending share destinations and notification choices are scoped by circle and membership incarnation. A retired membership cannot be used by a later rejoin.

Clients store each synced visit's server audience (group and membership incarnation) unchanged, even when the local directory doesn't list it yet. A visit is presented and edited as shared only while that membership is live; otherwise it appears private and may be shared again.

A visit shared with several circles is stored as one viewing per circle, each a normal single-audience row. The copies carry the same optional `shareSetId` (a UUID). Clients collapse them into one diary entry and plan edits to reuse the copy already shared with each chosen circle. Added circles get new viewing IDs, and copies for removed circles are deleted. Feeds, reactions, replies, and pushes stay per copy. On iOS, a visit pulled for an unknown membership triggers another directory read, so a circle joined on another device is recognized in the same sync.

The editor captures each linked copy's version when it opens, so a background sync cannot silently change the version the user is editing. Keeping a conflicting edit privately clears both its audience and `shareSetId`, so the recovered visit is independent of the remaining shared copies.

### iOS local persistence

`LocalStore` in `ios/App/Persistence.swift` uses SwiftData for viewing drafts, cached movie metadata, cached feed items, pending writes, and account state. The pending write is saved with the local draft, allowing changes to survive offline periods and app restarts. Prepared mutations retain the exact payload, `mutationId`, and expected version when retried.

The device credential and any recovery code returned during identity creation or recovery are kept together in a device-only Keychain item. Older records may have no code. The wishlist, Favorites, and recent search IDs are stored in identity-scoped `UserDefaults` entries. Favorites are private and device-local, matching the wishlist's current persistence model; they are independent of viewings and are not uploaded or shared. Resetting private identity data clears local diary, pending writes, movie/feed caches, wishlist, Favorites, recent searches, group state, and sync cursor. Demo mode uses an in-memory store and does not use real credentials or the network.

`AccountState.groupData` encodes the circle directory, selection and per-membership feed cursors; an older encoded `Group` becomes a one-entry directory. Circle wishlist data is separate from the viewing outbox. `LocalStore` atomically persists a protected JSON array of snapshots containing the identity/circle/membership scope, paged movie/member cache, caller states and pending share intents. It can also read a single existing snapshot. An unprepared offline intent obtains the current server version before preparing its mutation; prepared requests retain the exact payload and mutation ID until confirmed. Conflicts require an explicit retry. Membership changes and withdrawal invalidate only the affected snapshots and intents without removing the private wishlist. Identity and membership guards prevent stale requests from adopting another scope's results; demo snapshots remain in memory.

Extended details live in a separate SwiftData `CachedExtendedDetails` model keyed by identity ID and movie ID, with a schema version, encoded `CachedMovieDetails` value and last-access timestamp. The local JSON preserves the full precision of `fetchedAt` and the optional unavailable-until timestamp so cache writes do not shift expiry deadlines. Existing ISO-8601 cache entries remain readable, and the API still uses ISO-8601. AppModel shares an in-flight request per identity, account generation and movie; it checks identity/generation again before saving. Private-data reset, identity replacement and deletion clear these rows with the existing caches. Demo mode seeds sample details only in its in-memory container.

### Android local persistence

`LocalStore` in `maui/TheaterLog.Client/LocalStore.cs` is a versioned sqlite-net database at `theaterlog.db3` in app-private storage; Android backup is disabled. Every public mutation runs in one SQLite transaction, and every row except `meta` and `account` is keyed by identity, so data from another identity is never adopted or erased implicitly.

| Table | Contents |
| --- | --- |
| `meta` | Schema version. A newer version than the app understands is refused rather than overwritten. |
| `account` | Active identity, an in-progress adoption marker, and the revoked flag. |
| `identity_scope` | Circle memberships, device selection and diary sync state. |
| `viewings` | Local value and last server value of each visit (including tombstones), indexed by seen date and movie. |
| `outbox` | Ordered pending saves/deletes with their exact payload, `mutationId`, expected version, attempts, backoff time, and last error. |
| `movies` | TMDB metadata cache (one-day lifetime, 200-entry limit, unavailable markers). |
| `movie_details` | Identity/movie-keyed version-1 extended JSON, server fetch time, freshness/unavailable expiry and last-access timestamp. Separate from basic metadata and hydration. |
| `feed` | Cached circle feed pages scoped by sharing signature. |
| `circle_wishlist` | A shared wishlist cache, outbox and pending count per identity, circle and membership incarnation. |
| `wishlist`, `favorites`, `recent_results` | Private wishlist, movie Favorites, and recently opened search results. Favorites are local-only and do not enter the viewing outbox or circle feed. |
| `drafts` | Unsaved editor drafts, restored after the app is killed. |

Schema 2 also persists the circle wishlist in its own scoped state, page cache and outbox, independent of viewing mutations. Explicit share/remove intents commit locally before networking. Prepared payloads and mutation IDs survive relaunch and lost responses; pending state is not confirmation. Membership-incarnation changes invalidate the shared cache and outbox, preserve private saves and guard delayed responses. Native Circle pages consume grouped movie/member results instead of interpreting them as watched activity.

Schema 3 adds `movie_details` without changing diary or outbox payloads. ClientSession shares extended requests per identity/account generation/movie and serializes result commits with identity administration so delayed results cannot recreate deleted or replaced caches. Switching to another identity clears extended-detail caches, while preserving quarantined private diaries; explicit identity deletion removes its details rows. Demo mode serves sample extended details through the in-process backend without real HTTP.

Schema 4 upgrades the selected circle and its feed cursor to `identity_scope.DirectoryJson`, rekeys cached feed rows by sharing signature, owner and visit, and moves the matching `shared_wishlist` snapshot into `circle_wishlist` in the same SQLite transaction. The diary sync cursor and prepared mutations are not rewritten.

### Extended-detail freshness and retention on both clients

Opening a movie, scrolling, background sync and list hydration do not fetch extended details. The separate **More details** expansion reads durable cached data immediately, then requests only missing/stale data. Successful data stays fresh for 30 days from the backend's `fetchedAt`; server-cache hits do not artificially reset that timestamp. Failures keep the saved copy visible with an inline manual retry. A one-day 404 marker suppresses repeat lookups and retains any previously saved copy; no timer or retry loop requests extended data.

Extended-detail pruning is identity-scoped and independent of basic metadata. Live diary entries, pending viewing writes, Favorites and the private wishlist protect their referenced movies; Android also protects persisted editor drafts. The remaining entries are capped at 200, newest last-access first (movie ID breaks ties). Removing a saved reference makes its details eligible for later pruning. These are device-local caches, never synchronized or copied between identities.

The [TMDB API Terms of Use, section 1.C](https://www.themoviedb.org/api-terms-of-use) prohibit caching content for longer than six months. Extended details therefore have a conservative **180-day hard retention limit from `fetchedAt`**, regardless of protected references or offline status. Startup, cache reads and pruning remove expired payloads without network requests; a still-fresh unavailable marker may remain but cannot retain that old payload. No cache-age timer triggers a fetch. Users must explicitly reopen the section to fetch replacement data after expiry. This retention ceiling applies to the new extended-details cache; it does not change the existing basic metadata behavior.

A visit and its outbox entry commit together, so every change works offline. The sync worker sends entries in order, reuses the stored `mutationId` on retries, and applies the server's change feed through the sync cursor. A version conflict, or an edit to a visit deleted elsewhere, keeps both values and appears under **Resolve changes**; nothing is silently overwritten.

The credential and recovery code are stored together in MAUI `SecureStorage` (Android Keystore). Adopting an identity writes an adoption marker before the secure-storage write and completes it afterward, so an interrupted adoption is finished or rolled back on next launch. Settings can show the saved recovery code again; the screen that shows it blocks screenshots. Earlier Android prototype data (such as `diary.json`) is not migrated because no Android release has shipped.

Android demo mode opens the same store at `:memory:` with an in-memory vault and an in-process backend, so it never touches the real diary, secure storage, or the network.

## Configuration and source of truth

`TableStore` uses `TABLE_NAME` (default `TheaterLog`) and either:

- `TABLE_SERVICE_URI` with `DefaultAzureCredential` (the deployed Functions app uses its managed identity); or
- `AzureWebJobsStorage` as a storage connection string (commonly `UseDevelopmentStorage=true` for Azurite).

Table auto-creation is enabled for Azurite or when `TABLE_AUTO_CREATE=true`. The Bicep template creates the production table. See the [backend run instructions](../README.md#run-the-backend) for local setup.

Implementation references: `backend/TheaterLog.Api/Storage.cs`, `DirectoryService.cs`, `DiaryService.cs`, `GroupQueries.cs`, `Movies.cs`, and `MovieCacheMaintenance.cs`; client persistence and sync live in `ios/App/Persistence.swift`, `ios/App/AppModel.swift`, and `ios/Sources/TheaterLogCore/Outbox.swift` on iOS, and in `maui/TheaterLog.Client/LocalStore.cs` and `ClientSession.Sync.cs` on Android.
