using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IniaAi.Migrations.Mssql.UserData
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
                    Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    PrivateEquityMonitoringObservationId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    JobId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedByUserId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeletedByUserId = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrivateEquityMonitoringObservationJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PrivateEquityMonitoringObservationJobs_PrivateEquityMonitoringObservations_PrivateEquityMonitoringObservationId",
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
                name: "IX_PrivateEquityMonitoringObservationJobs_PrivateEquityMonitoringObservationId_JobId",
                schema: "UserData",
                table: "PrivateEquityMonitoringObservationJobs",
                columns: new[] { "PrivateEquityMonitoringObservationId", "JobId" },
                unique: true);

            migrationBuilder.Sql("""
                SET NOCOUNT ON;

                DECLARE @Now datetime2 = SYSUTCDATETIME();
                DECLARE @ConflictHeader nvarchar(120) = N'Conflicting values were reported for this fund and reporting month:';

                UPDATE [UserData].[PrivateEquityMonitoringObservations]
                SET [ReportingDate] = DATETIME2FROMPARTS(YEAR([ReportingDate]), MONTH([ReportingDate]), 1, 0, 0, 0, 0, 7)
                WHERE [IsDeleted] = 0
                  AND [ErrorMessage] IS NULL
                  AND [FundId] IS NOT NULL
                  AND [ReportingDate] IS NOT NULL
                  AND [ReportingDate] <> DATETIME2FROMPARTS(YEAR([ReportingDate]), MONTH([ReportingDate]), 1, 0, 0, 0, 0, 7);

                CREATE TABLE #PeRanked (
                    [Id] nvarchar(450) COLLATE DATABASE_DEFAULT NOT NULL PRIMARY KEY,
                    [OrganizationId] nvarchar(450) COLLATE DATABASE_DEFAULT NOT NULL,
                    [FundId] nvarchar(450) COLLATE DATABASE_DEFAULT NOT NULL,
                    [ReportingDate] datetime2 NOT NULL,
                    [JobId] nvarchar(450) COLLATE DATABASE_DEFAULT NULL,
                    [IsApproved] bit NOT NULL,
                    [IsBaseline] bit NOT NULL,
                    [CreatedAt] datetime2 NOT NULL,
                    [Rn] int NOT NULL,
                    [GroupCount] int NOT NULL,
                    [SurvivorId] nvarchar(450) COLLATE DATABASE_DEFAULT NOT NULL
                );

                ;WITH Ranked AS (
                    SELECT
                        o.[Id],
                        o.[OrganizationId],
                        o.[FundId],
                        o.[ReportingDate],
                        o.[JobId],
                        o.[IsApproved],
                        o.[IsBaseline],
                        o.[CreatedAt],
                        ROW_NUMBER() OVER (
                            PARTITION BY o.[OrganizationId], o.[FundId], o.[ReportingDate]
                            ORDER BY
                                o.[IsApproved] DESC,
                                o.[IsBaseline] DESC,
                                CASE WHEN o.[NetAssetValue] IS NOT NULL THEN 1 ELSE 0 END DESC,
                                (
                                    CASE WHEN o.[NetAssetValue] IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN o.[NetWorth] IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN o.[GrossIrr] IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN o.[NetIrr] IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN o.[RecallableCapital] IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN o.[UncalledCapital] IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN o.[TotalCommitment] IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN o.[Distributions] IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN o.[TotalAssets] IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN o.[TotalLiabilities] IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN o.[NumberOfInvestments] IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN NULLIF(LTRIM(RTRIM(o.[Currency])), N'') IS NOT NULL THEN 1 ELSE 0 END +
                                    CASE WHEN EXISTS (
                                        SELECT 1
                                        FROM [UserData].[PrivateEquityMonitoringAllocations] a
                                        WHERE a.[PrivateEquityMonitoringObservationId] = o.[Id]
                                          AND a.[IsDeleted] = 0
                                    ) THEN 1 ELSE 0 END
                                ) DESC,
                                o.[CreatedAt] DESC,
                                o.[Id] DESC
                        ) AS [Rn],
                        COUNT(*) OVER (PARTITION BY o.[OrganizationId], o.[FundId], o.[ReportingDate]) AS [GroupCount]
                    FROM [UserData].[PrivateEquityMonitoringObservations] o
                    WHERE o.[IsDeleted] = 0
                      AND o.[ErrorMessage] IS NULL
                      AND o.[FundId] IS NOT NULL
                      AND o.[ReportingDate] IS NOT NULL
                )
                INSERT INTO #PeRanked ([Id], [OrganizationId], [FundId], [ReportingDate], [JobId], [IsApproved], [IsBaseline], [CreatedAt], [Rn], [GroupCount], [SurvivorId])
                SELECT
                    r.[Id],
                    r.[OrganizationId],
                    r.[FundId],
                    r.[ReportingDate],
                    r.[JobId],
                    r.[IsApproved],
                    r.[IsBaseline],
                    r.[CreatedAt],
                    r.[Rn],
                    r.[GroupCount],
                    s.[Id]
                FROM Ranked r
                JOIN Ranked s
                  ON s.[OrganizationId] = r.[OrganizationId]
                 AND s.[FundId] = r.[FundId]
                 AND s.[ReportingDate] = r.[ReportingDate]
                 AND s.[Rn] = 1;

                INSERT INTO [UserData].[PrivateEquityMonitoringObservationJobs] ([Id], [PrivateEquityMonitoringObservationId], [JobId], [CreatedAt], [UpdatedAt], [IsDeleted])
                SELECT
                    CONVERT(nvarchar(450), NEWID()),
                    t.[ObservationId],
                    t.[JobId],
                    t.[MinCreatedAt],
                    t.[MinCreatedAt],
                    0
                FROM (
                    SELECT
                        COALESCE(r.[SurvivorId], o.[Id]) AS [ObservationId],
                        LTRIM(RTRIM(o.[JobId])) AS [JobId],
                        MIN(o.[CreatedAt]) AS [MinCreatedAt]
                    FROM [UserData].[PrivateEquityMonitoringObservations] o
                    LEFT JOIN #PeRanked r ON r.[Id] = o.[Id]
                    WHERE o.[IsDeleted] = 0
                      AND o.[JobId] IS NOT NULL
                      AND LTRIM(RTRIM(o.[JobId])) <> N''
                    GROUP BY COALESCE(r.[SurvivorId], o.[Id]), LTRIM(RTRIM(o.[JobId]))
                ) t
                WHERE NOT EXISTS (
                    SELECT 1
                    FROM [UserData].[PrivateEquityMonitoringObservationJobs] existing
                    WHERE existing.[PrivateEquityMonitoringObservationId] = t.[ObservationId]
                      AND existing.[JobId] = t.[JobId]
                );

                IF EXISTS (SELECT 1 FROM #PeRanked WHERE [GroupCount] > 1)
                BEGIN
                    CREATE TABLE #PeAllocSig (
                        [ObsId] nvarchar(450) COLLATE DATABASE_DEFAULT NOT NULL PRIMARY KEY,
                        [AllocSig] nvarchar(max) COLLATE DATABASE_DEFAULT NOT NULL
                    );

                    INSERT INTO #PeAllocSig ([ObsId], [AllocSig])
                    SELECT
                        a.[PrivateEquityMonitoringObservationId],
                        STRING_AGG(
                            CAST(
                                UPPER(LTRIM(RTRIM(COALESCE(a.[Name], N'')))) + N'|' +
                                UPPER(LTRIM(RTRIM(COALESCE(a.[Sector], N'')))) + N'|' +
                                UPPER(LTRIM(RTRIM(COALESCE(a.[Geography], N'')))) + N'|' +
                                COALESCE(CONVERT(nvarchar(40), a.[FairMarketValue]), N'') + N'|' +
                                COALESCE(CONVERT(nvarchar(40), a.[Cost]), N'') + N'|' +
                                COALESCE(CONVERT(nvarchar(40), a.[Weightage]), N'')
                            AS nvarchar(max)),
                            N';;'
                        ) WITHIN GROUP (ORDER BY
                            UPPER(LTRIM(RTRIM(COALESCE(a.[Name], N'')))),
                            UPPER(LTRIM(RTRIM(COALESCE(a.[Sector], N'')))),
                            UPPER(LTRIM(RTRIM(COALESCE(a.[Geography], N'')))),
                            COALESCE(CONVERT(nvarchar(40), a.[FairMarketValue]), N''),
                            COALESCE(CONVERT(nvarchar(40), a.[Cost]), N''),
                            COALESCE(CONVERT(nvarchar(40), a.[Weightage]), N'')
                        )
                    FROM [UserData].[PrivateEquityMonitoringAllocations] a
                    JOIN #PeRanked r ON r.[Id] = a.[PrivateEquityMonitoringObservationId]
                    WHERE r.[GroupCount] > 1
                      AND a.[IsDeleted] = 0
                    GROUP BY a.[PrivateEquityMonitoringObservationId];

                    CREATE TABLE #PeGroupSummary (
                        [SurvivorId] nvarchar(450) COLLATE DATABASE_DEFAULT NOT NULL PRIMARY KEY,
                        [PreIsApproved] bit NOT NULL,
                        [PreIsBaseline] bit NOT NULL,
                        [PreNav] decimal(18, 2) NULL,
                        [PreNetWorth] decimal(18, 2) NULL,
                        [PreUncalled] decimal(18, 2) NULL,
                        [HasNetWorthConflict] bit NOT NULL,
                        [LoserHasNetWorth] bit NOT NULL,
                        [WillBackfill] bit NOT NULL,
                        [RecalculatedNetWorth] bit NOT NULL,
                        [LoserCount] int NOT NULL,
                        [LoserIds] nvarchar(max) COLLATE DATABASE_DEFAULT NOT NULL,
                        [Conflicts] nvarchar(max) COLLATE DATABASE_DEFAULT NULL
                    );

                    INSERT INTO #PeGroupSummary (
                        [SurvivorId],
                        [PreIsApproved],
                        [PreIsBaseline],
                        [PreNav],
                        [PreNetWorth],
                        [PreUncalled],
                        [HasNetWorthConflict],
                        [LoserHasNetWorth],
                        [WillBackfill],
                        [RecalculatedNetWorth],
                        [LoserCount],
                        [LoserIds],
                        [Conflicts]
                    )
                    SELECT
                        s.[Id],
                        s.[IsApproved],
                        s.[IsBaseline],
                        s.[NetAssetValue],
                        s.[NetWorth],
                        s.[UncalledCapital],
                        CASE WHEN (SELECT COUNT(DISTINCT o.[NetWorth]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[NetWorth] IS NOT NULL) > 1 THEN 1 ELSE 0 END,
                        CASE WHEN EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[NetWorth] IS NOT NULL) THEN 1 ELSE 0 END,
                        CASE
                            WHEN s.[IsApproved] = 1 OR s.[IsBaseline] = 1 THEN 0
                            WHEN EXISTS (
                                SELECT 1
                                FROM #PeRanked r2
                                JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id]
                                WHERE r2.[SurvivorId] = s.[Id]
                                  AND r2.[Rn] > 1
                                  AND (
                                      (s.[NetAssetValue] IS NULL AND o.[NetAssetValue] IS NOT NULL)
                                      OR (s.[NetWorth] IS NULL AND o.[NetWorth] IS NOT NULL)
                                      OR (s.[GrossIrr] IS NULL AND o.[GrossIrr] IS NOT NULL)
                                      OR (s.[NetIrr] IS NULL AND o.[NetIrr] IS NOT NULL)
                                      OR (s.[RecallableCapital] IS NULL AND o.[RecallableCapital] IS NOT NULL)
                                      OR (s.[UncalledCapital] IS NULL AND o.[UncalledCapital] IS NOT NULL)
                                      OR (s.[TotalCommitment] IS NULL AND o.[TotalCommitment] IS NOT NULL)
                                      OR (s.[Distributions] IS NULL AND o.[Distributions] IS NOT NULL)
                                      OR (s.[TotalAssets] IS NULL AND o.[TotalAssets] IS NOT NULL)
                                      OR (s.[TotalLiabilities] IS NULL AND o.[TotalLiabilities] IS NOT NULL)
                                      OR (s.[NumberOfInvestments] IS NULL AND o.[NumberOfInvestments] IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[Currency])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[Currency])), N'') IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[FundManagerId])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[FundManagerId])), N'') IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[FundManager])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[FundManager])), N'') IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[FundName])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[FundName])), N'') IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[FundStrategy])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[FundStrategy])), N'') IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[FundAssetGeography])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[FundAssetGeography])), N'') IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[FundAssetSector])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[FundAssetSector])), N'') IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[Vintage])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[Vintage])), N'') IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[Term])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[Term])), N'') IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[DiversificationAssessment])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[DiversificationAssessment])), N'') IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[ConcentrationSummary])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[ConcentrationSummary])), N'') IS NOT NULL)
                                      OR (NULLIF(LTRIM(RTRIM(s.[ConcentrationFlags])), N'') IS NULL AND NULLIF(LTRIM(RTRIM(o.[ConcentrationFlags])), N'') IS NOT NULL)
                                      OR (NOT EXISTS (SELECT 1 FROM #PeAllocSig sa WHERE sa.[ObsId] = s.[Id]) AND EXISTS (SELECT 1 FROM #PeAllocSig la WHERE la.[ObsId] = r2.[Id]))
                                  )
                            ) THEN 1
                            ELSE 0
                        END,
                        0,
                        (SELECT COUNT(*) FROM #PeRanked r2 WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1),
                        (SELECT STRING_AGG(CAST(r2.[Id] AS nvarchar(max)), N', ') WITHIN GROUP (ORDER BY r2.[CreatedAt], r2.[Id]) FROM #PeRanked r2 WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1),
                        NULLIF(CONCAT_WS(NCHAR(10),
                            CASE WHEN (SELECT COUNT(DISTINCT o.[NetAssetValue]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[NetAssetValue] IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND s.[NetAssetValue] IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[NetAssetValue] IS NOT NULL))
                                THEN N'- NAV: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT CAST(o.[NetAssetValue] AS nvarchar(40)) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[NetAssetValue] IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT o.[NetWorth]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[NetWorth] IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND s.[NetWorth] IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[NetWorth] IS NOT NULL))
                                THEN N'- Net worth: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT CAST(o.[NetWorth] AS nvarchar(40)) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[NetWorth] IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT o.[TotalCommitment]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[TotalCommitment] IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND s.[TotalCommitment] IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[TotalCommitment] IS NOT NULL))
                                THEN N'- Total commitment: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT CAST(o.[TotalCommitment] AS nvarchar(40)) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[TotalCommitment] IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT o.[UncalledCapital]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[UncalledCapital] IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND s.[UncalledCapital] IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[UncalledCapital] IS NOT NULL))
                                THEN N'- Uncalled capital: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT CAST(o.[UncalledCapital] AS nvarchar(40)) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[UncalledCapital] IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT o.[RecallableCapital]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[RecallableCapital] IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND s.[RecallableCapital] IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[RecallableCapital] IS NOT NULL))
                                THEN N'- Recallable capital: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT CAST(o.[RecallableCapital] AS nvarchar(40)) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[RecallableCapital] IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT o.[Distributions]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[Distributions] IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND s.[Distributions] IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[Distributions] IS NOT NULL))
                                THEN N'- Distributions: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT CAST(o.[Distributions] AS nvarchar(40)) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[Distributions] IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT o.[TotalAssets]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[TotalAssets] IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND s.[TotalAssets] IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[TotalAssets] IS NOT NULL))
                                THEN N'- Total assets: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT CAST(o.[TotalAssets] AS nvarchar(40)) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[TotalAssets] IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT o.[TotalLiabilities]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[TotalLiabilities] IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND s.[TotalLiabilities] IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[TotalLiabilities] IS NOT NULL))
                                THEN N'- Total liabilities: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT CAST(o.[TotalLiabilities] AS nvarchar(40)) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[TotalLiabilities] IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT o.[GrossIrr]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[GrossIrr] IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND s.[GrossIrr] IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[GrossIrr] IS NOT NULL))
                                THEN N'- Gross IRR: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT CAST(o.[GrossIrr] AS nvarchar(40)) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[GrossIrr] IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT o.[NetIrr]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[NetIrr] IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND s.[NetIrr] IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[NetIrr] IS NOT NULL))
                                THEN N'- Net IRR: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT CAST(o.[NetIrr] AS nvarchar(40)) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[NetIrr] IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT o.[NumberOfInvestments]) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[NumberOfInvestments] IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND s.[NumberOfInvestments] IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[NumberOfInvestments] IS NOT NULL))
                                THEN N'- Number of investments: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT CAST(o.[NumberOfInvestments] AS nvarchar(20)) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND o.[NumberOfInvestments] IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT UPPER(LTRIM(RTRIM(o.[Currency])))) FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND NULLIF(LTRIM(RTRIM(o.[Currency])), N'') IS NOT NULL) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND NULLIF(LTRIM(RTRIM(s.[Currency])), N'') IS NULL AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[Currency])), N'') IS NOT NULL))
                                THEN N'- Currency: ' + (SELECT STRING_AGG(v, N', ') WITHIN GROUP (ORDER BY v) FROM (SELECT DISTINCT UPPER(LTRIM(RTRIM(o.[Currency]))) AS v FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND NULLIF(LTRIM(RTRIM(o.[Currency])), N'') IS NOT NULL) t) END,
                            CASE WHEN (SELECT COUNT(DISTINCT a.[AllocSig]) FROM #PeRanked r2 JOIN #PeAllocSig a ON a.[ObsId] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id]) > 1
                                   OR ((s.[IsApproved] = 1 OR s.[IsBaseline] = 1) AND NOT EXISTS (SELECT 1 FROM #PeAllocSig sa WHERE sa.[ObsId] = s.[Id]) AND EXISTS (SELECT 1 FROM #PeRanked r2 JOIN #PeAllocSig la ON la.[ObsId] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1))
                                THEN N'- Holdings: contributing runs reported different holdings' END
                        ), N'')
                    FROM (SELECT DISTINCT [SurvivorId] FROM #PeRanked WHERE [GroupCount] > 1) g
                    JOIN [UserData].[PrivateEquityMonitoringObservations] s ON s.[Id] = g.[SurvivorId];

                    UPDATE s
                    SET
                        s.[NetAssetValue] = COALESCE(s.[NetAssetValue], (SELECT TOP 1 o.[NetAssetValue] FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[NetAssetValue] IS NOT NULL ORDER BY r2.[Rn])),
                        s.[NetWorth] = COALESCE(s.[NetWorth], (SELECT TOP 1 o.[NetWorth] FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[NetWorth] IS NOT NULL ORDER BY r2.[Rn])),
                        s.[GrossIrr] = COALESCE(s.[GrossIrr], (SELECT TOP 1 o.[GrossIrr] FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[GrossIrr] IS NOT NULL ORDER BY r2.[Rn])),
                        s.[NetIrr] = COALESCE(s.[NetIrr], (SELECT TOP 1 o.[NetIrr] FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[NetIrr] IS NOT NULL ORDER BY r2.[Rn])),
                        s.[RecallableCapital] = COALESCE(s.[RecallableCapital], (SELECT TOP 1 o.[RecallableCapital] FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[RecallableCapital] IS NOT NULL ORDER BY r2.[Rn])),
                        s.[UncalledCapital] = COALESCE(s.[UncalledCapital], (SELECT TOP 1 o.[UncalledCapital] FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[UncalledCapital] IS NOT NULL ORDER BY r2.[Rn])),
                        s.[TotalCommitment] = COALESCE(s.[TotalCommitment], (SELECT TOP 1 o.[TotalCommitment] FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[TotalCommitment] IS NOT NULL ORDER BY r2.[Rn])),
                        s.[Distributions] = COALESCE(s.[Distributions], (SELECT TOP 1 o.[Distributions] FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[Distributions] IS NOT NULL ORDER BY r2.[Rn])),
                        s.[TotalAssets] = COALESCE(s.[TotalAssets], (SELECT TOP 1 o.[TotalAssets] FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[TotalAssets] IS NOT NULL ORDER BY r2.[Rn])),
                        s.[TotalLiabilities] = COALESCE(s.[TotalLiabilities], (SELECT TOP 1 o.[TotalLiabilities] FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[TotalLiabilities] IS NOT NULL ORDER BY r2.[Rn])),
                        s.[NumberOfInvestments] = COALESCE(s.[NumberOfInvestments], (SELECT TOP 1 o.[NumberOfInvestments] FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND o.[NumberOfInvestments] IS NOT NULL ORDER BY r2.[Rn])),
                        s.[Currency] = COALESCE(NULLIF(LTRIM(RTRIM(s.[Currency])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[Currency])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[Currency])), N'') IS NOT NULL ORDER BY r2.[Rn])),
                        s.[FundManagerId] = COALESCE(NULLIF(LTRIM(RTRIM(s.[FundManagerId])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[FundManagerId])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[FundManagerId])), N'') IS NOT NULL ORDER BY r2.[Rn])),
                        s.[FundManager] = COALESCE(NULLIF(LTRIM(RTRIM(s.[FundManager])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[FundManager])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[FundManager])), N'') IS NOT NULL ORDER BY r2.[Rn])),
                        s.[FundName] = COALESCE(NULLIF(LTRIM(RTRIM(s.[FundName])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[FundName])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[FundName])), N'') IS NOT NULL ORDER BY r2.[Rn])),
                        s.[FundStrategy] = COALESCE(NULLIF(LTRIM(RTRIM(s.[FundStrategy])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[FundStrategy])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[FundStrategy])), N'') IS NOT NULL ORDER BY r2.[Rn])),
                        s.[FundAssetGeography] = COALESCE(NULLIF(LTRIM(RTRIM(s.[FundAssetGeography])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[FundAssetGeography])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[FundAssetGeography])), N'') IS NOT NULL ORDER BY r2.[Rn])),
                        s.[FundAssetSector] = COALESCE(NULLIF(LTRIM(RTRIM(s.[FundAssetSector])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[FundAssetSector])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[FundAssetSector])), N'') IS NOT NULL ORDER BY r2.[Rn])),
                        s.[Vintage] = COALESCE(NULLIF(LTRIM(RTRIM(s.[Vintage])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[Vintage])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[Vintage])), N'') IS NOT NULL ORDER BY r2.[Rn])),
                        s.[Term] = COALESCE(NULLIF(LTRIM(RTRIM(s.[Term])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[Term])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[Term])), N'') IS NOT NULL ORDER BY r2.[Rn])),
                        s.[DiversificationAssessment] = COALESCE(NULLIF(LTRIM(RTRIM(s.[DiversificationAssessment])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[DiversificationAssessment])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[DiversificationAssessment])), N'') IS NOT NULL ORDER BY r2.[Rn])),
                        s.[ConcentrationSummary] = COALESCE(NULLIF(LTRIM(RTRIM(s.[ConcentrationSummary])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[ConcentrationSummary])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[ConcentrationSummary])), N'') IS NOT NULL ORDER BY r2.[Rn])),
                        s.[ConcentrationFlags] = COALESCE(NULLIF(LTRIM(RTRIM(s.[ConcentrationFlags])), N''), (SELECT TOP 1 NULLIF(LTRIM(RTRIM(o.[ConcentrationFlags])), N'') FROM #PeRanked r2 JOIN [UserData].[PrivateEquityMonitoringObservations] o ON o.[Id] = r2.[Id] WHERE r2.[SurvivorId] = s.[Id] AND r2.[Rn] > 1 AND NULLIF(LTRIM(RTRIM(o.[ConcentrationFlags])), N'') IS NOT NULL ORDER BY r2.[Rn]))
                    FROM [UserData].[PrivateEquityMonitoringObservations] s
                    JOIN #PeGroupSummary gs ON gs.[SurvivorId] = s.[Id]
                    WHERE gs.[PreIsApproved] = 0
                      AND gs.[PreIsBaseline] = 0;

                    ;WITH AllocDonor AS (
                        SELECT
                            r.[SurvivorId],
                            r.[Id] AS [DonorId],
                            ROW_NUMBER() OVER (PARTITION BY r.[SurvivorId] ORDER BY r.[Rn]) AS [DonorRn]
                        FROM #PeRanked r
                        JOIN #PeGroupSummary gs ON gs.[SurvivorId] = r.[SurvivorId]
                        WHERE r.[Rn] > 1
                          AND gs.[PreIsApproved] = 0
                          AND gs.[PreIsBaseline] = 0
                          AND NOT EXISTS (SELECT 1 FROM #PeAllocSig sa WHERE sa.[ObsId] = gs.[SurvivorId])
                          AND EXISTS (SELECT 1 FROM #PeAllocSig la WHERE la.[ObsId] = r.[Id])
                    )
                    UPDATE a
                    SET a.[PrivateEquityMonitoringObservationId] = d.[SurvivorId],
                        a.[UpdatedAt] = @Now
                    FROM [UserData].[PrivateEquityMonitoringAllocations] a
                    JOIN AllocDonor d ON d.[DonorId] = a.[PrivateEquityMonitoringObservationId]
                    WHERE d.[DonorRn] = 1
                      AND a.[IsDeleted] = 0;

                    UPDATE gs
                    SET gs.[RecalculatedNetWorth] = 1
                    FROM #PeGroupSummary gs
                    JOIN [UserData].[PrivateEquityMonitoringObservations] s ON s.[Id] = gs.[SurvivorId]
                    WHERE gs.[PreIsApproved] = 0
                      AND gs.[PreIsBaseline] = 0
                      AND gs.[HasNetWorthConflict] = 0
                      AND s.[NetAssetValue] IS NOT NULL
                      AND s.[UncalledCapital] IS NOT NULL
                      AND (
                          gs.[PreNetWorth] IS NULL
                          OR (
                              gs.[PreUncalled] IS NULL
                              AND gs.[PreNetWorth] = gs.[PreNav]
                              AND gs.[LoserHasNetWorth] = 0
                          )
                      )
                      AND (s.[NetWorth] IS NULL OR s.[NetWorth] <> s.[NetAssetValue] + s.[UncalledCapital]);

                    UPDATE s
                    SET s.[NetWorth] = s.[NetAssetValue] + s.[UncalledCapital]
                    FROM [UserData].[PrivateEquityMonitoringObservations] s
                    JOIN #PeGroupSummary gs ON gs.[SurvivorId] = s.[Id]
                    WHERE gs.[RecalculatedNetWorth] = 1;

                    UPDATE s
                    SET
                        s.[UpdatedAt] = CASE
                            WHEN gs.[Conflicts] IS NOT NULL OR gs.[WillBackfill] = 1 OR gs.[RecalculatedNetWorth] = 1 THEN @Now
                            ELSE s.[UpdatedAt]
                        END,
                        s.[WarningMessage] = CASE
                            WHEN gs.[Conflicts] IS NULL THEN s.[WarningMessage]
                            WHEN NULLIF(LTRIM(RTRIM(s.[WarningMessage])), N'') IS NULL
                                THEN @ConflictHeader + NCHAR(10) + gs.[Conflicts]
                            WHEN s.[WarningMessage] LIKE N'%' + @ConflictHeader + N'%'
                                THEN s.[WarningMessage] + NCHAR(10) + gs.[Conflicts]
                            ELSE s.[WarningMessage] + NCHAR(10) + NCHAR(10) + @ConflictHeader + NCHAR(10) + gs.[Conflicts]
                        END
                    FROM [UserData].[PrivateEquityMonitoringObservations] s
                    JOIN #PeGroupSummary gs ON gs.[SurvivorId] = s.[Id];

                    INSERT INTO [UserData].[PrivateEquityMonitoringObservationAudits] ([Id], [PrivateEquityMonitoringObservationId], [Description], [Timestamp], [CreatedAt], [UpdatedAt], [IsDeleted])
                    SELECT
                        CONVERT(nvarchar(450), NEWID()),
                        gs.[SurvivorId],
                        N'Deduplicated ' + CAST(gs.[LoserCount] AS nvarchar(20)) + N' duplicate observation(s) (' + gs.[LoserIds] + N') during migration.'
                            + CASE WHEN gs.[WillBackfill] = 1 THEN N' Backfilled blank fields.' ELSE N'' END
                            + CASE WHEN gs.[RecalculatedNetWorth] = 1 THEN N' Recalculated NetWorth after gap-fill.' ELSE N'' END
                            + CASE WHEN gs.[Conflicts] IS NULL THEN N'' ELSE N' Conflicting values: ' + REPLACE(gs.[Conflicts], NCHAR(10), N' ') END,
                        @Now,
                        @Now,
                        @Now,
                        0
                    FROM #PeGroupSummary gs;

                    UPDATE o
                    SET o.[IsDeleted] = 1,
                        o.[DeletedAt] = @Now,
                        o.[UpdatedAt] = @Now
                    FROM [UserData].[PrivateEquityMonitoringObservations] o
                    JOIN #PeRanked r ON r.[Id] = o.[Id]
                    WHERE r.[GroupCount] > 1
                      AND r.[Rn] > 1;

                    DROP TABLE #PeGroupSummary;
                    DROP TABLE #PeAllocSig;
                END;

                DROP TABLE #PeRanked;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_PrivateEquityMonitoringObservations_OrganizationId_FundId_ReportingDate",
                schema: "UserData",
                table: "PrivateEquityMonitoringObservations",
                columns: new[] { "OrganizationId", "FundId", "ReportingDate" },
                unique: true,
                filter: "[FundId] IS NOT NULL AND [ReportingDate] IS NOT NULL AND [ErrorMessage] IS NULL AND [IsDeleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PrivateEquityMonitoringObservationJobs",
                schema: "UserData");

            migrationBuilder.DropIndex(
                name: "IX_PrivateEquityMonitoringObservations_OrganizationId_FundId_ReportingDate",
                schema: "UserData",
                table: "PrivateEquityMonitoringObservations");
        }
    }
}
