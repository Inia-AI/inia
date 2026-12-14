using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IniaAi.Migrations.PostgreSql.UserData
{
    /// <inheritdoc />
    public partial class ReportFigureNotice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FigureNotice",
                schema: "UserData",
                table: "ReportProposalSets",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TurnId",
                schema: "UserData",
                table: "ReportProposalItems",
                type: "character varying(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FigureNotice",
                schema: "UserData",
                table: "ReportParagraphRevisions",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FigureNotice",
                schema: "UserData",
                table: "ReportProposalSets");

            migrationBuilder.DropColumn(
                name: "TurnId",
                schema: "UserData",
                table: "ReportProposalItems");

            migrationBuilder.DropColumn(
                name: "FigureNotice",
                schema: "UserData",
                table: "ReportParagraphRevisions");
        }
    }
}
