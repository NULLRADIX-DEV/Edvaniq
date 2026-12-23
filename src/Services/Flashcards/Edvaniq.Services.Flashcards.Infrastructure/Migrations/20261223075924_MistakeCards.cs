using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Flashcards.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MistakeCards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Explanation",
                table: "Cards",
                type: "varchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "QuestionId",
                table: "Cards",
                type: "char(36)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Cards_OwnerId_QuestionId",
                table: "Cards",
                columns: new[] { "OwnerId", "QuestionId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Cards_OwnerId_QuestionId",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "Explanation",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "QuestionId",
                table: "Cards");
        }
    }
}
