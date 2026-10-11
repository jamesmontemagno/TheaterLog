---
applyTo: "backend/**/*.cs"
---

# Backend instructions

- This is a .NET 10 isolated Azure Functions API. Keep HTTP routing and request/response concerns in `HttpApi`; put domain behavior in services and register dependencies in `Program.cs`.
- Use `IStore` for persistence. Keep Azure Table SDK details in `TableStore`; production code should not access `TableClient` directly.
- Treat partition keys, row-key prefixes/ranges, and JSON payloads as storage contracts. Table transactions are partition-scoped: batch only writes for one partition, and update or remove every affected projection/index when changing a record.
- Preserve conditional-write behavior with ETags, app-level `ExpectedVersion`, and stable `MutationId` values. Keep retries idempotent and conflicts visible; do not silently overwrite or resurrect deleted viewings.
- Preserve authorization and privacy invariants, especially group membership incarnation checks, tombstones, redaction, and staged cleanup across partitions.
- Serialize API and stored JSON with `Json.Options`; return expected failures using `ApiException` so the HTTP layer can map them consistently. Do not expose credentials, recovery codes, invite codes, or private viewing text in logs or error messages.
- Add focused xUnit tests. Use `Fixture` and `MemoryStore` for domain behavior; use the opt-in Azurite test for actual Azure Table transaction and query behavior when storage semantics change.
- Validate backend changes with `dotnet test backend/TheaterLog.slnx --configuration Release`. For Bicep changes, run `az bicep build --file infra/main.bicep --outfile /tmp/theaterlog-infra.json`.
- Keep credentials and environment-specific settings out of source control. Update `docs/storage.md` when the storage contract or row layout changes.
