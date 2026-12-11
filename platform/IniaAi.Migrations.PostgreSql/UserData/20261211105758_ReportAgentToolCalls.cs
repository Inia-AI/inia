using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IniaAi.Migrations.PostgreSql.UserData
{
    /// <inheritdoc />
    public partial class ReportAgentToolCalls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReportAgentToolCalls",
                schema: "UserData",
                columns: table => new
                {
                    Id = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    OrganizationId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    WorkflowExecutionId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    ConversationId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    TurnId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    UserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    Tool = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Repeated = table.Column<bool>(type: "boolean", nullable: false),
                    CalledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DurationMs = table.Column<int>(type: "integer", nullable: false),
                    ParagraphId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                    WorkbookId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                    BaseSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ArgumentsSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ProposalItemId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                    FromCurrency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    ToCurrency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    RateDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Ticker = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportAgentToolCalls", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportAgentToolCalls_AgentConversationTurns_TurnId",
                        column: x => x.TurnId,
                        principalSchema: "UserData",
                        principalTable: "AgentConversationTurns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportAgentToolCalls_OrganizationId_CalledAt",
                schema: "UserData",
                table: "ReportAgentToolCalls",
                columns: new[] { "OrganizationId", "CalledAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportAgentToolCalls_TurnId_Tool",
                schema: "UserData",
                table: "ReportAgentToolCalls",
                columns: new[] { "TurnId", "Tool" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportAgentToolCalls",
                schema: "UserData");
        }
    }
}
