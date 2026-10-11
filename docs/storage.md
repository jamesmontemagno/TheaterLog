# Storage architecture

TheaterLog has two persistence layers: the iOS app keeps a durable local copy for offline use, and the backend stores synchronized data in Azure Table Storage. The local store is not a replica of the Azure table's physical row layout.

```mermaid
flowchart LR
    subgraph Device["iOS device"]
        App["SwiftUI app"]
        Local[("SwiftData<br/>drafts, caches, pending writes")]
        Sync["AppModel sync worker"]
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
| `Json` | The record serialized with `Json.Options` (camelCase JSON). Domain types are not separate Azure tables or columns. |
| `Timestamp` / `ETag` | Azure-managed metadata. The ETag is used for conditional writes. |

`IStore` exposes point reads, a row-key range query within one partition, and batched writes. A query uses an inclusive lower bound and an exclusive upper bound. `TableStore` maps writes without an ETag to inserts, writes with an ETag to conditional replacements, and deletes to conditional deletes. Azure conflicts are returned to services as API conflicts.

## Partitions and row-key families

| Partition key | Row-key family | Stored data |
| --- | --- | --- |
| `directory` | `i_<identityId>` | Identity ID, credential hash, recovery-code hash, and current group ID. Raw credentials and recovery codes are not stored. |
| `directory` | `g_<groupId>` | Group state and roster, including each member's membership incarnation. The group record also contains the active invite code and its hash. |
| `directory` | `j_<inviteHash>` | Invite lookup from a hashed invite code to a group ID. |
| `directory` | `q_<...>`, `z_<identityId>` | Viewing-deletion jobs and deleted-identity cleanup markers. |
| Identity UUID | `h` | Per-identity change sequence and, during identity deletion, a flag that blocks late writes. |
| Identity UUID | `v_<viewingId>` | Current authoritative viewing, including a redacted tombstone after deletion. |
| Identity UUID | `d_<viewingId>` | Current diary listing projection. Deleted viewings are removed from this projection. |
| Identity UUID | `e_<20-digit-sequence>` | Ordered change history used by incremental sync. |
| Identity UUID | `m_<mutationId>` | Idempotency record, so a retry of the same mutation can return its prior result. |
| Identity UUID | `a_<viewingId>_<sequence>` | References to that viewing's history and mutation rows, used to scrub copies after deletion. |
| Identity UUID | `s_...`, `t_...`, `r_...` | Denormalized viewing rows indexed for group feeds, per-movie seen/review queries, and latest ratings. Keys include the group and membership incarnation. |
| `movies` | `movie_<id>`, `upcoming_us_<page>`, `search_<hash>` | TMDB response cache entries with expiration times. Oversized responses are not cached. |
| `throttle` | `<category>_<keyHash>` | Rate-limit counter and time window. |
| `maintenance` | `movieCache` | Cursor checkpoint for the bounded movie-cache expiration sweep. |

The identity partition is the unit of diary storage and querying. Prefixes make it possible to read a page or index with a row-key range instead of scanning all records. The `s_`, `t_`, and `r_` rows duplicate viewing JSON intentionally: Azure Table Storage does not provide relational joins or arbitrary secondary indexes.

## Write, conflict, and deletion behavior

For a viewing mutation, the service checks the client's `expectedVersion`, reads the current rows, and submits the new canonical record, sequence head, history, idempotency record, diary projection, and affected indexes in a single-partition transaction. A storage ETag protects against concurrent writes; the viewing `Version` is the separate app-level value sent by the client. A stable `mutationId` makes safe retries possible.

Transactions cannot span partitions. Group membership and invite data are kept together in `directory`; diary data and its indexes are kept together in each identity partition. Operations that need to touch both areas use staged work rather than pretending to be one atomic transaction. Viewing deletion records a job in `directory`, writes a redacted tombstone in the owner's partition, removes live projections and sharing indexes, and cleans historical copies. Identity deletion revokes access first, then purges that identity's partition in bounded cleanup batches.

Membership incarnations are part of share-index keys. Leaving and rejoining creates a new incarnation, so old shared rows are not returned as part of the new membership. Group queries read member partitions and recheck the live roster before returning results.

## iOS local persistence

`LocalStore` in `ios/App/Persistence.swift` uses SwiftData for viewing drafts, cached movie metadata, cached feed items, pending writes, and account state. The pending write is saved with the local draft, allowing changes to survive offline periods and app restarts. Prepared mutations retain the exact payload, `mutationId`, and expected version when retried.

The device credential is kept separately in Keychain. The wishlist and recent search IDs are stored in identity-scoped `UserDefaults` entries. Resetting private identity data clears local diary, pending writes, movie/feed caches, wishlist, recent searches, group state, and sync cursor. Demo mode uses an in-memory store and does not use real credentials or the network.

## Configuration and source of truth

`TableStore` uses `TABLE_NAME` (default `TheaterLog`) and either:

- `TABLE_SERVICE_URI` with `DefaultAzureCredential` (the deployed Functions app uses its managed identity); or
- `AzureWebJobsStorage` as a storage connection string (commonly `UseDevelopmentStorage=true` for Azurite).

Table auto-creation is enabled for Azurite or when `TABLE_AUTO_CREATE=true`. The Bicep template creates the production table. See the [backend run instructions](../README.md#run-the-backend) for local setup.

Implementation references: `backend/TheaterLog.Api/Storage.cs`, `DirectoryService.cs`, `DiaryService.cs`, `GroupQueries.cs`, `Movies.cs`, and `MovieCacheMaintenance.cs`; client persistence and sync live in `ios/App/Persistence.swift`, `ios/App/AppModel.swift`, and `ios/Sources/TheaterLogCore/Outbox.swift`.
