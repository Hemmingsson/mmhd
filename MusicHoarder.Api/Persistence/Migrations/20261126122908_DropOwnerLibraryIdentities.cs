using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MusicHoarder.Api.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261126122908_DropOwnerLibraryIdentities : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP VIEW IF EXISTS mh_owner_edition_conflicts;
            DROP TRIGGER IF EXISTS mh_song_owner_change ON "Songs";
            DROP TRIGGER IF EXISTS mh_song_identity ON "Songs";
            DROP FUNCTION IF EXISTS mh_unlink_previous_owner();
            DROP FUNCTION IF EXISTS mh_link_changed_song(), mh_backfill_owner_songs(integer), mh_link_song("Songs"), mh_owner_artist(uuid, text);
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
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "OwnerArtists",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Name = table.Column<string>(type: "text", nullable: false),
                OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false)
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
                ArtistId = table.Column<int>(type: "integer", nullable: false),
                OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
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
            });

        migrationBuilder.CreateTable(
            name: "OwnerReleases",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                AlbumId = table.Column<int>(type: "integer", nullable: false),
                MusicBrainzReleaseId = table.Column<string>(type: "text", nullable: false),
                OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false)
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
    }
}
