# Favorites product definition

**Status:** Product proposal for review; open questions below need answers before implementation.

Favorites are a separate future feature, not part of the personal or circle-shared wishlist releases in [#15](https://github.com/jamesmontemagno/TheaterLog/issues/15) and [#17](https://github.com/jamesmontemagno/TheaterLog/issues/17). This document defines a proposed product contract and records decisions still needed. It does not authorize or describe implementation as already approved.

## Product meaning

- **Wishlist / On Your Radar** means “I want to watch or rewatch this.” It is a planning list. Today it is personal, device-local, and saving a viewing removes that movie from the list.
- **Favorite** means “This movie is one of my favorites.” It records lasting appreciation, not an intention to watch. A person may favorite a movie before seeing it, after seeing it, or without ever logging a viewing.
- **Diary entry** means “I watched this on this occasion.” One movie may have several entries, each with its own date, rating, reaction, review, venue, and sharing choice.

**Proposed invariant:** A Favorite belongs to a person and a movie, not to an individual viewing. Logging, editing, or deleting a viewing, changing a rating, or adding/removing a wishlist item does not implicitly add or remove a Favorite. Repeat visits do not create duplicate Favorites. A Favorite is not a rating, recommendation, review, or evidence that the person watched the movie.

## Privacy and circle behavior

**Proposed default:** Favorites are private to the person. They do not appear in the circle feed, shared wishlist, movie statistics, another member's view, or shared diary entries, and are not changed by creating, joining, leaving, or rejoining a circle. Sharing a viewing does not share the Favorite attached to its movie.

This follows the app's personal-diary privacy principle and keeps Favorites distinct from the explicitly shared wishlist. If shared Favorites are ever wanted, that should be a separate, explicit sharing action and product decision; adding a Favorite must never publish it automatically.

**Open question — visibility:** Is the private-only default the intended first release, or should a person be able to explicitly share a Favorite with their current circle? If sharing is wanted, should it be a separate opt-in from diary sharing and wishlist sharing?

## Entry, removal, and surfaces

**Proposed interaction:** Provide a dedicated, reversible “Add to Favorites” / “Remove from Favorites” action on movie details. It must not reuse or silently change the current Wishlist control. Adding/removing a Favorite changes only the Favorite state; removal is not deletion of a diary entry and needs no destructive confirmation.

**Proposed initial surfaces:**

- Movie details: the primary place to add or remove a Favorite, whether or not the person has logged a viewing.
- Diary movie card/row: show a small, non-interactive Favorite marker when that movie is favorited. Do not make the entire row's existing edit action ambiguous.
- Diary sorting: provide the Favorites sort requested in [#11](https://github.com/jamesmontemagno/TheaterLog/issues/11), after this definition's behavior is agreed.
- Wishlist / On Your Radar: keep its current watch-intent action and list semantics; do not mix Favorite state into the wishlist list.
- Circle screens and shared-viewing cards: do not show Favorites under the proposed private-only default.

Whether to show a Favorite marker on the main diary card was raised in the #11 discussion. Its placement and visual prominence remain an open design question; it should not displace or be confused with the visit's rating, reaction, or sharing status.

## Terminology and iconography

Use **Favorite** / **Favorites** consistently for the enduring preference and keep **Wishlist** / **On Your Radar** for watch intent. The current wishlist action uses a heart on iOS and Android. Reuse of that heart for Favorites would make the two actions easy to confuse and is not proposed.

**Open question — symbol:** Choose a distinct favorite symbol and selected/unselected treatment in design review. A bookmark or ribbon-like mark is a candidate; the rating star is already used for visit ratings, so using it for Favorites could also be ambiguous. Android may need a new Material Symbols glyph subsetted and registered as described in [Android design](android-design.md). The icon must have an accessible “Add to Favorites” / “Remove from Favorites” label; meaning must not rely on color or fill alone.

## Diary sorting (#11)

The diary currently presents individual visits newest first, grouped by year. The Favorites sort should remain a sort of diary visits, not silently convert the diary into a unique-movie list.

**Proposed behavior:** Sort visits for favorited movies before visits for other movies, retaining the existing newest-first order within each group. The visit's rating and date remain attributes of that visit; a Favorite is a movie-level boolean and does not change ratings or visit counts.

**Open question — sorting contract:** Confirm that Favorites means “favorited movies first,” with newest-first as the tie-breaker, rather than a filter, a sort by when the Favorite was added, or grouping all visits for each movie. Confirm how this order composes with the independent rating and date sorts in #11, and whether the selected sort persists.

## Acceptance criteria for the product contract

Before implementation begins, the product owner should confirm:

- The meaning of Favorite is distinct from watch/rewatch intent, a viewing, and a rating.
- Whether a Favorite is private-only or has a separate explicit circle-sharing option.
- Whether Favorites are device-local or follow a recovered identity across devices. The current wishlist is identity-keyed local data, while diary entries sync; Favorites need an explicit persistence contract.
- That Favorite state is independent of diary-entry creation, editing, deletion, ratings, wishlist operations, and circle membership.
- The dedicated add/remove interaction, terminology, initial surfaces, and distinct accessible icon treatment.
- The #11 Favorites sort semantics, tie-breakers, interaction with date/rating sorts, and any sort-preference persistence.
- Whether the diary's main movie card shows a Favorite marker, and the marker's placement.

## Implementation work after agreement

Implementation scope depends on the persistence and visibility decisions above. Do not treat either option below as approved by this product brief.

1. **Client state and UI:** Add per-identity Favorite state to the shared client model; expose add/remove behavior and accessible status on movie details; render the agreed diary marker and sort; keep Wishlist unchanged. Implement equivalent behavior in SwiftUI iOS and .NET MAUI Android.
2. **Persistence and offline behavior:** Add local storage, identity-reset handling, demo fixtures, and tests. If Favorites must follow identity recovery across devices, define authenticated backend read/write/sync contracts and durable offline retry behavior; if they are device-local, do not add backend endpoints.
3. **Backend and lifecycle (only if synced/shared):** Define authorization, validation, idempotency, deletion/identity cleanup, and membership behavior. If Favorites remain private and identity-scoped, circle membership should not grant access or affect records. If circle sharing is approved, specify it separately rather than reusing the shared-wishlist contract.
4. **Validation and docs:** Cover independence from viewings/ratings/wishlist, repeat visits, offline/relaunch behavior, identity changes, privacy, diary sorting, and accessibility on both platforms. Update user-facing documentation only after the product decisions are approved and behavior ships.

## Existing behavior and references

- The current wishlist is saved locally per identity in both clients; it is not currently a backend feature. iOS stores it in identity-keyed `UserDefaults`; Android stores it in the local SQLite `wishlist` table.
- Logging a viewing removes its movie from the current wishlist. That behavior is specific to watch intent and must not be copied to Favorites.
- The diary represents each viewing separately and shows its date, rating/reaction, location, and private/shared status.
- Wishlist sharing in #15/#17 is explicit per movie and circle-scoped. It does not imply a viewing, rating, or Favorite.

Relevant implementation and product references: `README.md`, `PRODUCT.md`, `docs/storage.md`, `docs/android-design.md`, `ios/App/DiscoveryViews.swift`, `ios/App/DiaryViews.swift`, `ios/App/AppModel.swift`, `maui/TheaterLog.App/Pages/MovieDetailPage.cs`, `maui/TheaterLog.App/Pages/DiaryPage.cs`, and `maui/TheaterLog.Client/LocalStore.cs`.
