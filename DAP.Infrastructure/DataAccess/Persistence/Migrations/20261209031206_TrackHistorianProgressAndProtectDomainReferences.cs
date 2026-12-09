using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAP.Infrastructure.DataAccess.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TrackHistorianProgressAndProtectDomainReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_collection_point_domain_shares_business_domains_domain_id",
                table: "collection_point_domain_shares");

            migrationBuilder.DropForeignKey(
                name: "fk_collection_points_business_domains",
                table: "collection_points");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "historian_read_through",
                table: "managed_data_definitions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_successful_communication_at",
                table: "collection_points",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "inserted_at",
                table: "collection_data_records",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddForeignKey(
                name: "fk_collection_point_domain_shares_business_domains",
                table: "collection_point_domain_shares",
                column: "domain_id",
                principalTable: "business_domains",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "fk_collection_points_business_domains",
                table: "collection_points",
                column: "owner_domain_id",
                principalTable: "business_domains",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_collection_point_domain_shares_business_domains",
                table: "collection_point_domain_shares");

            migrationBuilder.DropForeignKey(
                name: "fk_collection_points_business_domains",
                table: "collection_points");

            migrationBuilder.DropColumn(
                name: "historian_read_through",
                table: "managed_data_definitions");

            migrationBuilder.DropColumn(
                name: "last_successful_communication_at",
                table: "collection_points");

            migrationBuilder.DropColumn(
                name: "inserted_at",
                table: "collection_data_records");

            migrationBuilder.AddForeignKey(
                name: "FK_collection_point_domain_shares_business_domains_domain_id",
                table: "collection_point_domain_shares",
                column: "domain_id",
                principalTable: "business_domains",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_collection_points_business_domains",
                table: "collection_points",
                column: "owner_domain_id",
                principalTable: "business_domains",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
