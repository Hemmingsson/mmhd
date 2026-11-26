using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace MusicHoarder.Api.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261126124509_CollapseCatalogReleaseClassifications : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CatalogEditionGenres");

        migrationBuilder.DropTable(
            name: "CatalogGenres");

        migrationBuilder.DropColumn(
            name: "SourceStyles",
            table: "CatalogReleases");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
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
            name: "CatalogEditionGenres",
            columns: table => new
            {
                ReleaseId = table.Column<int>(type: "integer", nullable: false),
                Sequence = table.Column<int>(type: "integer", nullable: false),
                GenreId = table.Column<int>(type: "integer", nullable: true),
                Original = table.Column<string>(type: "text", nullable: false)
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
    }
}
