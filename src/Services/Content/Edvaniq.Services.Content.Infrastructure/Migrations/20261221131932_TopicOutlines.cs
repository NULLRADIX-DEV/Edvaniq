using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Content.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TopicOutlines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OutlineId",
                table: "AiAttempts",
                type: "char(36)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TopicOutlines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    OwnerId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    LearningGoalId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Subject = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: false),
                    Goal = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    Weeks = table.Column<int>(type: "int", nullable: false),
                    UsesTestDouble = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Status = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    TopicsJson = table.Column<string>(type: "longtext", nullable: true),
                    Model = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true),
                    PromptVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    FailureCode = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    FailureReason = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ReadyAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    AiOutages = table.Column<int>(type: "int", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TopicOutlines", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_TopicOutlines_OwnerId",
                table: "TopicOutlines",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_TopicOutlines_Status_NextAttemptAt",
                table: "TopicOutlines",
                columns: new[] { "Status", "NextAttemptAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TopicOutlines");

            migrationBuilder.DropColumn(
                name: "OutlineId",
                table: "AiAttempts");
        }
    }
}
