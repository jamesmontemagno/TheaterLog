# Favorites product definition

**Status:** Implemented on iOS and Android with the decisions below.

Favorites are separate from the personal or circle-shared wishlist releases in [#15](https://github.com/jamesmontemagno/TheaterLog/issues/15) and [#17](https://github.com/jamesmontemagno/TheaterLog/issues/17). Favorites are private, device-local state, matching the existing wishlist persistence model. They are keyed to the active identity on that device, remain available offline, and are not uploaded or restored on another device. This is a deliberate first implementation boundary, not a circle-sharing contract.

## Product meaning

- **Wishlist / On Your Radar** means “I want to watch or rewatch this.” It is a planning list. Today it is personal, device-local, and saving a viewing removes that movie from the list.
- **Favorite** means “This movie is one of my favorites.” It records lasting appreciation, not an intention to watch. A person may favorite a movie before seeing it, after seeing it, or without ever logging a viewing.
- **Diary entry** means “I watched this on this occasion.” One movie may have several entries, each with its own date, rating, reaction, review, venue, and sharing choice.

**Invariant:** A Favorite belongs to a person and a movie, not to an individual viewing. Logging, editing, or deleting a viewing, changing a rating, or adding/removing a wishlist item does not implicitly add or remove a Favorite. Repeat visits do not create duplicate Favorites. A Favorite is not a rating, recommendation, review, or evidence that the person watched the movie.

## Privacy and circle behavior

Favorites are private to the device's active identity. They do not appear in the circle feed, shared wishlist, movie statistics, another member's view, or shared diary entries, and are not changed by creating, joining, leaving, or rejoining a circle. Sharing a viewing does not share the Favorite attached to its movie.

This follows the app's personal-diary privacy principle and keeps Favorites distinct from the explicitly shared wishlist. Shared Favorites are out of scope; adding a Favorite never publishes it.

## Entry, removal, and surfaces

Provide a dedicated, reversible “Add to Favorites” / “Remove from Favorites” action on movie details. It must not reuse or silently change the current Wishlist control. Adding/removing a Favorite changes only the Favorite state; removal is not deletion of a diary entry and needs no destructive confirmation.

**Initial surfaces:**

- Movie details: the primary place to add or remove a Favorite, whether or not the person has logged a viewing.
- Diary movie card/row: show a small, non-interactive Favorite marker when that movie is favorited. Do not make the entire row's existing edit action ambiguous.
- Favorites list: a **Favorites · N films** entry on the Diary screen opens a poster grid of every favorited movie exactly once, including movies that were never logged. Movies are ordered by title; tapping one opens the existing movie details. It has a private-to-you note and a "No Favorites yet" empty state. No new tab is added.
- Diary sorting: provide Date, Rating, and Favorites modes requested in [#11](https://github.com/jamesmontemagno/TheaterLog/issues/11).
- Wishlist / On Your Radar: keep its current watch-intent action and list semantics; do not mix Favorite state into the wishlist list.
- Circle screens and shared-viewing cards: do not show private Favorites.

The diary visit row shows a small filled heart marker for Favorites, separate from rating, reaction, and sharing status.

Favoriting a movie caches its metadata locally (like saving to the wishlist), and favorited movies are protected from metadata pruning, so the Favorites list keeps titles and posters offline and after relaunch. A movie favorited before its metadata was cached shows a placeholder after the titled movies and is refreshed when online.

## Terminology and iconography

Use **Favorite** / **Favorites** consistently for the enduring preference and keep **Wishlist** / **On Your Radar** for watch intent.

- **Favorites use a heart.** iOS uses `heart` / `heart.fill` on the movie-details toggle, diary-row marker, and Favorites list; Android uses the Material Symbols `favorite` glyph (outlined/filled) on the movie-details action, diary-row marker, and Favorites list.
- **The wishlist uses a gift.** iOS uses `gift` / `gift.fill` on the movie-details wishlist toggle, the On Your Radar empty state, wishlist sharing, and the circle Wishlist empty state; Android uses the Material Symbols `redeem` glyph in the same places.
- Neither glyph is reused for the other, and the star stays reserved for ratings. The ❤️ feed reaction is an emoji reaction, not a Favorite.
- Accessible labels name the action ("Add to Favorites" / "Remove from Favorites", "Save to wishlist" / "Remove from wishlist"); selected state is shown by fill and label, not color alone.

## Diary sorting (#11)

The **Favorites first** sort and the **Favorites list** are different: the sort only reorders logged visits (unfavorited and repeat visits still appear), while the list browses unique favorited movies, including unlogged ones. The sort does not convert the diary into a unique-movie list.

The diary remains a list of individual visits. Date seen supports newest-first and oldest-first ordering with year sections. Rating supports highest-first and lowest-first ordering across all years; unrated visits follow, with newest-seen and stable visit ID tie-breaks. Favorites keeps newest-first year sections and puts visits for favorited movies first within each year, then orders by visit date descending, last update, and stable visit ID. Sorting does not group repeat visits or change visit counts. Newest seen is the default. Sort selection is saved on the device per identity; demo mode keeps it in memory only.

## Acceptance criteria

Implemented contract:

- The meaning of Favorite is distinct from watch/rewatch intent, a viewing, and a rating.
- Favorites are private and device-local; they do not follow identity recovery to another device.
- Favorite state is independent of diary-entry creation, editing, deletion, ratings, wishlist operations, and circle membership.
- A dedicated add/remove interaction, terminology, initial surfaces, and distinct accessible icon treatment are present.
- The #11 sort modes and tie-breakers are as described above; sort selection is persisted per identity on the device.
- The main diary visit row shows a heart marker for favorited movies; the wishlist uses a gift.
- A Favorites list reachable from the Diary shows every favorited movie once, including unlogged movies, opens movie details, and works offline after relaunch.

## Implementation notes

Favorites are persisted locally per identity in both clients. No backend endpoint or sync behavior is added. Android's SQLite schema upgrades from version 1 by creating the new `favorites` table; iOS uses the identity-keyed local preferences store. Both apps expose the control on movie details, a Favorites list from the Diary, and five options in the diary sort menu, with tests for independent favorite state, sort ordering, and Favorites list contents (`FavoriteMovies` on iOS, `FavoritesPresentation` on Android). The demo seeds sample Favorites.

## Existing behavior and references

- The wishlist and Favorites are saved locally per identity in both clients; neither is a backend feature. iOS stores them in identity-keyed `UserDefaults`; Android stores them in local SQLite `wishlist` and `favorites` tables.
- Logging a viewing removes its movie from the current wishlist. That behavior is specific to watch intent and must not be copied to Favorites.
- The diary represents each viewing separately and shows its date, rating/reaction, location, and private/shared status.
- Wishlist sharing in #15/#17 is explicit per movie and circle-scoped. It does not imply a viewing, rating, or Favorite.

Relevant implementation and product references: `README.md`, `PRODUCT.md`, `docs/storage.md`, `docs/android-design.md`, `ios/App/DiscoveryViews.swift`, `ios/App/DiaryViews.swift`, `ios/App/AppModel.swift`, `maui/TheaterLog.App/Pages/MovieDetailPage.cs`, `maui/TheaterLog.App/Pages/DiaryPage.cs`, and `maui/TheaterLog.Client/LocalStore.cs`.
