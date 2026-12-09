using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAP.Infrastructure.DataAccess.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProtectCollectionPointHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "collection_data_records_collection_point_id_fkey",
                table: "collection_data_records");

            migrationBuilder.AddForeignKey(
                name: "collection_data_records_collection_point_id_fkey",
                table: "collection_data_records",
                column: "collection_point_id",
                principalTable: "collection_points",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "collection_data_records_collection_point_id_fkey",
                table: "collection_data_records");

            migrationBuilder.AddForeignKey(
                name: "collection_data_records_collection_point_id_fkey",
                table: "collection_data_records",
                column: "collection_point_id",
                principalTable: "collection_points",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
