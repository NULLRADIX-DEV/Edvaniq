using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Planning.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class LearningGoalConfirmations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ContentConfirmedAt",
                table: "DeletedLearningGoals",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "KnowledgeConfirmedAt",
                table: "DeletedLearningGoals",
                type: "datetime(6)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ContentConfirmedAt",
                table: "DeletedLearningGoals");

            migrationBuilder.DropColumn(
                name: "KnowledgeConfirmedAt",
                table: "DeletedLearningGoals");
        }
    }
}
