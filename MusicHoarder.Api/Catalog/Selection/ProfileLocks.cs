using Microsoft.EntityFrameworkCore;
using MusicHoarder.Api.Auth;
using MusicHoarder.Api.Persistence;

namespace MusicHoarder.Api.Catalog.Selection;

internal static class ProfileLocks
{
    internal static bool TryParseKind(string kind, out CatalogEntityKind entityKind)
    {
        switch (kind)
        {
            case "artist":
                entityKind = CatalogEntityKind.Artist;
                return true;
            case "label":
                entityKind = CatalogEntityKind.Label;
                return true;
            default:
                entityKind = default;
                return false;
        }
    }

    internal static bool TryParseField(string field, out CatalogProfileLockField lockField)
    {
        switch (field)
        {
            case "profile":
                lockField = CatalogProfileLockField.Profile;
                return true;
            case "country":
                lockField = CatalogProfileLockField.Country;
                return true;
            case "realName":
                lockField = CatalogProfileLockField.RealName;
                return true;
            case "image":
                lockField = CatalogProfileLockField.Image;
                return true;
            default:
                lockField = default;
                return false;
        }
    }

    internal static string ToWireField(CatalogProfileLockField field) => field switch
    {
        CatalogProfileLockField.Profile => "profile",
        CatalogProfileLockField.Country => "country",
        CatalogProfileLockField.RealName => "realName",
        CatalogProfileLockField.Image => "image",
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    internal static async Task<IResult> ApplyAsync(IResult result, string kind, Guid owner,
        MusicHoarderDbContext db, CancellationToken ct)
    {
        if (owner == Guid.Empty || result is not IValueHttpResult { Value: LibraryProfile profile }
            || profile.CatalogId is not int id || !TryParseKind(kind, out var entityKind)) return result;
        var locks = await db.CatalogProfileLocks.AsNoTracking()
            .Where(l => l.OwnerUserId == owner && l.EntityKind == entityKind && l.EntityId == id)
            .ToListAsync(ct);
        if (locks.Count == 0) return result;
        var candidates = locks.Where(l => Valid(l.Field, l.Value)).Select(l =>
        {
            var wireField = ToWireField(l.Field);
            return new ProfileCandidate(wireField, l.Value, new("owner",
                FormattableString.Invariant($"{l.Revision}-{ProfileSelection.Version(l.Value)}"),
                "manual-lock", Underlying: profile.Selection?.GetValueOrDefault(wireField),
                VersionKind: "owner-revision-sha256"));
        });
        return Results.Ok(ProfileSelection.Apply(profile, candidates));
    }

    internal sealed record Edit(string Value);

    internal static async Task<IResult> SetAsync(string kind, int id, string field, Edit edit,
        ICurrentUserAccessor user, MusicHoarderDbContext db, CancellationToken ct)
    {
        if (user.UserId == Guid.Empty) return Results.Unauthorized();
        if (!TryParseKind(kind, out var entityKind) || !TryParseField(field, out var lockField)
            || !Valid(lockField, edit.Value)) return Results.BadRequest();
        var exists = entityKind == CatalogEntityKind.Artist
            ? await db.CatalogArtists.AnyAsync(a => a.Id == id, ct)
            : await db.CatalogLabels.AnyAsync(l => l.Id == id, ct);
        if (!exists) return Results.NotFound();

        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "CatalogProfileLocks" ("OwnerUserId", "EntityKind", "EntityId", "Field", "Value", "Revision")
                VALUES ({user.UserId}, {(int)entityKind}, {id}, {(int)lockField}, {edit.Value}, 1)
                ON CONFLICT ("OwnerUserId", "EntityKind", "EntityId", "Field") DO UPDATE
                SET "Value" = EXCLUDED."Value", "Revision" = "CatalogProfileLocks"."Revision" + 1
                WHERE "CatalogProfileLocks"."Value" IS DISTINCT FROM EXCLUDED."Value"
                """, ct);
        }
        else
        {
            var existing = await db.CatalogProfileLocks.FirstOrDefaultAsync(
                l => l.OwnerUserId == user.UserId && l.EntityKind == entityKind && l.EntityId == id && l.Field == lockField, ct);
            if (existing is null)
            {
                db.CatalogProfileLocks.Add(new CatalogProfileLock
                {
                    OwnerUserId = user.UserId,
                    EntityKind = entityKind,
                    EntityId = id,
                    Field = lockField,
                    Value = edit.Value,
                    Revision = 1,
                });
            }
            else if (!string.Equals(existing.Value, edit.Value, StringComparison.Ordinal))
            {
                existing.Value = edit.Value;
                existing.Revision++;
            }

            await db.SaveChangesAsync(ct);
        }

        return Results.NoContent();
    }

    internal static async Task<IResult> RemoveAsync(string kind, int id, string field,
        ICurrentUserAccessor user, MusicHoarderDbContext db, CancellationToken ct)
    {
        if (user.UserId == Guid.Empty) return Results.Unauthorized();
        if (!TryParseKind(kind, out var entityKind) || !TryParseField(field, out var lockField))
            return Results.NoContent();

        var existing = await db.CatalogProfileLocks.FirstOrDefaultAsync(
            l => l.OwnerUserId == user.UserId && l.EntityKind == entityKind && l.EntityId == id && l.Field == lockField, ct);
        if (existing is not null)
        {
            db.CatalogProfileLocks.Remove(existing);
            await db.SaveChangesAsync(ct);
        }

        return Results.NoContent();
    }

    private static bool Valid(CatalogProfileLockField field, string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 16384
        && (field is CatalogProfileLockField.Profile or CatalogProfileLockField.Country or CatalogProfileLockField.RealName
            || (field == CatalogProfileLockField.Image
                && Uri.TryCreate(value, UriKind.Absolute, out var uri)
                && uri.Scheme is "http" or "https"
                && uri.UserInfo.Length == 0));
}
