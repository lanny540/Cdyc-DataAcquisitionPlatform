using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAP.Infrastructure.DataAccess.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ShareCollectionPointsAcrossDomains : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "collection_point_domain_shares",
                columns: table => new
                {
                    collection_point_id = table.Column<Guid>(type: "uuid", nullable: false),
                    domain_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collection_point_domain_shares", x => new { x.collection_point_id, x.domain_id });
                    table.ForeignKey(
                        name: "FK_collection_point_domain_shares_business_domains_domain_id",
                        column: x => x.domain_id,
                        principalTable: "business_domains",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_collection_point_domain_shares_collection_points_collection~",
                        column: x => x.collection_point_id,
                        principalTable: "collection_points",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_collection_point_domain_shares_domain_id",
                table: "collection_point_domain_shares",
                column: "domain_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "collection_point_domain_shares");
        }
    }
}
