using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Flashcards.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CardSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "Difficulty",
                table: "Cards",
                type: "double",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DueOn",
                table: "Cards",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastReviewOn",
                table: "Cards",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Stability",
                table: "Cards",
                type: "double",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Cards_OwnerId_DueOn",
                table: "Cards",
                columns: new[] { "OwnerId", "DueOn" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Cards_OwnerId_DueOn",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "Difficulty",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "DueOn",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "LastReviewOn",
                table: "Cards");

            migrationBuilder.DropColumn(
                name: "Stability",
                table: "Cards");
        }
    }
}
