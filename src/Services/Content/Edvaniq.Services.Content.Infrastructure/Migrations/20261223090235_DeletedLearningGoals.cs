using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Content.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DeletedLearningGoals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DeletedLearningGoals",
                columns: table => new
                {
                    LearningGoalId = table.Column<Guid>(type: "char(36)", nullable: false),
                    OwnerId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    DeleteOwnCards = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Swept = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeletedLearningGoals", x => new { x.OwnerId, x.LearningGoalId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_DeletedLearningGoals_DeletedAt",
                table: "DeletedLearningGoals",
                column: "DeletedAt");

            migrationBuilder.CreateIndex(
                name: "IX_DeletedLearningGoals_OwnerId",
                table: "DeletedLearningGoals",
                column: "OwnerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeletedLearningGoals");
        }
    }
}
