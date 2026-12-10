using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IniaAi.Migrations.PostgreSql.UserData
{
    /// <inheritdoc />
    public partial class PeObservationUniquePerFundMonth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PrivateEquityMonitoringObservationJobs",
                schema: "UserData",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    PrivateEquityMonitoringObservationId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    JobId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedByUserId = table.Column<string>(type: "text", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeletedByUserId = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrivateEquityMonitoringObservationJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PrivateEquityMonitoringObservationJobs_PrivateEquityMonitor~",
                        column: x => x.PrivateEquityMonitoringObservationId,
                        principalSchema: "UserData",
                        principalTable: "PrivateEquityMonitoringObservations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PrivateEquityMonitoringObservationJobs_JobId",
                schema: "UserData",
                table: "PrivateEquityMonitoringObservationJobs",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_PrivateEquityMonitoringObservationJobs_PrivateEquityMonitor~",
                schema: "UserData",
                table: "PrivateEquityMonitoringObservationJobs",
                columns: new[] { "PrivateEquityMonitoringObservationId", "JobId" },
                unique: true);

            migrationBuilder.Sql("""
                DO $$
                DECLARE
                    v_now timestamptz := NOW();
                    v_conflict_header text := 'Conflicting values were reported for this fund and reporting month:';
                BEGIN
                    UPDATE "UserData"."PrivateEquityMonitoringObservations"
                    SET "ReportingDate" = (date_trunc('month', "ReportingDate" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC')
                    WHERE "IsDeleted" = false
                      AND "ErrorMessage" IS NULL
                      AND "FundId" IS NOT NULL
                      AND "ReportingDate" IS NOT NULL
                      AND "ReportingDate" <> (date_trunc('month', "ReportingDate" AT TIME ZONE 'UTC') AT TIME ZONE 'UTC');

                    CREATE TEMP TABLE pg_pe_ranked AS
                    WITH ranked AS (
                        SELECT
                            o."Id",
                            o."OrganizationId",
                            o."FundId",
                            o."ReportingDate",
                            o."JobId",
                            o."IsApproved",
                            o."IsBaseline",
                            o."CreatedAt",
                            ROW_NUMBER() OVER (
                                PARTITION BY o."OrganizationId", o."FundId", o."ReportingDate"
                                ORDER BY
                                    o."IsApproved" DESC,
                                    o."IsBaseline" DESC,
                                    CASE WHEN o."NetAssetValue" IS NOT NULL THEN 1 ELSE 0 END DESC,
                                    (
                                        CASE WHEN o."NetAssetValue" IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN o."NetWorth" IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN o."GrossIrr" IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN o."NetIrr" IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN o."RecallableCapital" IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN o."UncalledCapital" IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN o."TotalCommitment" IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN o."Distributions" IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN o."TotalAssets" IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN o."TotalLiabilities" IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN o."NumberOfInvestments" IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN NULLIF(BTRIM(o."Currency"), '') IS NOT NULL THEN 1 ELSE 0 END +
                                        CASE WHEN EXISTS (
                                            SELECT 1
                                            FROM "UserData"."PrivateEquityMonitoringAllocations" a
                                            WHERE a."PrivateEquityMonitoringObservationId" = o."Id"
                                              AND a."IsDeleted" = false
                                        ) THEN 1 ELSE 0 END
                                    ) DESC,
                                    o."CreatedAt" DESC,
                                    o."Id" DESC
                            ) AS "Rn",
                            COUNT(*) OVER (PARTITION BY o."OrganizationId", o."FundId", o."ReportingDate") AS "GroupCount"
                        FROM "UserData"."PrivateEquityMonitoringObservations" o
                        WHERE o."IsDeleted" = false
                          AND o."ErrorMessage" IS NULL
                          AND o."FundId" IS NOT NULL
                          AND o."ReportingDate" IS NOT NULL
                    )
                    SELECT
                        r."Id",
                        r."OrganizationId",
                        r."FundId",
                        r."ReportingDate",
                        r."JobId",
                        r."IsApproved",
                        r."IsBaseline",
                        r."CreatedAt",
                        r."Rn",
                        r."GroupCount",
                        s."Id" AS "SurvivorId"
                    FROM ranked r
                    JOIN ranked s
                      ON s."OrganizationId" = r."OrganizationId"
                     AND s."FundId" = r."FundId"
                     AND s."ReportingDate" = r."ReportingDate"
                     AND s."Rn" = 1;

                    INSERT INTO "UserData"."PrivateEquityMonitoringObservationJobs" ("Id", "PrivateEquityMonitoringObservationId", "JobId", "CreatedAt", "UpdatedAt", "IsDeleted")
                    SELECT
                        gen_random_uuid()::text,
                        t."ObservationId",
                        t."JobId",
                        t."MinCreatedAt",
                        t."MinCreatedAt",
                        false
                    FROM (
                        SELECT
                            COALESCE(r."SurvivorId", o."Id") AS "ObservationId",
                            BTRIM(o."JobId") AS "JobId",
                            MIN(o."CreatedAt") AS "MinCreatedAt"
                        FROM "UserData"."PrivateEquityMonitoringObservations" o
                        LEFT JOIN pg_pe_ranked r ON r."Id" = o."Id"
                        WHERE o."IsDeleted" = false
                          AND o."JobId" IS NOT NULL
                          AND BTRIM(o."JobId") <> ''
                        GROUP BY COALESCE(r."SurvivorId", o."Id"), BTRIM(o."JobId")
                    ) t
                    WHERE NOT EXISTS (
                        SELECT 1
                        FROM "UserData"."PrivateEquityMonitoringObservationJobs" existing
                        WHERE existing."PrivateEquityMonitoringObservationId" = t."ObservationId"
                          AND existing."JobId" = t."JobId"
                    );

                    IF EXISTS (SELECT 1 FROM pg_pe_ranked WHERE "GroupCount" > 1) THEN
                        CREATE TEMP TABLE pg_pe_alloc_sig AS
                        SELECT
                            a."PrivateEquityMonitoringObservationId" AS "ObsId",
                            string_agg(
                                COALESCE(UPPER(BTRIM(a."Name")), '') || '|' ||
                                COALESCE(UPPER(BTRIM(a."Sector")), '') || '|' ||
                                COALESCE(UPPER(BTRIM(a."Geography")), '') || '|' ||
                                COALESCE(a."FairMarketValue"::text, '') || '|' ||
                                COALESCE(a."Cost"::text, '') || '|' ||
                                COALESCE(a."Weightage"::text, ''),
                                ';;'
                                ORDER BY
                                    COALESCE(UPPER(BTRIM(a."Name")), ''),
                                    COALESCE(UPPER(BTRIM(a."Sector")), ''),
                                    COALESCE(UPPER(BTRIM(a."Geography")), ''),
                                    COALESCE(a."FairMarketValue"::text, ''),
                                    COALESCE(a."Cost"::text, ''),
                                    COALESCE(a."Weightage"::text, '')
                            ) AS "AllocSig"
                        FROM "UserData"."PrivateEquityMonitoringAllocations" a
                        JOIN pg_pe_ranked r ON r."Id" = a."PrivateEquityMonitoringObservationId"
                        WHERE r."GroupCount" > 1
                          AND a."IsDeleted" = false
                        GROUP BY a."PrivateEquityMonitoringObservationId";

                        CREATE TEMP TABLE pg_pe_group_summary AS
                        SELECT
                            s."Id" AS "SurvivorId",
                            s."IsApproved" AS "PreIsApproved",
                            s."IsBaseline" AS "PreIsBaseline",
                            s."NetAssetValue" AS "PreNav",
                            s."NetWorth" AS "PreNetWorth",
                            s."UncalledCapital" AS "PreUncalled",
                            (SELECT COUNT(DISTINCT o."NetWorth") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."NetWorth" IS NOT NULL) > 1 AS "HasNetWorthConflict",
                            EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."NetWorth" IS NOT NULL) AS "LoserHasNetWorth",
                            CASE
                                WHEN s."IsApproved" OR s."IsBaseline" THEN false
                                ELSE EXISTS (
                                    SELECT 1
                                    FROM pg_pe_ranked r2
                                    JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id"
                                    WHERE r2."SurvivorId" = s."Id"
                                      AND r2."Rn" > 1
                                      AND (
                                          (s."NetAssetValue" IS NULL AND o."NetAssetValue" IS NOT NULL)
                                          OR (s."NetWorth" IS NULL AND o."NetWorth" IS NOT NULL)
                                          OR (s."GrossIrr" IS NULL AND o."GrossIrr" IS NOT NULL)
                                          OR (s."NetIrr" IS NULL AND o."NetIrr" IS NOT NULL)
                                          OR (s."RecallableCapital" IS NULL AND o."RecallableCapital" IS NOT NULL)
                                          OR (s."UncalledCapital" IS NULL AND o."UncalledCapital" IS NOT NULL)
                                          OR (s."TotalCommitment" IS NULL AND o."TotalCommitment" IS NOT NULL)
                                          OR (s."Distributions" IS NULL AND o."Distributions" IS NOT NULL)
                                          OR (s."TotalAssets" IS NULL AND o."TotalAssets" IS NOT NULL)
                                          OR (s."TotalLiabilities" IS NULL AND o."TotalLiabilities" IS NOT NULL)
                                          OR (s."NumberOfInvestments" IS NULL AND o."NumberOfInvestments" IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."Currency"), '') IS NULL AND NULLIF(BTRIM(o."Currency"), '') IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."FundManagerId"), '') IS NULL AND NULLIF(BTRIM(o."FundManagerId"), '') IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."FundManager"), '') IS NULL AND NULLIF(BTRIM(o."FundManager"), '') IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."FundName"), '') IS NULL AND NULLIF(BTRIM(o."FundName"), '') IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."FundStrategy"), '') IS NULL AND NULLIF(BTRIM(o."FundStrategy"), '') IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."FundAssetGeography"), '') IS NULL AND NULLIF(BTRIM(o."FundAssetGeography"), '') IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."FundAssetSector"), '') IS NULL AND NULLIF(BTRIM(o."FundAssetSector"), '') IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."Vintage"), '') IS NULL AND NULLIF(BTRIM(o."Vintage"), '') IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."Term"), '') IS NULL AND NULLIF(BTRIM(o."Term"), '') IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."DiversificationAssessment"), '') IS NULL AND NULLIF(BTRIM(o."DiversificationAssessment"), '') IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."ConcentrationSummary"), '') IS NULL AND NULLIF(BTRIM(o."ConcentrationSummary"), '') IS NOT NULL)
                                          OR (NULLIF(BTRIM(s."ConcentrationFlags"), '') IS NULL AND NULLIF(BTRIM(o."ConcentrationFlags"), '') IS NOT NULL)
                                          OR (NOT EXISTS (SELECT 1 FROM pg_pe_alloc_sig sa WHERE sa."ObsId" = s."Id") AND EXISTS (SELECT 1 FROM pg_pe_alloc_sig la WHERE la."ObsId" = r2."Id"))
                                      )
                                )
                            END AS "WillBackfill",
                            false AS "RecalculatedNetWorth",
                            (SELECT COUNT(*) FROM pg_pe_ranked r2 WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1)::int AS "LoserCount",
                            (SELECT string_agg(r2."Id", ', ' ORDER BY r2."CreatedAt", r2."Id") FROM pg_pe_ranked r2 WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1) AS "LoserIds",
                            NULLIF(concat_ws(E'\n',
                                CASE WHEN (SELECT COUNT(DISTINCT o."NetAssetValue") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."NetAssetValue" IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND s."NetAssetValue" IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."NetAssetValue" IS NOT NULL))
                                    THEN '- NAV: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT o."NetAssetValue"::text AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."NetAssetValue" IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT o."NetWorth") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."NetWorth" IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND s."NetWorth" IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."NetWorth" IS NOT NULL))
                                    THEN '- Net worth: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT o."NetWorth"::text AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."NetWorth" IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT o."TotalCommitment") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."TotalCommitment" IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND s."TotalCommitment" IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."TotalCommitment" IS NOT NULL))
                                    THEN '- Total commitment: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT o."TotalCommitment"::text AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."TotalCommitment" IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT o."UncalledCapital") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."UncalledCapital" IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND s."UncalledCapital" IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."UncalledCapital" IS NOT NULL))
                                    THEN '- Uncalled capital: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT o."UncalledCapital"::text AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."UncalledCapital" IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT o."RecallableCapital") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."RecallableCapital" IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND s."RecallableCapital" IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."RecallableCapital" IS NOT NULL))
                                    THEN '- Recallable capital: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT o."RecallableCapital"::text AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."RecallableCapital" IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT o."Distributions") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."Distributions" IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND s."Distributions" IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."Distributions" IS NOT NULL))
                                    THEN '- Distributions: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT o."Distributions"::text AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."Distributions" IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT o."TotalAssets") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."TotalAssets" IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND s."TotalAssets" IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."TotalAssets" IS NOT NULL))
                                    THEN '- Total assets: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT o."TotalAssets"::text AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."TotalAssets" IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT o."TotalLiabilities") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."TotalLiabilities" IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND s."TotalLiabilities" IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."TotalLiabilities" IS NOT NULL))
                                    THEN '- Total liabilities: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT o."TotalLiabilities"::text AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."TotalLiabilities" IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT o."GrossIrr") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."GrossIrr" IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND s."GrossIrr" IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."GrossIrr" IS NOT NULL))
                                    THEN '- Gross IRR: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT o."GrossIrr"::text AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."GrossIrr" IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT o."NetIrr") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."NetIrr" IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND s."NetIrr" IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."NetIrr" IS NOT NULL))
                                    THEN '- Net IRR: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT o."NetIrr"::text AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."NetIrr" IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT o."NumberOfInvestments") FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."NumberOfInvestments" IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND s."NumberOfInvestments" IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."NumberOfInvestments" IS NOT NULL))
                                    THEN '- Number of investments: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT o."NumberOfInvestments"::text AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND o."NumberOfInvestments" IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT UPPER(BTRIM(o."Currency"))) FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND NULLIF(BTRIM(o."Currency"), '') IS NOT NULL) > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND NULLIF(BTRIM(s."Currency"), '') IS NULL AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."Currency"), '') IS NOT NULL))
                                    THEN '- Currency: ' || (SELECT string_agg(v, ', ' ORDER BY v) FROM (SELECT DISTINCT UPPER(BTRIM(o."Currency")) AS v FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND NULLIF(BTRIM(o."Currency"), '') IS NOT NULL) t) END,
                                CASE WHEN (SELECT COUNT(DISTINCT a."AllocSig") FROM pg_pe_ranked r2 JOIN pg_pe_alloc_sig a ON a."ObsId" = r2."Id" WHERE r2."SurvivorId" = s."Id") > 1
                                       OR ((s."IsApproved" OR s."IsBaseline") AND NOT EXISTS (SELECT 1 FROM pg_pe_alloc_sig sa WHERE sa."ObsId" = s."Id") AND EXISTS (SELECT 1 FROM pg_pe_ranked r2 JOIN pg_pe_alloc_sig la ON la."ObsId" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1))
                                    THEN '- Holdings: contributing runs reported different holdings' END
                            ), '') AS "Conflicts"
                        FROM (SELECT DISTINCT "SurvivorId" FROM pg_pe_ranked WHERE "GroupCount" > 1) g
                        JOIN "UserData"."PrivateEquityMonitoringObservations" s ON s."Id" = g."SurvivorId";

                        UPDATE "UserData"."PrivateEquityMonitoringObservations" s
                        SET
                            "NetAssetValue" = COALESCE(s."NetAssetValue", (SELECT o."NetAssetValue" FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."NetAssetValue" IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "NetWorth" = COALESCE(s."NetWorth", (SELECT o."NetWorth" FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."NetWorth" IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "GrossIrr" = COALESCE(s."GrossIrr", (SELECT o."GrossIrr" FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."GrossIrr" IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "NetIrr" = COALESCE(s."NetIrr", (SELECT o."NetIrr" FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."NetIrr" IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "RecallableCapital" = COALESCE(s."RecallableCapital", (SELECT o."RecallableCapital" FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."RecallableCapital" IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "UncalledCapital" = COALESCE(s."UncalledCapital", (SELECT o."UncalledCapital" FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."UncalledCapital" IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "TotalCommitment" = COALESCE(s."TotalCommitment", (SELECT o."TotalCommitment" FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."TotalCommitment" IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "Distributions" = COALESCE(s."Distributions", (SELECT o."Distributions" FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."Distributions" IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "TotalAssets" = COALESCE(s."TotalAssets", (SELECT o."TotalAssets" FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."TotalAssets" IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "TotalLiabilities" = COALESCE(s."TotalLiabilities", (SELECT o."TotalLiabilities" FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."TotalLiabilities" IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "NumberOfInvestments" = COALESCE(s."NumberOfInvestments", (SELECT o."NumberOfInvestments" FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND o."NumberOfInvestments" IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "Currency" = COALESCE(NULLIF(BTRIM(s."Currency"), ''), (SELECT NULLIF(BTRIM(o."Currency"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."Currency"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "FundManagerId" = COALESCE(NULLIF(BTRIM(s."FundManagerId"), ''), (SELECT NULLIF(BTRIM(o."FundManagerId"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."FundManagerId"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "FundManager" = COALESCE(NULLIF(BTRIM(s."FundManager"), ''), (SELECT NULLIF(BTRIM(o."FundManager"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."FundManager"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "FundName" = COALESCE(NULLIF(BTRIM(s."FundName"), ''), (SELECT NULLIF(BTRIM(o."FundName"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."FundName"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "FundStrategy" = COALESCE(NULLIF(BTRIM(s."FundStrategy"), ''), (SELECT NULLIF(BTRIM(o."FundStrategy"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."FundStrategy"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "FundAssetGeography" = COALESCE(NULLIF(BTRIM(s."FundAssetGeography"), ''), (SELECT NULLIF(BTRIM(o."FundAssetGeography"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."FundAssetGeography"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "FundAssetSector" = COALESCE(NULLIF(BTRIM(s."FundAssetSector"), ''), (SELECT NULLIF(BTRIM(o."FundAssetSector"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."FundAssetSector"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "Vintage" = COALESCE(NULLIF(BTRIM(s."Vintage"), ''), (SELECT NULLIF(BTRIM(o."Vintage"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."Vintage"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "Term" = COALESCE(NULLIF(BTRIM(s."Term"), ''), (SELECT NULLIF(BTRIM(o."Term"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."Term"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "DiversificationAssessment" = COALESCE(NULLIF(BTRIM(s."DiversificationAssessment"), ''), (SELECT NULLIF(BTRIM(o."DiversificationAssessment"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."DiversificationAssessment"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "ConcentrationSummary" = COALESCE(NULLIF(BTRIM(s."ConcentrationSummary"), ''), (SELECT NULLIF(BTRIM(o."ConcentrationSummary"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."ConcentrationSummary"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1)),
                            "ConcentrationFlags" = COALESCE(NULLIF(BTRIM(s."ConcentrationFlags"), ''), (SELECT NULLIF(BTRIM(o."ConcentrationFlags"), '') FROM pg_pe_ranked r2 JOIN "UserData"."PrivateEquityMonitoringObservations" o ON o."Id" = r2."Id" WHERE r2."SurvivorId" = s."Id" AND r2."Rn" > 1 AND NULLIF(BTRIM(o."ConcentrationFlags"), '') IS NOT NULL ORDER BY r2."Rn" LIMIT 1))
                        FROM pg_pe_group_summary gs
                        WHERE gs."SurvivorId" = s."Id"
                          AND NOT gs."PreIsApproved"
                          AND NOT gs."PreIsBaseline";

                        WITH alloc_donor AS (
                            SELECT
                                r."SurvivorId",
                                r."Id" AS "DonorId",
                                ROW_NUMBER() OVER (PARTITION BY r."SurvivorId" ORDER BY r."Rn") AS "DonorRn"
                            FROM pg_pe_ranked r
                            JOIN pg_pe_group_summary gs ON gs."SurvivorId" = r."SurvivorId"
                            WHERE r."Rn" > 1
                              AND NOT gs."PreIsApproved"
                              AND NOT gs."PreIsBaseline"
                              AND NOT EXISTS (SELECT 1 FROM pg_pe_alloc_sig sa WHERE sa."ObsId" = gs."SurvivorId")
                              AND EXISTS (SELECT 1 FROM pg_pe_alloc_sig la WHERE la."ObsId" = r."Id")
                        )
                        UPDATE "UserData"."PrivateEquityMonitoringAllocations" a
                        SET "PrivateEquityMonitoringObservationId" = d."SurvivorId",
                            "UpdatedAt" = v_now
                        FROM alloc_donor d
                        WHERE d."DonorId" = a."PrivateEquityMonitoringObservationId"
                          AND d."DonorRn" = 1
                          AND a."IsDeleted" = false;

                        UPDATE pg_pe_group_summary gs
                        SET "RecalculatedNetWorth" = true
                        FROM "UserData"."PrivateEquityMonitoringObservations" s
                        WHERE s."Id" = gs."SurvivorId"
                          AND NOT gs."PreIsApproved"
                          AND NOT gs."PreIsBaseline"
                          AND NOT gs."HasNetWorthConflict"
                          AND s."NetAssetValue" IS NOT NULL
                          AND s."UncalledCapital" IS NOT NULL
                          AND (
                              gs."PreNetWorth" IS NULL
                              OR (
                                  gs."PreUncalled" IS NULL
                                  AND gs."PreNetWorth" = gs."PreNav"
                                  AND NOT gs."LoserHasNetWorth"
                              )
                          )
                          AND (s."NetWorth" IS NULL OR s."NetWorth" <> s."NetAssetValue" + s."UncalledCapital");

                        UPDATE "UserData"."PrivateEquityMonitoringObservations" s
                        SET "NetWorth" = s."NetAssetValue" + s."UncalledCapital"
                        FROM pg_pe_group_summary gs
                        WHERE gs."SurvivorId" = s."Id"
                          AND gs."RecalculatedNetWorth";

                        UPDATE "UserData"."PrivateEquityMonitoringObservations" s
                        SET
                            "UpdatedAt" = CASE
                                WHEN gs."Conflicts" IS NOT NULL OR gs."WillBackfill" OR gs."RecalculatedNetWorth" THEN v_now
                                ELSE s."UpdatedAt"
                            END,
                            "WarningMessage" = CASE
                                WHEN gs."Conflicts" IS NULL THEN s."WarningMessage"
                                WHEN NULLIF(BTRIM(s."WarningMessage"), '') IS NULL
                                    THEN v_conflict_header || E'\n' || gs."Conflicts"
                                WHEN s."WarningMessage" LIKE '%' || v_conflict_header || '%'
                                    THEN s."WarningMessage" || E'\n' || gs."Conflicts"
                                ELSE s."WarningMessage" || E'\n\n' || v_conflict_header || E'\n' || gs."Conflicts"
                            END
                        FROM pg_pe_group_summary gs
                        WHERE gs."SurvivorId" = s."Id";

                        INSERT INTO "UserData"."PrivateEquityMonitoringObservationAudits" ("Id", "PrivateEquityMonitoringObservationId", "Description", "Timestamp", "CreatedAt", "UpdatedAt", "IsDeleted")
                        SELECT
                            gen_random_uuid()::text,
                            gs."SurvivorId",
                            'Deduplicated ' || gs."LoserCount" || ' duplicate observation(s) (' || gs."LoserIds" || ') during migration.'
                                || CASE WHEN gs."WillBackfill" THEN ' Backfilled blank fields.' ELSE '' END
                                || CASE WHEN gs."RecalculatedNetWorth" THEN ' Recalculated NetWorth after gap-fill.' ELSE '' END
                                || CASE WHEN gs."Conflicts" IS NULL THEN '' ELSE ' Conflicting values: ' || replace(gs."Conflicts", E'\n', ' ') END,
                            v_now,
                            v_now,
                            v_now,
                            false
                        FROM pg_pe_group_summary gs;

                        UPDATE "UserData"."PrivateEquityMonitoringObservations" o
                        SET "IsDeleted" = true,
                            "DeletedAt" = v_now,
                            "UpdatedAt" = v_now
                        FROM pg_pe_ranked r
                        WHERE r."Id" = o."Id"
                          AND r."GroupCount" > 1
                          AND r."Rn" > 1;

                        DROP TABLE pg_pe_group_summary;
                        DROP TABLE pg_pe_alloc_sig;
                    END IF;

                    DROP TABLE pg_pe_ranked;
                END $$;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_PrivateEquityMonitoringObservations_OrganizationId_FundId_R~",
                schema: "UserData",
                table: "PrivateEquityMonitoringObservations",
                columns: new[] { "OrganizationId", "FundId", "ReportingDate" },
                unique: true,
                filter: "\"FundId\" IS NOT NULL AND \"ReportingDate\" IS NOT NULL AND \"ErrorMessage\" IS NULL AND \"IsDeleted\" = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PrivateEquityMonitoringObservationJobs",
                schema: "UserData");

            migrationBuilder.DropIndex(
                name: "IX_PrivateEquityMonitoringObservations_OrganizationId_FundId_R~",
                schema: "UserData",
                table: "PrivateEquityMonitoringObservations");
        }
    }
}
