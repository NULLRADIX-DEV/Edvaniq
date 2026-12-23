using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Assessment.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ReviewQuizzes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BlockQuizzes_OwnerId_BlockId",
                table: "BlockQuizzes");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "BlockQuizzes",
                type: "varchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Topic");

            migrationBuilder.CreateIndex(
                name: "IX_BlockQuizzes_OwnerId_BlockId_Kind",
                table: "BlockQuizzes",
                columns: new[] { "OwnerId", "BlockId", "Kind" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BlockQuizzes_OwnerId_BlockId_Kind",
                table: "BlockQuizzes");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "BlockQuizzes");

            migrationBuilder.CreateIndex(
                name: "IX_BlockQuizzes_OwnerId_BlockId",
                table: "BlockQuizzes",
                columns: new[] { "OwnerId", "BlockId" },
                unique: true);
        }
    }
}
