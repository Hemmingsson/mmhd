using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Auth;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Catalog.Selection;

internal static class ProfileLocks
{
    private sealed record StoredLock(string Field, string Value, long Revision);

    // The profile endpoint also runs against installations predating the owner-lock migration.
    private static async Task<bool> AvailableAsync(MusicHoarderDbContext db, CancellationToken ct) =>
        db.Database.IsNpgsql() && await db.Database.SqlQueryRaw<bool>(
            """SELECT to_regclass('catalog_profile_locks') IS NOT NULL AS "Value" """).SingleAsync(ct);

    internal static async Task<IResult> ApplyAsync(IResult result, string kind, Guid owner,
        MusicHoarderDbContext db, CancellationToken ct)
    {
        if (owner == Guid.Empty || result is not IValueHttpResult { Value: LibraryProfile profile }
            || profile.CatalogId is not int id || !await AvailableAsync(db, ct)) return result;
        var locks = await db.Database.SqlQuery<StoredLock>($"""
            SELECT field AS "Field", value AS "Value", revision AS "Revision"
            FROM catalog_profile_locks WHERE owner_id = {owner} AND kind = {kind} AND catalog_id = {id}
            """).ToListAsync(ct);
        if (locks.Count == 0) return result;
        var candidates = locks.Where(l => Valid(l.Field, l.Value)).Select(l =>
            new ProfileCandidate(l.Field, l.Value, new("owner", FormattableString.Invariant($"{l.Revision}-{ProfileSelection.Version(l.Value)}"),
                "manual-lock", Underlying: profile.Selection?.GetValueOrDefault(l.Field), VersionKind: "owner-revision-sha256")));
        return Results.Ok(ProfileSelection.Apply(profile, candidates));
    }

    internal sealed record Edit(string Value);

    internal static async Task<IResult> SetAsync(string kind, int id, string field, Edit edit,
        ICurrentUserAccessor user, MusicHoarderDbContext db, CancellationToken ct)
    {
        if (user.UserId == Guid.Empty) return Results.Unauthorized();
        if (kind is not ("artist" or "label") || !Valid(field, edit.Value)) return Results.BadRequest();
        var exists = kind == "artist" ? await db.CatalogArtists.AnyAsync(a => a.Id == id, ct)
            : await db.CatalogLabels.AnyAsync(l => l.Id == id, ct);
        if (!exists) return Results.NotFound();
        if (!await AvailableAsync(db, ct)) return Results.StatusCode(503);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO catalog_profile_locks (owner_id, kind, catalog_id, field, value, revision)
            VALUES ({user.UserId}, {kind}, {id}, {field}, {edit.Value}, 1)
            ON CONFLICT (owner_id, kind, catalog_id, field) DO UPDATE
            SET value = excluded.value, revision = catalog_profile_locks.revision + 1
            WHERE catalog_profile_locks.value IS DISTINCT FROM excluded.value
            """, ct);
        return Results.NoContent();
    }

    internal static async Task<IResult> RemoveAsync(string kind, int id, string field,
        ICurrentUserAccessor user, MusicHoarderDbContext db, CancellationToken ct)
    {
        if (user.UserId == Guid.Empty) return Results.Unauthorized();
        if (!await AvailableAsync(db, ct)) return Results.StatusCode(503);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM catalog_profile_locks WHERE owner_id = {user.UserId} AND kind = {kind}
            AND catalog_id = {id} AND field = {field}
            """, ct);
        return Results.NoContent();
    }

    private static bool Valid(string field, string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 16384
        && (field is "profile" or "country" or "realName" || field == "image" &&
            Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0);
}
