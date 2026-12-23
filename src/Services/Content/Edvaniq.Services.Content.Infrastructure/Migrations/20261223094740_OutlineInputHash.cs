using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Content.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OutlineInputHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "InputHash",
                table: "TopicOutlines",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_TopicOutlines_OwnerId_InputHash",
                table: "TopicOutlines",
                columns: new[] { "OwnerId", "InputHash" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TopicOutlines_OwnerId_InputHash",
                table: "TopicOutlines");

            migrationBuilder.DropColumn(
                name: "InputHash",
                table: "TopicOutlines");
        }
    }
}
