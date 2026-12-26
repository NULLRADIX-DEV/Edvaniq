using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Content.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DirectOutlines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AreasJson",
                table: "TopicOutlines",
                type: "longtext",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Direct",
                table: "TopicOutlines",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AreasJson",
                table: "TopicOutlines");

            migrationBuilder.DropColumn(
                name: "Direct",
                table: "TopicOutlines");
        }
    }
}
