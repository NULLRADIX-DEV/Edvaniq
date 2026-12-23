using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Flashcards.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class GeneratedCards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "DocumentId",
                table: "Cards",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ModelId",
                table: "Cards",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Origin",
                table: "Cards",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Own");

            migrationBuilder.AddColumn<string>(
                name: "PromptVersion",
                table: "Cards",
                type: "varchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SectionId",
                table: "Cards",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TextChanged",
                table: "Cards",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "DeletedDocuments",
                columns: table => new
                {
                    DocumentId = table.Column<Guid>(type: "char(36)", nullable: false),
                    OwnerId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeletedDocuments", x => new { x.OwnerId, x.DocumentId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_Cards_OwnerId_DocumentId",
                table: "Cards",
                columns: new[] { "OwnerId", "DocumentId" });

            migrationBuilder.CreateIndex(
                name: "IX_DeletedDocuments_OwnerId",
                table: "DeletedDocuments",
                column: "OwnerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeletedDocuments");

            migrationBuilder.DropIndex(
                name: "IX_Cards_OwnerId_DocumentId",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "DocumentId",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "ModelId",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "Origin",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "PromptVersion",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "SectionId",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "TextChanged",
                table: "Cards");
        }
    }
}
