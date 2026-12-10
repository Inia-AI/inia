using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IniaAi.Migrations.Mssql.UserData
{
    /// <inheritdoc />
    public partial class ReportParagraphRevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReportParagraphRevisions",
                schema: "UserData",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    OrganizationId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ReportParagraphId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Origin = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    OldTitle = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    NewTitle = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    OldSubtitle = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    NewSubtitle = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    OldContent = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    NewContent = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ProposalSetId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    TurnId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    Request = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Explanation = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SeenSha256 = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    FigureSources = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportParagraphRevisions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportParagraphRevisions_OrganizationId_WorkflowExecutionId",
                schema: "UserData",
                table: "ReportParagraphRevisions",
                columns: new[] { "OrganizationId", "WorkflowExecutionId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportParagraphRevisions_ReportParagraphId",
                schema: "UserData",
                table: "ReportParagraphRevisions",
                column: "ReportParagraphId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportParagraphRevisions",
                schema: "UserData");
        }
    }
}
