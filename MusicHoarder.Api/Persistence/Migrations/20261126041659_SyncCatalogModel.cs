using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MusicHoarder.Api.Persistence.Migrations;

/// <summary>
/// Snapshot-only sync. Owner* tables are created by <c>20261126013349_OwnerLibraryIdentities</c>;
/// later designers dropped them from the model snapshot, which tripped PendingModelChangesWarning.
/// </summary>
public partial class _20261126041659_SyncCatalogModel : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
