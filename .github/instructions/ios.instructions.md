---
applyTo: "ios/**/*.swift"
---

# iOS app instructions

- This is a native SwiftUI app, not a web frontend. The app lives in `ios/App`; shared, platform-light domain models, wire encoding, networking, and mutation rules live in `ios/Sources/TheaterLogCore`.
- Keep `AppModel` as the main-actor app state/orchestration layer and `LocalStore` as the SwiftData persistence boundary. Prefer testable domain logic in `TheaterLogCore` over putting business rules in views.
- Preserve local-first behavior: save a viewing draft and its pending mutation together; once prepared, retry the exact mutation payload and ID. Keep version conflicts explicit and deletion tombstones non-resurrectable.
- Keep the client-server wire contract aligned with `backend/TheaterLog.Api/Models.cs`: preserve camelCase field names, explicit nullable fields, ISO-8601 dates, `expectedVersion`, and `mutationId`. Cover contract changes with tests on both sides.
- Store device credentials through `KeychainVault`, not SwiftData, `UserDefaults`, logs, or UI state. Preserve identity-scoped private caches and their clearing behavior when the identity or membership changes.
- Preserve demo and test isolation. Demo mode must remain in-memory and avoid real credentials or network access; UI tests should use the existing isolated launch arguments and fixtures.
- Follow Swift 6 concurrency and the existing SwiftUI design components/tokens in `ios/App/Design.swift`. Keep views accessible and use existing presentation patterns for loading, offline, conflict, and error states.
- Add core behavior tests under `ios/Tests/TheaterLogCoreTests` using Swift Testing; add SwiftData/app tests under `ios/AppTests` and UI flows under `ios/UITests`.
- Run `swift test --package-path ios` for portable core changes. For app/persistence/UI changes, also run the Xcode test scheme as documented in the README; `ios/project.yml` is the source of truth for generated Xcode project configuration.
