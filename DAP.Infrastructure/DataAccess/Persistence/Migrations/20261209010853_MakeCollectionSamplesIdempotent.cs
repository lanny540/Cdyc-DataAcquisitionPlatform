using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DAP.Infrastructure.DataAccess.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MakeCollectionSamplesIdempotent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_collection_data_records_point_metric_collected_at",
                table: "collection_data_records");

            migrationBuilder.CreateIndex(
                name: "ix_collection_data_records_point_metric_collected_at",
                table: "collection_data_records",
                columns: new[] { "collection_point_id", "metric_name", "collected_at" },
                unique: true,
                descending: new[] { false, false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_collection_data_records_point_metric_collected_at",
                table: "collection_data_records");

            migrationBuilder.CreateIndex(
                name: "ix_collection_data_records_point_metric_collected_at",
                table: "collection_data_records",
                columns: new[] { "collection_point_id", "metric_name", "collected_at" },
                descending: new[] { false, false, true });
        }
    }
}
