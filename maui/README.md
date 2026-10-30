# Android wishlist sharing

The existing Circle screen has native Material **Watched | Wishlist** segments.
Wishlist cards open the existing movie details and expose the title, year and all
sharing members to TalkBack. Cards always use one column, with unlimited text.
The personal save control uses gift iconography (outlined/filled); the heart is reserved for Favorites.

Saving privately never publishes anything. Movie details separately offer sharing
with the current named circle, removal, textual pending/confirmed/failed states
and failed-action retry. An unknown remote state is checked before preparing the
first mutation; offline intents can remain unprepared. Removal remains **Waiting
to remove** until acknowledged. Downloaded copies elsewhere can remain until those
devices reconnect.

## Persistence and concurrency

Schema 2 adds an independent SQLite `shared_wishlist` document per identity,
containing the circle and membership incarnation, paged movie/member cache,
confirmed own states and ordered wishlist intents. It does not use viewing
mutations, diary entries or feed payloads. Each prepared `PutWishlist` and UUID
is committed before transmission and retried unchanged after a lost response.
Successors for a movie wait for the predecessor's acknowledgement and use that
confirmed version. Definitive conflicts refresh `me` and own state and require
explicit retry with a new UUID; they never silently overwrite another device.

Membership loss/change, withdrawal, revocation and identity adoption invalidate
shared state and pending work without deleting private wishlist saves. Roster
changes invalidate downloaded attribution. Identity operations and wishlist
network requests are serialized and generation-guarded. Enqueueing stays local
and does not wait for network requests; transactions independently check the
active identity and current membership to reject stale responses or actions.

Demo mode includes multi-member wishlist cards and the same state/read/write
routes, including version checks and idempotent replay.

## Validation

```powershell
dotnet test maui\TheaterLog.Client.Tests
dotnet build maui\TheaterLog.App
```

Client tests cover privacy, explicit sharing/removal, complete attribution across
pages, restart/paging persistence, ordered offline intentions, lost responses,
conflicts, transactional failure, schema migration, revocation, withdrawal,
identity replacement and stale membership responses.

For the device UI smoke test, build and install a **separate demo package**:

```powershell
dotnet build maui\TheaterLog.App -p:TheaterLogDemoMode=true -p:ApplicationId=com.refractored.theaterlog.wishlisttest
adb -s DEVICE install -r maui\TheaterLog.App\bin\Debug\net10.0-android\com.refractored.theaterlog.wishlisttest-Signed.apk
.\maui\ui\WishlistSmoke.ps1 -Adb 'C:\path\to\adb.exe' -Serial DEVICE
```

The script exercises native segment selection, movie navigation, private save,
named-circle share/removal, preservation of the private save, accessible card
attribution and single-column layout/48dp segment targets at 200% font scale.
It restores the original device font scale in `finally`. It requires an unlocked
device/emulator and intentionally refuses the personal diary's package ID.
The in-memory demo resets when its process restarts.

Also manually check TalkBack reading/focus order, long circle/member names,
offline cached labels, pending actions and explicit retry with a real test
identity. The smoke test inspects the accessibility tree, not spoken TalkBack
output; real offline persistence is covered by the file-backed client tests.
