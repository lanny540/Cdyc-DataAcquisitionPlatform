using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAP.Infrastructure.DataAccess.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AssignCollectionPointsToBusinessDomains : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "owner_domain_id",
                table: "collection_points",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_collection_points_owner_domain_id",
                table: "collection_points",
                column: "owner_domain_id");

            migrationBuilder.AddForeignKey(
                name: "fk_collection_points_business_domains",
                table: "collection_points",
                column: "owner_domain_id",
                principalTable: "business_domains",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_collection_points_business_domains",
                table: "collection_points");

            migrationBuilder.DropIndex(
                name: "ix_collection_points_owner_domain_id",
                table: "collection_points");

            migrationBuilder.DropColumn(
                name: "owner_domain_id",
                table: "collection_points");
        }
    }
}
