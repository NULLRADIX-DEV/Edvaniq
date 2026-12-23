using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Edvaniq.Services.Content.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class FlaggedAnswers : Migration
    {
        // Real answers start with blank lines, and TRIM only takes spaces
        public const string DeleteFlagged =
            "DELETE FROM AiAnswers WHERE Purpose = 'moderation' AND REGEXP_LIKE(Answer, '^[[:space:]]*unsafe', 'i');";

        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql(DeleteFlagged);

        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
