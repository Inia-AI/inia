using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IniaAi.Migrations.PostgreSql.UserData
{
    /// <inheritdoc />
    public partial class ReportFileRevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReportFileRevisions",
                schema: "UserData",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    OrganizationId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    DocumentClass = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    FirstDocumentId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    ReplacedDocumentId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    ReplacementDocumentId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    ReplacedWordDocumentId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                    ReplacementWordDocumentId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                    Origin = table.Column<int>(type: "integer", nullable: false),
                    UserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    ProposalSetId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                    TurnId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                    Request = table.Column<string>(type: "text", nullable: true),
                    Explanation = table.Column<string>(type: "text", nullable: true),
                    RestoredVersion = table.Column<int>(type: "integer", nullable: true),
                    Cells = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportFileRevisions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportFileRevisions_OrganizationId_WorkflowExecutionId",
                schema: "UserData",
                table: "ReportFileRevisions",
                columns: new[] { "OrganizationId", "WorkflowExecutionId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportFileRevisions_WorkflowExecutionId_FirstDocumentId_Ver~",
                schema: "UserData",
                table: "ReportFileRevisions",
                columns: new[] { "WorkflowExecutionId", "FirstDocumentId", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportFileRevisions",
                schema: "UserData");
        }
    }
}
