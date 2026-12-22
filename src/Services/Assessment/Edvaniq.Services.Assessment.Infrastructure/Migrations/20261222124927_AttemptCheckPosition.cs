using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Assessment.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AttemptCheckPosition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CheckPosition",
                table: "Attempts",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Attempts_CheckPosition",
                table: "Attempts",
                columns: new[] { "OwnerId", "SessionId", "TopicId", "CheckPosition" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Attempts_CheckPosition",
                table: "Attempts");

            migrationBuilder.DropColumn(
                name: "CheckPosition",
                table: "Attempts");
        }
    }
}