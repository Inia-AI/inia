using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IniaAi.Migrations.Mssql.UserData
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
                type: "nvarchar(max)",
                nullable: false,
                defaultValueSql: "N'[]'");

            migrationBuilder.AddColumn<int>(
                name: "RestoredVersion",
                schema: "UserData",
                table: "ReportParagraphRevisions",
                type: "int",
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
