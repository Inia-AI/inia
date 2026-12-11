using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IniaAi.Migrations.PostgreSql.UserData
{
    /// <inheritdoc />
    public partial class ReportParagraphRevisionRestore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DroppedCitations",
                schema: "UserData",
                table: "ReportParagraphRevisions",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            migrationBuilder.AddColumn<int>(
                name: "RestoredVersion",
                schema: "UserData",
                table: "ReportParagraphRevisions",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DroppedCitations",
                schema: "UserData",
                table: "ReportParagraphRevisions");

            migrationBuilder.DropColumn(
                name: "RestoredVersion",
                schema: "UserData",
                table: "ReportParagraphRevisions");
        }
    }
}
