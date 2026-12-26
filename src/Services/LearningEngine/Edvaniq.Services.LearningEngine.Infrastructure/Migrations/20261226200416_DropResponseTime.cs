using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.LearningEngine.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DropResponseTime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ResponseTimeMs",
                table: "LearningRecords");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // AddColumn crashes in the provider, the model before no longer knows the column
            migrationBuilder.Sql("ALTER TABLE `LearningRecords` ADD `ResponseTimeMs` int NOT NULL DEFAULT 0;");
        }
    }
}