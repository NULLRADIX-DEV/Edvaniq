using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Content.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CardRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CardRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    OwnerId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    TopicId = table.Column<Guid>(type: "char(36)", nullable: false),
                    LearningGoalId = table.Column<Guid>(type: "char(36)", nullable: true),
                    Status = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    Round = table.Column<int>(type: "int", nullable: false),
                    RequestedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ReadyAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    NewCards = table.Column<int>(type: "int", nullable: true),
                    SentKeys = table.Column<string>(type: "varchar(3400)", maxLength: 3400, nullable: true),
                    FailureCode = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    FailureReason = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    Charged = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Outages = table.Column<int>(type: "int", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CardRequests", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "CardRequestSections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    RequestId = table.Column<Guid>(type: "char(36)", nullable: false),
                    OwnerId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    DocumentId = table.Column<Guid>(type: "char(36)", nullable: false),
                    SectionId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CardRequestSections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CardRequestSections_CardRequests_RequestId",
                        column: x => x.RequestId,
                        principalTable: "CardRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_CardRequests_OwnerId",
                table: "CardRequests",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_CardRequests_OwnerId_TopicId",
                table: "CardRequests",
                columns: new[] { "OwnerId", "TopicId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CardRequests_Status_NextAttemptAt",
                table: "CardRequests",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CardRequestSections_DocumentId",
                table: "CardRequestSections",
                column: "DocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_CardRequestSections_OwnerId",
                table: "CardRequestSections",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_CardRequestSections_RequestId",
                table: "CardRequestSections",
                column: "RequestId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CardRequestSections");

            migrationBuilder.DropTable(
                name: "CardRequests");
        }
    }
}
