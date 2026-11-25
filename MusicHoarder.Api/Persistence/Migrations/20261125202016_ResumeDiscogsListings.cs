using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MusicHoarder.Api.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261125202016_ResumeDiscogsListings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CatalogListingPages",
            columns: table => new
            {
                Kind = table.Column<string>(type: "text", nullable: false),
                DiscogsId = table.Column<long>(type: "bigint", nullable: false),
                Page = table.Column<int>(type: "integer", nullable: false),
                FetchedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Payload = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CatalogListingPages", x => new { x.Kind, x.DiscogsId, x.Page });
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CatalogListingPages");
    }
}
