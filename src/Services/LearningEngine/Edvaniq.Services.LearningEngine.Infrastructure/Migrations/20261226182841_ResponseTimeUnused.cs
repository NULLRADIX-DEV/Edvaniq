using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.LearningEngine.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ResponseTimeUnused : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The version before still reads and writes the column, a later migration drops it
            migrationBuilder.Sql("ALTER TABLE `LearningRecords` ALTER COLUMN `ResponseTimeMs` SET DEFAULT 0;");
            migrationBuilder.Sql("UPDATE `LearningRecords` SET `ResponseTimeMs` = 0;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE `LearningRecords` ALTER COLUMN `ResponseTimeMs` DROP DEFAULT;");
        }
    }
}