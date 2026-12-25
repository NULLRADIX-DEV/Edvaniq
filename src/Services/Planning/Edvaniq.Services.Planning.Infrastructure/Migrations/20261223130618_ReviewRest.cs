using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Planning.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ReviewRest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BudgetMinutes",
                table: "Reviews",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "EarlierSessionIds",
                table: "Reviews",
                type: "json",
                nullable: false,
                defaultValueSql: "(JSON_ARRAY())"); // the version before writes no value
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BudgetMinutes",
                table: "Reviews");

            migrationBuilder.DropColumn(
                name: "EarlierSessionIds",
                table: "Reviews");
        }
    }
}
