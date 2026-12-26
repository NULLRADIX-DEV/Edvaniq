using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class UnusedAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ApprovalRevokedAt",
                table: "Accounts",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletionNoticeAt",
                table: "Accounts",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NoticeRefusals",
                table: "Accounts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "NoticeRefusedOn",
                table: "Accounts",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NoticeRefusedSince",
                table: "Accounts",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UnusedSince",
                table: "Accounts",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ApprovalRevokedAt",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "DeletionNoticeAt",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "NoticeRefusals",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "NoticeRefusedOn",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "NoticeRefusedSince",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "UnusedSince",
                table: "Accounts");
        }
    }
}
