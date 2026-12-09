using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAP.Infrastructure.DataAccess.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LinkManagedNodesToCollectionPoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "collection_point_id",
                table: "managed_data_definitions",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE managed_data_definitions AS node
                SET collection_point_id = point.id
                FROM collection_points AS point
                WHERE node.deleted_at IS NULL AND node.code = point.code;
                """);

            migrationBuilder.CreateIndex(
                name: "ux_managed_data_definitions_collection_point_id",
                table: "managed_data_definitions",
                column: "collection_point_id",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_managed_data_definitions_collection_points",
                table: "managed_data_definitions",
                column: "collection_point_id",
                principalTable: "collection_points",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_managed_data_definitions_collection_points",
                table: "managed_data_definitions");

            migrationBuilder.DropIndex(
                name: "ux_managed_data_definitions_collection_point_id",
                table: "managed_data_definitions");

            migrationBuilder.DropColumn(
                name: "collection_point_id",
                table: "managed_data_definitions");
        }
    }
}
