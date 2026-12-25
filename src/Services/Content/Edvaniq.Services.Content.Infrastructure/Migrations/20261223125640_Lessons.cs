using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Content.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Lessons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ConfirmedAt",
                table: "TopicOutlines",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ConfirmedTopicsJson",
                table: "TopicOutlines",
                type: "longtext",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Lessons",
                columns: table => new
                {
                    DocumentId = table.Column<Guid>(type: "char(36)", nullable: false),
                    OwnerId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    OutlineId = table.Column<Guid>(type: "char(36)", nullable: false),
                    LearningGoalId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    SectionsJson = table.Column<string>(type: "longtext", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Lessons", x => x.DocumentId);
                    table.ForeignKey(
                        name: "FK_Lessons_Documents_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "Documents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_Lessons_OutlineId",
                table: "Lessons",
                column: "OutlineId");

            migrationBuilder.CreateIndex(
                name: "IX_Lessons_OwnerId",
                table: "Lessons",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Lessons_OwnerId_LearningGoalId_Position",
                table: "Lessons",
                columns: new[] { "OwnerId", "LearningGoalId", "Position" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Lessons");

            migrationBuilder.DropColumn(
                name: "ConfirmedAt",
                table: "TopicOutlines");

            migrationBuilder.DropColumn(
                name: "ConfirmedTopicsJson",
                table: "TopicOutlines");
        }
    }
}
