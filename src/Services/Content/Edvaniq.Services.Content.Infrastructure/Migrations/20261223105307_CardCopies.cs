using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Content.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CardCopies : Migration
    {
        // The table stays for the version before, a later migration drops it
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("DELETE FROM Cards;");

        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
