# Product

<!-- impeccable:product-schema 1 -->

## Platform

ios

## Users

Small groups of friends who want to remember the movies they watched together and keep their own viewing diaries.

## Product Purpose

TheaterLog lets people record individual movie visits, reactions, ratings, reviews, dates, and venues. Each visit stays private or is shared with one of the person's private circles.

## Positioning

A private, account-free movie diary for solo record-keeping and small circles of friends. People join with an invite code; the app has no public profiles or follower network.

## Operating Context

People discover films, log a cinema or at-home visit, and optionally share it with their current group. The diary works locally and syncs when connectivity returns. A recovery code restores server-synced data without an email or password account.

## Capabilities and Constraints

- Native iOS app built with SwiftUI and SwiftData; a .NET Azure Functions API supports shared groups and sync.
- Supports repeat visits, optional half-star ratings and reviews, reactions, dates, venues, offline logging, diary export, and an animated year in review ("Wrapped") for the diary and each circle.
- No streaming integration, public profiles, followers, ads, GPS tracking, or algorithmic recommendations. Discover's Circle Matches only filters the private circle's shared 4+ star ratings to films you haven't logged. Replies to shared visits stay inside the private circle.
- Movie metadata and artwork use TMDB and require current attribution and licensing review before distribution.
- One identity can own or join five circles combined, each with up to 20 members. The active circle on this device is preselected for new visits. A visit can be shared with any set of circles; each circle gets a linked copy, and the diary shows one entry. Turning off every circle keeps it private. Switching never redirects existing or queued shares. Wishlist sharing and notification consent are independent per circle.

## Evidence on Hand

- Product behavior and constraints: `README.md`.
- Real app UI: `ios/App/DiaryViews.swift`, `ios/App/DiscoveryViews.swift`, and related SwiftUI views.
- Sample group, diary entries, and movie catalog for demo mode: `ios/Sources/TheaterLogCore/DemoCatalog.swift`.
- No customer testimonials, external endorsements, or usage benchmarks are established.

## Product Principles

- Preserve personal diary entries independently of group sharing.
- Make logging a real viewing distinct from saving or discovering a movie.
- Treat privacy and user-controlled sharing as defaults.
- Keep useful diary behavior available offline.
