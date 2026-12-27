using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Planning.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class KeptPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PlanMemories",
                columns: table => new
                {
                    OwnerId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    Version = table.Column<int>(type: "int", nullable: false),
                    Goals = table.Column<string>(type: "json", nullable: false),
                    Days = table.Column<string>(type: "json", nullable: false),
                    OldestDay = table.Column<DateTime>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlanMemories", x => x.OwnerId);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "PlannedBlocks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    OwnerId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    LearningGoalId = table.Column<Guid>(type: "char(36)", nullable: false),
                    StudyDay = table.Column<DateTime>(type: "date", nullable: false),
                    TopicId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Kind = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    Minutes = table.Column<int>(type: "int", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlannedBlocks", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_PlanMemories_OldestDay",
                table: "PlanMemories",
                column: "OldestDay");

            migrationBuilder.CreateIndex(
                name: "IX_PlanMemories_OwnerId",
                table: "PlanMemories",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_PlannedBlocks_OwnerId",
                table: "PlannedBlocks",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_PlannedBlocks_OwnerId_StudyDay",
                table: "PlannedBlocks",
                columns: new[] { "OwnerId", "StudyDay" });

            migrationBuilder.CreateIndex(
                name: "IX_PlannedBlocks_StudyDay",
                table: "PlannedBlocks",
                column: "StudyDay");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlanMemories");

            migrationBuilder.DropTable(
                name: "PlannedBlocks");
        }
    }
}
