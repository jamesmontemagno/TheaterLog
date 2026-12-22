# Android wishlist sharing

The existing Circle screen has native Material **Watched | Wishlist** segments.
Wishlist cards open the existing movie details and expose the title, year and all
sharing members to TalkBack. Cards always use one column, with unlimited text.
The personal save control uses gift iconography (outlined/filled); the heart is reserved for Favorites.

Circle Wishlist cards also show a separate **Seen by** status based on authorized
full-movie circle statistics. It includes the current viewer, keeps every viewer
name in the accessibility description, and leaves the complete **Shared by**
attribution intact. A visible authoritative zero says that no crew member has
seen the movie yet; unknown, loading, offline and failed checks do not. Positive
cached results are labeled during refresh or connectivity failures.

On Log's **On Your Radar**, realized personal-wishlist cards check the full
authorized movie statistics (not the paged activity feed). A wrapping text
indicator counts the distinct other current-circle members who have actually
seen the film; TalkBack includes the count and names in the card's movie-details action.
Shared wishlist intentions and your own visits do not count.

Checks run only for visible wishlist cards, with at most three requests in
flight. They refresh on return, sync completion, wishlist/visit changes and
circle/membership/roster changes. In-memory positive results are explicitly
marked **cached** while refreshing, offline or after errors; unknown and failed
checks never claim that nobody has seen a movie. Stale responses and authorization
failures cannot update a reused card or a newer identity/membership. These reads
never publish personal saves or create visits; demo checks use the isolated demo API.
With a circle, Log's **Refresh crew viewings** action refreshes membership/session
state and explicitly retries the visible wishlist checks, without leaving the page.

Saving privately never publishes anything. Movie details offer an exact choice
of circles, with pending, confirmed and failed states and a retry for each
affected circle. Saving a selection queues explicit removals for unchecked
circles whose remote state is unknown. That state is fetched before the
mutations are prepared; offline intents can remain unprepared. Removal remains
**Waiting to remove** until acknowledged. Downloaded copies elsewhere can
remain until those devices reconnect.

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
active identity, current memberships and latest pending intents to reject stale
or conflicting actions without partially applying the selection.

The diary editor tracks the version of every linked visit copy when editing
starts. Updates and removals from the editor use those versions so newer
changes from another device are not silently replaced. Resolving a conflict
by keeping the local changes privately separates that visit from its linked
circle copies.

Demo mode includes multi-member wishlist cards and the same state/read/write
routes, including version checks and idempotent replay.

## Validation

```powershell
dotnet test maui\TheaterLog.Client.Tests
dotnet build maui\TheaterLog.App
```

Without the Android SDK/JDK (for example in a cloud sandbox), type-check the app against plain `net10.0` instead.
This needs only `dotnet workload install maui-android` and produces no runnable app:

```bash
dotnet build maui/TheaterLog.App/TheaterLog.App.csproj -c Release -p:TheaterLogCompileCheck=true
```

Client tests cover privacy, explicit sharing/removal, complete attribution across
pages, restart/paging persistence, ordered offline intentions, lost responses,
conflicts, transactional failure, schema migration, revocation, withdrawal,
identity replacement and stale membership responses.
Crew-viewing tests additionally cover zero/one/multiple viewers, deduplication,
self/current-roster filtering, partial-feed independence, unknown/offline/error
states, deletion on refresh, bounded visible requests and stale binding/scope races.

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

For Create/Join form regression coverage, install a separate non-demo test package
and open a fresh Create/Join screen with an active test identity that has no circle.
On an unlocked device or emulator, run:

```powershell
.\maui\ui\GroupSetupSmoke.ps1 -Adb 'C:\path\to\adb.exe' -Serial DEVICE -Package TEST_PACKAGE_ID
```

The script checks both mode-switch directions without submitting either form.
