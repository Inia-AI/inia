using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IniaAi.Migrations.PostgreSql.UserData
{
    /// <inheritdoc />
    public partial class ReportProposalSets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProposalSetId",
                schema: "UserData",
                table: "ReportAgentTurns",
                type: "character varying(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ReportProposalSets",
                schema: "UserData",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    OrganizationId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    ConversationId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    TurnId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    State = table.Column<int>(type: "integer", nullable: false),
                    StaleReason = table.Column<int>(type: "integer", nullable: true),
                    HeadlineWarning = table.Column<string>(type: "text", nullable: true),
                    Version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    AcceptedVersion = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    DecidedByUserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportProposalSets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportProposalSets_AgentConversationTurns_TurnId",
                        column: x => x.TurnId,
                        principalSchema: "UserData",
                        principalTable: "AgentConversationTurns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReportProposalItems",
                schema: "UserData",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    SetId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    TargetId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    BaseSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OldContent = table.Column<string>(type: "text", nullable: true),
                    NewContent = table.Column<string>(type: "text", nullable: false),
                    Explanation = table.Column<string>(type: "text", nullable: false),
                    SourcesJson = table.Column<string>(type: "text", nullable: true),
                    ArgumentsSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportProposalItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportProposalItems_ReportProposalSets_SetId",
                        column: x => x.SetId,
                        principalSchema: "UserData",
                        principalTable: "ReportProposalSets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportProposalItems_SetId_Kind_TargetId",
                schema: "UserData",
                table: "ReportProposalItems",
                columns: new[] { "SetId", "Kind", "TargetId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReportProposalSets_OrganizationId_WorkflowExecutionId",
                schema: "UserData",
                table: "ReportProposalSets",
                columns: new[] { "OrganizationId", "WorkflowExecutionId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportProposalSets_TurnId",
                schema: "UserData",
                table: "ReportProposalSets",
                column: "TurnId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportProposalItems",
                schema: "UserData");

            migrationBuilder.DropTable(
                name: "ReportProposalSets",
                schema: "UserData");

            migrationBuilder.DropColumn(
                name: "ProposalSetId",
                schema: "UserData",
                table: "ReportAgentTurns");
        }
    }
}
