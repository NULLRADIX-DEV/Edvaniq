using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Planning.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SessionActivePeriod : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ActiveDayMilliseconds",
                table: "Sessions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "ActiveWeekMilliseconds",
                table: "Sessions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            // Nobody knows the split of older sessions, all of their time counts for the day they ended
            migrationBuilder.Sql("UPDATE `Sessions` SET `ActiveDayMilliseconds` = `ActiveMilliseconds`, `ActiveWeekMilliseconds` = `ActiveMilliseconds`;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ActiveDayMilliseconds",
                table: "Sessions");

            migrationBuilder.DropColumn(
                name: "ActiveWeekMilliseconds",
                table: "Sessions");
        }
    }
}