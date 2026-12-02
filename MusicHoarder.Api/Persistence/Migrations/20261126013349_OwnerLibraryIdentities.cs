using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MusicHoarder.Api.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261126013349_OwnerLibraryIdentities : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Songs_OwnerUserId_Id",
            table: "Songs",
            columns: new[] { "OwnerUserId", "Id" }, unique: true);

        migrationBuilder.CreateTable(
            name: "OwnerArtists",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OwnerArtists", x => x.Id);
                table.UniqueConstraint("AK_OwnerArtists_OwnerUserId_Id", x => new { x.OwnerUserId, x.Id });
            });

        migrationBuilder.CreateTable(
            name: "OwnerAlbums",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                ArtistId = table.Column<int>(type: "integer", nullable: false),
                Title = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OwnerAlbums", x => x.Id);
                table.UniqueConstraint("AK_OwnerAlbums_OwnerUserId_Id", x => new { x.OwnerUserId, x.Id });
                table.ForeignKey(
                    name: "FK_OwnerAlbums_OwnerArtists_OwnerUserId_ArtistId",
                    columns: x => new { x.OwnerUserId, x.ArtistId },
                    principalTable: "OwnerArtists",
                    principalColumns: new[] { "OwnerUserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "OwnerTrackCredits",
            columns: table => new
            {
                OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                SongId = table.Column<int>(type: "integer", nullable: false),
                Position = table.Column<int>(type: "integer", nullable: false),
                ArtistId = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OwnerTrackCredits", x => new { x.OwnerUserId, x.SongId, x.Position });
                table.ForeignKey(
                    name: "FK_OwnerTrackCredits_OwnerArtists_OwnerUserId_ArtistId",
                    columns: x => new { x.OwnerUserId, x.ArtistId },
                    principalTable: "OwnerArtists",
                    principalColumns: new[] { "OwnerUserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_OwnerTrackCredits_Songs_OwnerUserId_SongId",
                    columns: x => new { x.OwnerUserId, x.SongId },
                    principalTable: "Songs",
                    principalColumns: new[] { "OwnerUserId", "Id" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "OwnerReleases",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                AlbumId = table.Column<int>(type: "integer", nullable: false),
                MusicBrainzReleaseId = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OwnerReleases", x => x.Id);
                table.UniqueConstraint("AK_OwnerReleases_OwnerUserId_Id", x => new { x.OwnerUserId, x.Id });
                table.ForeignKey(
                    name: "FK_OwnerReleases_OwnerAlbums_OwnerUserId_AlbumId",
                    columns: x => new { x.OwnerUserId, x.AlbumId },
                    principalTable: "OwnerAlbums",
                    principalColumns: new[] { "OwnerUserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "OwnerSongIdentities",
            columns: table => new
            {
                OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                SongId = table.Column<int>(type: "integer", nullable: false),
                AlbumId = table.Column<int>(type: "integer", nullable: true),
                ReleaseId = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OwnerSongIdentities", x => new { x.OwnerUserId, x.SongId });
                table.ForeignKey(
                    name: "FK_OwnerSongIdentities_OwnerAlbums_OwnerUserId_AlbumId",
                    columns: x => new { x.OwnerUserId, x.AlbumId },
                    principalTable: "OwnerAlbums",
                    principalColumns: new[] { "OwnerUserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_OwnerSongIdentities_OwnerReleases_OwnerUserId_ReleaseId",
                    columns: x => new { x.OwnerUserId, x.ReleaseId },
                    principalTable: "OwnerReleases",
                    principalColumns: new[] { "OwnerUserId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_OwnerSongIdentities_Songs_OwnerUserId_SongId",
                    columns: x => new { x.OwnerUserId, x.SongId },
                    principalTable: "Songs",
                    principalColumns: new[] { "OwnerUserId", "Id" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_OwnerAlbums_OwnerUserId_ArtistId_Title",
            table: "OwnerAlbums",
            columns: new[] { "OwnerUserId", "ArtistId", "Title" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_OwnerArtists_OwnerUserId_Name",
            table: "OwnerArtists",
            columns: new[] { "OwnerUserId", "Name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_OwnerReleases_OwnerUserId_AlbumId_MusicBrainzReleaseId",
            table: "OwnerReleases",
            columns: new[] { "OwnerUserId", "AlbumId", "MusicBrainzReleaseId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_OwnerSongIdentities_OwnerUserId_AlbumId",
            table: "OwnerSongIdentities",
            columns: new[] { "OwnerUserId", "AlbumId" });

        migrationBuilder.CreateIndex(
            name: "IX_OwnerSongIdentities_OwnerUserId_ReleaseId",
            table: "OwnerSongIdentities",
            columns: new[] { "OwnerUserId", "ReleaseId" });

        migrationBuilder.CreateIndex(
            name: "IX_OwnerTrackCredits_OwnerUserId_ArtistId",
            table: "OwnerTrackCredits",
            columns: new[] { "OwnerUserId", "ArtistId" });

        migrationBuilder.Sql("""
            CREATE FUNCTION mh_owner_artist(owner_id uuid, artist_name text) RETURNS integer
            LANGUAGE plpgsql AS $$
            DECLARE artist_id integer;
            BEGIN
                SELECT "Id" INTO artist_id FROM "OwnerArtists"
                WHERE "OwnerUserId" = owner_id AND "Name" = artist_name;
                IF artist_id IS NULL THEN
                    INSERT INTO "OwnerArtists" ("OwnerUserId", "Name") VALUES (owner_id, artist_name)
                    ON CONFLICT ("OwnerUserId", "Name") DO UPDATE SET "Name" = excluded."Name"
                    RETURNING "Id" INTO artist_id;
                END IF;
                RETURN artist_id;
            END $$;
            
            CREATE FUNCTION mh_link_song(song "Songs") RETURNS void LANGUAGE plpgsql AS $$
            DECLARE
                owner_id uuid := song."OwnerUserId";
                album_artist text := coalesce(nullif(btrim(song."AlbumArtist"), ''),
                    CASE WHEN song."IsCompilation" THEN 'Various Artists' END, nullif(btrim(song."Artist"), ''));
                album_id integer;
                release_id integer;
                artist_id integer;
                credit record;
                -- Unicode whitespace recognized by .NET TrimEntries.
                whitespace constant text := U&'\0009\000A\000B\000C\000D\0020\0085\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000';
            BEGIN
                IF octet_length(album_artist) <= 2000 AND octet_length(song."Album") <= 2000 AND nullif(btrim(song."Album"), '') IS NOT NULL THEN
                    artist_id := mh_owner_artist(owner_id, album_artist);
                    INSERT INTO "OwnerAlbums" ("OwnerUserId", "ArtistId", "Title")
                    VALUES (owner_id, artist_id, song."Album")
                    ON CONFLICT ("OwnerUserId", "ArtistId", "Title") DO UPDATE SET "Title" = excluded."Title"
                    RETURNING "Id" INTO album_id;
                    IF octet_length(song."MusicBrainzReleaseId") <= 2000 AND nullif(btrim(song."MusicBrainzReleaseId"), '') IS NOT NULL THEN
                        INSERT INTO "OwnerReleases" ("OwnerUserId", "AlbumId", "MusicBrainzReleaseId")
                        VALUES (owner_id, album_id, song."MusicBrainzReleaseId")
                        ON CONFLICT ("OwnerUserId", "AlbumId", "MusicBrainzReleaseId")
                        DO UPDATE SET "MusicBrainzReleaseId" = excluded."MusicBrainzReleaseId"
                        RETURNING "Id" INTO release_id;
                    END IF;
                END IF;
                INSERT INTO "OwnerSongIdentities" ("OwnerUserId", "SongId", "AlbumId", "ReleaseId")
                VALUES (owner_id, song."Id", album_id, release_id)
                ON CONFLICT ("OwnerUserId", "SongId") DO UPDATE
                SET "AlbumId" = excluded."AlbumId", "ReleaseId" = excluded."ReleaseId";
            
                DELETE FROM "OwnerTrackCredits" WHERE "OwnerUserId" = owner_id AND "SongId" = song."Id";
                FOR credit IN
                    SELECT btrim(name, whitespace) AS name, row_number() OVER (ORDER BY ord) AS ord
                    FROM unnest(string_to_array(
                        CASE WHEN nullif(btrim(song."Artists", whitespace || ';'), '') IS NULL
                             THEN song."Artist" ELSE song."Artists" END, ';'))
                        WITH ORDINALITY names(name, ord)
                    WHERE octet_length(btrim(name, whitespace)) BETWEEN 1 AND 2000
                    ORDER BY names.ord
                LOOP
                    INSERT INTO "OwnerTrackCredits" ("OwnerUserId", "SongId", "Position", "ArtistId")
                    VALUES (owner_id, song."Id", credit.ord, mh_owner_artist(owner_id, credit.name));
                END LOOP;
            END $$;
            
            CREATE FUNCTION mh_link_changed_song() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM mh_link_song(NEW);
                RETURN NEW;
            END $$;
            
            CREATE FUNCTION mh_unlink_previous_owner() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                DELETE FROM "OwnerTrackCredits" WHERE "OwnerUserId" = OLD."OwnerUserId" AND "SongId" = OLD."Id";
                DELETE FROM "OwnerSongIdentities" WHERE "OwnerUserId" = OLD."OwnerUserId" AND "SongId" = OLD."Id";
                RETURN NEW;
            END $$;

            CREATE TRIGGER mh_song_owner_change BEFORE UPDATE OF "OwnerUserId" ON "Songs"
                FOR EACH ROW WHEN (OLD."OwnerUserId" IS DISTINCT FROM NEW."OwnerUserId")
                EXECUTE FUNCTION mh_unlink_previous_owner();

            CREATE TRIGGER mh_song_identity AFTER INSERT OR UPDATE OF "OwnerUserId", "AlbumArtist", "Album", "Artist",
                "Artists", "MusicBrainzReleaseId", "IsCompilation" ON "Songs"
                FOR EACH ROW EXECUTE FUNCTION mh_link_changed_song();
            
            CREATE VIEW mh_owner_edition_conflicts AS
            SELECT i."OwnerUserId", i."AlbumId", array_agg(s."Id" ORDER BY s."Id") AS song_ids
            FROM "OwnerSongIdentities" i JOIN "Songs" s ON s."Id" = i."SongId"
            WHERE i."AlbumId" IS NOT NULL AND s."DeletedAtUtc" IS NULL
            GROUP BY i."OwnerUserId", i."AlbumId"
            HAVING count(DISTINCT s."MusicBrainzReleaseId") > 1
                OR count(DISTINCT s."MusicBrainzReleaseGroupId") > 1
                OR count(DISTINCT s."DiscogsReleaseId") > 1
                OR count(DISTINCT s."Label") > 1 OR count(DISTINCT s."CatalogNumber") > 1
                OR count(DISTINCT s."Year") > 1 OR count(DISTINCT s."ReleaseDate") > 1
                OR count(DISTINCT s."Upc") > 1;

            CREATE FUNCTION mh_backfill_owner_songs(batch_size integer) RETURNS integer LANGUAGE plpgsql AS $$
            DECLARE song "Songs"; processed integer := 0;
            BEGIN
                IF batch_size IS NULL OR batch_size < 1 OR batch_size > 1000 THEN
                    RAISE EXCEPTION 'Batch size must be 1 through 1000';
                END IF;
                FOR song IN SELECT s.* FROM "Songs" s WHERE NOT EXISTS
                    (SELECT 1 FROM "OwnerSongIdentities" i WHERE i."OwnerUserId" = s."OwnerUserId" AND i."SongId" = s."Id")
                    ORDER BY s."Id" LIMIT batch_size FOR UPDATE OF s SKIP LOCKED
                LOOP
                    PERFORM mh_link_song(song);
                    processed := processed + 1;
                END LOOP;
                RETURN processed;
            END $$;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP VIEW mh_owner_edition_conflicts;
            DROP TRIGGER mh_song_owner_change ON "Songs";
            DROP FUNCTION mh_unlink_previous_owner();
            DROP TRIGGER mh_song_identity ON "Songs";
            DROP FUNCTION mh_link_changed_song(), mh_backfill_owner_songs(integer), mh_link_song("Songs"), mh_owner_artist(uuid, text);
            """);
        migrationBuilder.DropTable(
            name: "OwnerSongIdentities");

        migrationBuilder.DropTable(
            name: "OwnerTrackCredits");

        migrationBuilder.DropTable(
            name: "OwnerReleases");

        migrationBuilder.DropTable(
            name: "OwnerAlbums");

        migrationBuilder.DropTable(
            name: "OwnerArtists");

        migrationBuilder.DropIndex(
            name: "IX_Songs_OwnerUserId_Id",
            table: "Songs");
    }
}
