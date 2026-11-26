using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MusicHoarder.Api.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261125201957_AddOriginalReleaseTags : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "OriginalCatalogNumber",
            table: "Songs",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "OriginalLabel",
            table: "Songs",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "OriginalCatalogNumber",
            table: "Songs");

        migrationBuilder.DropColumn(
            name: "OriginalLabel",
            table: "Songs");
    }
}
