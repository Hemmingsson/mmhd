using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MusicHoarder.Api.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261126021650_CatalogProfileLocks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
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
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "catalog_profile_locks");
    }
}
