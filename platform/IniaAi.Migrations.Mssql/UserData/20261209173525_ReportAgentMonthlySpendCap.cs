using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IniaAi.Migrations.Mssql.UserData
{
    /// <inheritdoc />
    public partial class ReportAgentMonthlySpendCap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ReportAgentMonthlySpendCapSetAt",
                schema: "UserData",
                table: "Organizations",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReportAgentMonthlySpendCapSetByUserId",
                schema: "UserData",
                table: "Organizations",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ReportAgentMonthlySpendCapUsd",
                schema: "UserData",
                table: "Organizations",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReportAgentMonthlySpendCapSetAt",
                schema: "UserData",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "ReportAgentMonthlySpendCapSetByUserId",
                schema: "UserData",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "ReportAgentMonthlySpendCapUsd",
                schema: "UserData",
                table: "Organizations");
        }
    }
}
