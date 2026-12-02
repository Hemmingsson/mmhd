# Legacy catalog inventory

From the repository root, set `INVENTORY_DATABASE` locally to an Npgsql connection string for a database using the API schema. Use an account with SELECT access. Keep the JSON local because it contains owner metadata.

```sh
dotnet build tools/catalog-inventory/command
dotnet run --no-build --project tools/catalog-inventory/command -- "$OWNER_UUID" > before.json
```

Repeat after the migration and compare the JSON. The SHA-256 fingerprint covers the owner UUID, the selected song metadata in song ID order, and artist aliases in alias ID order. Changes to other owners or unrelated playback counters do not affect it. Each run uses one repeatable-read, read-only transaction. It includes soft-deleted songs with their deletion timestamps.

Album buckets use trimmed case-insensitive album title and album artist (falling back to track artist when null). The conflict map lists differing nonblank field values. Conflicting edition identifiers, dates, years or labels flag possible editions for inspection. These are candidate groups, not definitive release matches. Per-song rows preserve raw genre strings and provider terms (including styles) in Tags, original tag snapshots and manual approval state.

## Verify on disposable PostgreSQL

Start an empty local PostgreSQL database named `vnpxop6s`. Set `INVENTORY_DATABASE` to its connection string using host `127.0.0.1`. Only the fixture command needs schema creation and write privileges.

```sh
dotnet run --project tools/catalog-inventory/tests
dotnet build tools/catalog-inventory/command
bash tools/catalog-inventory/tests/verify.sh
```
