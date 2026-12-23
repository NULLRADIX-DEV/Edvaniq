using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Content.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class LearningTexts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Generations",
                table: "Lessons",
                type: "int",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.AddColumn<string>(
                name: "Model",
                table: "Lessons",
                type: "varchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PromptVersion",
                table: "Lessons",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "StartedAt",
                table: "Lessons",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ForLesson",
                table: "GenerationCharges",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Generations",
                table: "Lessons");

            migrationBuilder.DropColumn(
                name: "Model",
                table: "Lessons");

            migrationBuilder.DropColumn(
                name: "PromptVersion",
                table: "Lessons");

            migrationBuilder.DropColumn(
                name: "StartedAt",
                table: "Lessons");

            migrationBuilder.DropColumn(
                name: "ForLesson",
                table: "GenerationCharges");
        }
    }
}
