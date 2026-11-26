using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MusicHoarder.Api.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261126131012_NormalizeCatalogPolymorphicLinksAndLocks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Recreate catalog_profile_locks as PascalCase CatalogProfileLocks with enum-backed
        // EntityKind / Field, preserving any existing lock rows.
        migrationBuilder.CreateTable(
            name: "CatalogProfileLocks",
            columns: table => new
            {
                OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                EntityKind = table.Column<int>(type: "integer", nullable: false),
                EntityId = table.Column<int>(type: "integer", nullable: false),
                Field = table.Column<int>(type: "integer", nullable: false),
                Value = table.Column<string>(type: "text", nullable: false),
                Revision = table.Column<long>(type: "bigint", nullable: false),
                ArtistId = table.Column<int>(type: "integer", nullable: true, computedColumnSql: "CASE WHEN \"EntityKind\" = 0 THEN \"EntityId\" END", stored: true),
                LabelId = table.Column<int>(type: "integer", nullable: true, computedColumnSql: "CASE WHEN \"EntityKind\" = 1 THEN \"EntityId\" END", stored: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CatalogProfileLocks", x => new { x.OwnerUserId, x.EntityKind, x.EntityId, x.Field });
                table.CheckConstraint("CK_CatalogProfileLocks_EntityKind", "\"EntityKind\" IN (0, 1)");
                table.CheckConstraint("CK_CatalogProfileLocks_Field", "\"Field\" IN (0, 1, 2, 3)");
                table.CheckConstraint("CK_CatalogProfileLocks_Revision", "\"Revision\" > 0");
                table.ForeignKey(
                    name: "FK_CatalogProfileLocks_CatalogArtists_ArtistId",
                    column: x => x.ArtistId,
                    principalTable: "CatalogArtists",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_CatalogProfileLocks_CatalogLabels_LabelId",
                    column: x => x.LabelId,
                    principalTable: "CatalogLabels",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_CatalogProfileLocks_Users_OwnerUserId",
                    column: x => x.OwnerUserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CatalogProfileLocks_ArtistId",
            table: "CatalogProfileLocks",
            column: "ArtistId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogProfileLocks_LabelId",
            table: "CatalogProfileLocks",
            column: "LabelId");

        migrationBuilder.Sql("""
            INSERT INTO "CatalogProfileLocks" ("OwnerUserId", "EntityKind", "EntityId", "Field", "Value", "Revision")
            SELECT owner_id,
                   CASE kind WHEN 'artist' THEN 0 WHEN 'label' THEN 1 END,
                   catalog_id,
                   CASE field WHEN 'profile' THEN 0 WHEN 'country' THEN 1 WHEN 'realName' THEN 2 WHEN 'image' THEN 3 END,
                   value,
                   revision
            FROM catalog_profile_locks
            WHERE kind IN ('artist', 'label')
              AND field IN ('profile', 'country', 'realName', 'image');
            """);

        migrationBuilder.DropTable(
            name: "catalog_profile_locks");

        // Purge any pre-existing orphan polymorphic rows before attaching generated-column FKs.
        migrationBuilder.Sql("""
            DELETE FROM "CatalogUrls"
            WHERE "EntityKind" NOT IN (0, 1, 2, 3)
               OR ("EntityKind" = 0 AND NOT EXISTS (SELECT 1 FROM "CatalogArtists" a WHERE a."Id" = "EntityId"))
               OR ("EntityKind" = 1 AND NOT EXISTS (SELECT 1 FROM "CatalogLabels" l WHERE l."Id" = "EntityId"))
               OR ("EntityKind" = 2 AND NOT EXISTS (SELECT 1 FROM "CatalogMasters" m WHERE m."Id" = "EntityId"))
               OR ("EntityKind" = 3 AND NOT EXISTS (SELECT 1 FROM "CatalogReleases" r WHERE r."Id" = "EntityId"));

            DELETE FROM "CatalogImages"
            WHERE "EntityKind" NOT IN (0, 1, 2, 3)
               OR ("EntityKind" = 0 AND NOT EXISTS (SELECT 1 FROM "CatalogArtists" a WHERE a."Id" = "EntityId"))
               OR ("EntityKind" = 1 AND NOT EXISTS (SELECT 1 FROM "CatalogLabels" l WHERE l."Id" = "EntityId"))
               OR ("EntityKind" = 2 AND NOT EXISTS (SELECT 1 FROM "CatalogMasters" m WHERE m."Id" = "EntityId"))
               OR ("EntityKind" = 3 AND NOT EXISTS (SELECT 1 FROM "CatalogReleases" r WHERE r."Id" = "EntityId"));

            DELETE FROM "CatalogExternalIds"
            WHERE "EntityKind" NOT IN (0, 1, 2, 3)
               OR ("EntityKind" = 0 AND NOT EXISTS (SELECT 1 FROM "CatalogArtists" a WHERE a."Id" = "EntityId"))
               OR ("EntityKind" = 1 AND NOT EXISTS (SELECT 1 FROM "CatalogLabels" l WHERE l."Id" = "EntityId"))
               OR ("EntityKind" = 2 AND NOT EXISTS (SELECT 1 FROM "CatalogMasters" m WHERE m."Id" = "EntityId"))
               OR ("EntityKind" = 3 AND NOT EXISTS (SELECT 1 FROM "CatalogReleases" r WHERE r."Id" = "EntityId"));
            """);

        migrationBuilder.AddColumn<int>(
            name: "ArtistId",
            table: "CatalogUrls",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 0 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.AddColumn<int>(
            name: "LabelId",
            table: "CatalogUrls",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 1 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.AddColumn<int>(
            name: "MasterId",
            table: "CatalogUrls",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 2 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.AddColumn<int>(
            name: "ReleaseId",
            table: "CatalogUrls",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 3 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.AddColumn<int>(
            name: "ArtistId",
            table: "CatalogImages",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 0 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.AddColumn<int>(
            name: "LabelId",
            table: "CatalogImages",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 1 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.AddColumn<int>(
            name: "MasterId",
            table: "CatalogImages",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 2 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.AddColumn<int>(
            name: "ReleaseId",
            table: "CatalogImages",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 3 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.AddColumn<int>(
            name: "ArtistId",
            table: "CatalogExternalIds",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 0 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.AddColumn<int>(
            name: "LabelId",
            table: "CatalogExternalIds",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 1 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.AddColumn<int>(
            name: "MasterId",
            table: "CatalogExternalIds",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 2 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.AddColumn<int>(
            name: "ReleaseId",
            table: "CatalogExternalIds",
            type: "integer",
            nullable: true,
            computedColumnSql: "CASE WHEN \"EntityKind\" = 3 THEN \"EntityId\" END",
            stored: true);

        migrationBuilder.CreateIndex(
            name: "IX_CatalogUrls_ArtistId",
            table: "CatalogUrls",
            column: "ArtistId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogUrls_LabelId",
            table: "CatalogUrls",
            column: "LabelId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogUrls_MasterId",
            table: "CatalogUrls",
            column: "MasterId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogUrls_ReleaseId",
            table: "CatalogUrls",
            column: "ReleaseId");

        migrationBuilder.AddCheckConstraint(
            name: "CK_CatalogUrls_EntityKind",
            table: "CatalogUrls",
            sql: "\"EntityKind\" IN (0, 1, 2, 3)");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogImages_ArtistId",
            table: "CatalogImages",
            column: "ArtistId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogImages_LabelId",
            table: "CatalogImages",
            column: "LabelId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogImages_MasterId",
            table: "CatalogImages",
            column: "MasterId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogImages_ReleaseId",
            table: "CatalogImages",
            column: "ReleaseId");

        migrationBuilder.AddCheckConstraint(
            name: "CK_CatalogImages_EntityKind",
            table: "CatalogImages",
            sql: "\"EntityKind\" IN (0, 1, 2, 3)");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogExternalIds_ArtistId",
            table: "CatalogExternalIds",
            column: "ArtistId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogExternalIds_LabelId",
            table: "CatalogExternalIds",
            column: "LabelId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogExternalIds_MasterId",
            table: "CatalogExternalIds",
            column: "MasterId");

        migrationBuilder.CreateIndex(
            name: "IX_CatalogExternalIds_ReleaseId",
            table: "CatalogExternalIds",
            column: "ReleaseId");

        migrationBuilder.AddCheckConstraint(
            name: "CK_CatalogExternalIds_EntityKind",
            table: "CatalogExternalIds",
            sql: "\"EntityKind\" IN (0, 1, 2, 3)");

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogExternalIds_CatalogArtists_ArtistId",
            table: "CatalogExternalIds",
            column: "ArtistId",
            principalTable: "CatalogArtists",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogExternalIds_CatalogLabels_LabelId",
            table: "CatalogExternalIds",
            column: "LabelId",
            principalTable: "CatalogLabels",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogExternalIds_CatalogMasters_MasterId",
            table: "CatalogExternalIds",
            column: "MasterId",
            principalTable: "CatalogMasters",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogExternalIds_CatalogReleases_ReleaseId",
            table: "CatalogExternalIds",
            column: "ReleaseId",
            principalTable: "CatalogReleases",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogImages_CatalogArtists_ArtistId",
            table: "CatalogImages",
            column: "ArtistId",
            principalTable: "CatalogArtists",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogImages_CatalogLabels_LabelId",
            table: "CatalogImages",
            column: "LabelId",
            principalTable: "CatalogLabels",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogImages_CatalogMasters_MasterId",
            table: "CatalogImages",
            column: "MasterId",
            principalTable: "CatalogMasters",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogImages_CatalogReleases_ReleaseId",
            table: "CatalogImages",
            column: "ReleaseId",
            principalTable: "CatalogReleases",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogUrls_CatalogArtists_ArtistId",
            table: "CatalogUrls",
            column: "ArtistId",
            principalTable: "CatalogArtists",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogUrls_CatalogLabels_LabelId",
            table: "CatalogUrls",
            column: "LabelId",
            principalTable: "CatalogLabels",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogUrls_CatalogMasters_MasterId",
            table: "CatalogUrls",
            column: "MasterId",
            principalTable: "CatalogMasters",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_CatalogUrls_CatalogReleases_ReleaseId",
            table: "CatalogUrls",
            column: "ReleaseId",
            principalTable: "CatalogReleases",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_CatalogExternalIds_CatalogArtists_ArtistId",
            table: "CatalogExternalIds");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogExternalIds_CatalogLabels_LabelId",
            table: "CatalogExternalIds");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogExternalIds_CatalogMasters_MasterId",
            table: "CatalogExternalIds");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogExternalIds_CatalogReleases_ReleaseId",
            table: "CatalogExternalIds");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogImages_CatalogArtists_ArtistId",
            table: "CatalogImages");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogImages_CatalogLabels_LabelId",
            table: "CatalogImages");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogImages_CatalogMasters_MasterId",
            table: "CatalogImages");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogImages_CatalogReleases_ReleaseId",
            table: "CatalogImages");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogUrls_CatalogArtists_ArtistId",
            table: "CatalogUrls");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogUrls_CatalogLabels_LabelId",
            table: "CatalogUrls");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogUrls_CatalogMasters_MasterId",
            table: "CatalogUrls");

        migrationBuilder.DropForeignKey(
            name: "FK_CatalogUrls_CatalogReleases_ReleaseId",
            table: "CatalogUrls");

        migrationBuilder.DropIndex(
            name: "IX_CatalogUrls_ArtistId",
            table: "CatalogUrls");

        migrationBuilder.DropIndex(
            name: "IX_CatalogUrls_LabelId",
            table: "CatalogUrls");

        migrationBuilder.DropIndex(
            name: "IX_CatalogUrls_MasterId",
            table: "CatalogUrls");

        migrationBuilder.DropIndex(
            name: "IX_CatalogUrls_ReleaseId",
            table: "CatalogUrls");

        migrationBuilder.DropCheckConstraint(
            name: "CK_CatalogUrls_EntityKind",
            table: "CatalogUrls");

        migrationBuilder.DropIndex(
            name: "IX_CatalogImages_ArtistId",
            table: "CatalogImages");

        migrationBuilder.DropIndex(
            name: "IX_CatalogImages_LabelId",
            table: "CatalogImages");

        migrationBuilder.DropIndex(
            name: "IX_CatalogImages_MasterId",
            table: "CatalogImages");

        migrationBuilder.DropIndex(
            name: "IX_CatalogImages_ReleaseId",
            table: "CatalogImages");

        migrationBuilder.DropCheckConstraint(
            name: "CK_CatalogImages_EntityKind",
            table: "CatalogImages");

        migrationBuilder.DropIndex(
            name: "IX_CatalogExternalIds_ArtistId",
            table: "CatalogExternalIds");

        migrationBuilder.DropIndex(
            name: "IX_CatalogExternalIds_LabelId",
            table: "CatalogExternalIds");

        migrationBuilder.DropIndex(
            name: "IX_CatalogExternalIds_MasterId",
            table: "CatalogExternalIds");

        migrationBuilder.DropIndex(
            name: "IX_CatalogExternalIds_ReleaseId",
            table: "CatalogExternalIds");

        migrationBuilder.DropCheckConstraint(
            name: "CK_CatalogExternalIds_EntityKind",
            table: "CatalogExternalIds");

        migrationBuilder.DropColumn(
            name: "ArtistId",
            table: "CatalogUrls");

        migrationBuilder.DropColumn(
            name: "LabelId",
            table: "CatalogUrls");

        migrationBuilder.DropColumn(
            name: "MasterId",
            table: "CatalogUrls");

        migrationBuilder.DropColumn(
            name: "ReleaseId",
            table: "CatalogUrls");

        migrationBuilder.DropColumn(
            name: "ArtistId",
            table: "CatalogImages");

        migrationBuilder.DropColumn(
            name: "LabelId",
            table: "CatalogImages");

        migrationBuilder.DropColumn(
            name: "MasterId",
            table: "CatalogImages");

        migrationBuilder.DropColumn(
            name: "ReleaseId",
            table: "CatalogImages");

        migrationBuilder.DropColumn(
            name: "ArtistId",
            table: "CatalogExternalIds");

        migrationBuilder.DropColumn(
            name: "LabelId",
            table: "CatalogExternalIds");

        migrationBuilder.DropColumn(
            name: "MasterId",
            table: "CatalogExternalIds");

        migrationBuilder.DropColumn(
            name: "ReleaseId",
            table: "CatalogExternalIds");

        migrationBuilder.CreateTable(
            name: "catalog_profile_locks",
            columns: table => new
            {
                owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                catalog_id = table.Column<int>(type: "integer", nullable: false),
                field = table.Column<string>(type: "text", nullable: false),
                value = table.Column<string>(type: "text", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                artist_id = table.Column<int>(type: "integer", nullable: true, computedColumnSql: "CASE WHEN kind = 'artist' THEN catalog_id END", stored: true),
                label_id = table.Column<int>(type: "integer", nullable: true, computedColumnSql: "CASE WHEN kind = 'label' THEN catalog_id END", stored: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_catalog_profile_locks", x => new { x.owner_id, x.kind, x.catalog_id, x.field });
                table.CheckConstraint("CK_profile_lock_field", "field IN ('profile', 'country', 'realName', 'image')");
                table.CheckConstraint("CK_profile_lock_kind", "kind IN ('artist', 'label')");
                table.CheckConstraint("CK_profile_lock_revision", "revision > 0");
                table.ForeignKey(
                    name: "FK_catalog_profile_locks_CatalogArtists_artist_id",
                    column: x => x.artist_id,
                    principalTable: "CatalogArtists",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_catalog_profile_locks_CatalogLabels_label_id",
                    column: x => x.label_id,
                    principalTable: "CatalogLabels",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_catalog_profile_locks_Users_owner_id",
                    column: x => x.owner_id,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_catalog_profile_locks_artist_id",
            table: "catalog_profile_locks",
            column: "artist_id");

        migrationBuilder.CreateIndex(
            name: "IX_catalog_profile_locks_label_id",
            table: "catalog_profile_locks",
            column: "label_id");

        migrationBuilder.Sql("""
            INSERT INTO catalog_profile_locks (owner_id, kind, catalog_id, field, value, revision)
            SELECT "OwnerUserId",
                   CASE "EntityKind" WHEN 0 THEN 'artist' WHEN 1 THEN 'label' END,
                   "EntityId",
                   CASE "Field" WHEN 0 THEN 'profile' WHEN 1 THEN 'country' WHEN 2 THEN 'realName' WHEN 3 THEN 'image' END,
                   "Value",
                   "Revision"
            FROM "CatalogProfileLocks"
            WHERE "EntityKind" IN (0, 1)
              AND "Field" IN (0, 1, 2, 3);
            """);

        migrationBuilder.DropTable(
            name: "CatalogProfileLocks");
    }
}
