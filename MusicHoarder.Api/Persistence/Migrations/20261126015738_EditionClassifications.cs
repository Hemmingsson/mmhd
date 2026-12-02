using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace MusicHoarder.Api.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261126015738_EditionClassifications : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string[]>(
            name: "SourceStyles",
            table: "CatalogReleases",
            type: "text[]",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "CatalogGenres",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false),
                Name = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CatalogGenres", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "EditionPersonalTags",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                ReleaseId = table.Column<int>(type: "integer", nullable: false),
                Term = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EditionPersonalTags", x => new { x.UserId, x.ReleaseId, x.Term });
                table.ForeignKey(
                    name: "FK_EditionPersonalTags_CatalogReleases_ReleaseId",
                    column: x => x.ReleaseId,
                    principalTable: "CatalogReleases",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_EditionPersonalTags_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "CatalogEditionGenres",
            columns: table => new
            {
                ReleaseId = table.Column<int>(type: "integer", nullable: false),
                Sequence = table.Column<int>(type: "integer", nullable: false),
                Original = table.Column<string>(type: "text", nullable: false),
                GenreId = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CatalogEditionGenres", x => new { x.ReleaseId, x.Sequence });
                table.ForeignKey(
                    name: "FK_CatalogEditionGenres_CatalogGenres_GenreId",
                    column: x => x.GenreId,
                    principalTable: "CatalogGenres",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CatalogEditionGenres_CatalogReleases_ReleaseId",
                    column: x => x.ReleaseId,
                    principalTable: "CatalogReleases",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.InsertData(
            table: "CatalogGenres",
            columns: new[] { "Id", "Name" },
            values: new object[,]
            {
                { 1, "Blues" },
                { 2, "Brass & Military" },
                { 3, "Children's" },
                { 4, "Classical" },
                { 5, "Electronic" },
                { 6, "Folk, World, & Country" },
                { 7, "Funk / Soul" },
                { 8, "Hip Hop" },
                { 9, "Jazz" },
                { 10, "Latin" },
                { 11, "Non-Music" },
                { 12, "Pop" },
                { 13, "Reggae" },
                { 14, "Rock" },
                { 15, "Stage & Screen" }
            });

        migrationBuilder.CreateIndex(
            name: "IX_CatalogEditionGenres_GenreId",
            table: "CatalogEditionGenres",
            column: "GenreId");

        migrationBuilder.CreateIndex(
            name: "IX_EditionPersonalTags_ReleaseId",
            table: "EditionPersonalTags",
            column: "ReleaseId");

        migrationBuilder.Sql("""
            WITH latest AS (
                SELECT DISTINCT ON ("DiscogsId") "DiscogsId",
                    CASE WHEN "PayloadJson" IS JSON OBJECT THEN "PayloadJson"::jsonb END AS payload
                FROM "CatalogRawSnapshots" WHERE "ResourceKind" = 'release'
                ORDER BY "DiscogsId", "FetchedAtUtc" DESC, "Id" DESC
            )
            UPDATE "CatalogReleases" r
            SET "SourceStyles" = ARRAY(SELECT jsonb_array_elements_text(latest.payload->'styles'))
            FROM latest WHERE r."DiscogsId" = latest."DiscogsId"
                AND r."SourceStyles" IS NULL AND jsonb_typeof(latest.payload->'styles') = 'array';

            WITH aliases(original, canonical) AS (
                VALUES ('Hip-Hop','Hip Hop'),
                            ('HipHop','Hip Hop'),
                            ('Rap','Hip Hop'),
                            ('Electronica','Electronic'),
                            ('Folk, World & Country','Folk, World, & Country'),
                            ('Hip-Hop & Rap','Hip Hop'),
                            ('Underground Hip Hop','Hip Hop'),
                            ('Alternative Hip Hop','Hip Hop'),
                            ('Alternative Rap','Hip Hop'),
                            ('Southern Hip Hop','Hip Hop'),
                            ('Soul & Funk','Funk / Soul'),
                            ('Funk & Soul','Funk / Soul'),
                            ('East Coast Hip Hop','Hip Hop'),
                            ('Contemporary Classical','Classical')
            ), terms AS (
                SELECT r."Id", t.original, t.position,
                    regexp_replace(regexp_replace(lower(trim(t.original)), '\s+', ' ', 'g'), '\s*([/,])\s*', '\1', 'g') AS key
                FROM "CatalogReleases" r
                CROSS JOIN LATERAL jsonb_array_elements_text(
                    CASE WHEN r."GenresJson" IS JSON ARRAY THEN r."GenresJson"::jsonb ELSE '[]'::jsonb END
                ) WITH ORDINALITY t(original, position)
            ), vocabulary AS (
                SELECT "Name" AS original, "Id" FROM "CatalogGenres"
                UNION ALL
                SELECT a.original, g."Id" FROM aliases a JOIN "CatalogGenres" g ON g."Name" = a.canonical
            )
            INSERT INTO "CatalogEditionGenres" ("ReleaseId", "Sequence", "Original", "GenreId")
            SELECT t."Id", t.position - 1, t.original, v."Id"
            FROM terms t LEFT JOIN vocabulary v ON
                regexp_replace(lower(v.original), '\s*([/,])\s*', '\1', 'g') = t.key
            WHERE t.original IS NOT NULL
            ON CONFLICT ("ReleaseId", "Sequence") DO NOTHING;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CatalogEditionGenres");

        migrationBuilder.DropTable(
            name: "EditionPersonalTags");

        migrationBuilder.DropTable(
            name: "CatalogGenres");

        migrationBuilder.DropColumn(
            name: "SourceStyles",
            table: "CatalogReleases");
    }
}
