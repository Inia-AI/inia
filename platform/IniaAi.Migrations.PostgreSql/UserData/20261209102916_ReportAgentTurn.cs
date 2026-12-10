using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IniaAi.Migrations.PostgreSql.UserData
{
    /// <inheritdoc />
    public partial class ReportAgentTurn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LimitReached",
                schema: "UserData",
                table: "AgentConversationTurns",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ReportAgentTurns",
                schema: "UserData",
                columns: table => new
                {
                    TurnId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    ConversationId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    PlaceJson = table.Column<string>(type: "text", nullable: true),
                    CitationsJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportAgentTurns", x => x.TurnId);
                    table.ForeignKey(
                        name: "FK_ReportAgentTurns_AgentConversations_ConversationId",
                        column: x => x.ConversationId,
                        principalSchema: "UserData",
                        principalTable: "AgentConversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportAgentTurns_ConversationId",
                schema: "UserData",
                table: "ReportAgentTurns",
                column: "ConversationId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportAgentTurns",
                schema: "UserData");

            migrationBuilder.DropColumn(
                name: "LimitReached",
                schema: "UserData",
                table: "AgentConversationTurns");
        }
    }
}
