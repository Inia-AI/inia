using IniaAi.Common.Enums;
using IniaAi.Domain.Entities.Documents;
using IniaAi.Domain.Entities.UserManagement;
using IniaAi.Infrastructure.Persistence;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using IniaAi.Infrastructure.Persistence.UserData.Repositories;
using IniaAi.Testing;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.WebApi.IntegrationTests.Persistence;

/// <summary>
/// Runs on two hosts can be sent the same file, and they share its stored document. While a pass
/// on one host holds the document, another host cannot take its lock, and its wait for the lock
/// ends when the pass lets go. A pass on another document takes its own lock at once. On SQL Server
/// and on PostgreSQL alike, against a throwaway database.
/// </summary>
public sealed class DocumentProcessingClaimOnBothProvidersTests
{
    private const string TEST_DB_PREFIX = "iniaai_docclaim_";
    private const string GUARD_NAME = "the document processing claim";

    private static readonly TimeSpan _signalLimit = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(BothProvidersUserDataDatabase.MSSQL)]
    [InlineData(BothProvidersUserDataDatabase.POSTGRESQL)]
    public async Task APassOnADocument_HoldsItAgainstAnotherHost_UntilThePassLetsGo(string provider)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DbContextOptions<UserDataDbContext> options = await BothProvidersUserDataDatabase.OptionsOrSkipAsync(
            provider,
            TEST_DB_PREFIX,
            GUARD_NAME,
            cancellationToken);

        try
        {
            (string documentId, string otherDocumentId) = await SeedTwoDocumentsAsync(options, cancellationToken);
            await using UserDataDbContext host = new(options);
            await using UserDataDbContext otherHost = new(options);
            await using UserDataDbContext thirdHost = new(options);
            Document document = await host.Documents.SingleAsync(row => row.Id == documentId, cancellationToken);

            IAsyncDisposable pass = await new DocumentRepository(host).ClaimForProcessingAsync(document, cancellationToken);
            using DatabaseSessionLock? takenWhileHeld = DatabaseSessionLock.TryAcquire(otherHost, DatabaseLockName.ForDocumentProcessing(documentId), wait: false);
            using DatabaseSessionLock? otherDocument = DatabaseSessionLock.TryAcquire(otherHost, DatabaseLockName.ForDocumentProcessing(otherDocumentId), wait: false);
            Task<DatabaseSessionLock> thirdHostWaits = DatabaseSessionLock.AcquireAsync(thirdHost, DatabaseLockName.ForDocumentProcessing(documentId), cancellationToken);
            await Eventually.UntilAsync(
                () => WaitingSessionLocks(provider, options) > 0,
                "the third host's request for the lock to wait in the database",
                _signalLimit,
                cancellationToken);
            bool thirdHostWaitedWhileHeld = !thirdHostWaits.IsCompleted;
            await pass.DisposeAsync();
            using DatabaseSessionLock takenAfter = await thirdHostWaits.WaitAsync(_signalLimit, cancellationToken);

            Assert.Null(takenWhileHeld);
            Assert.NotNull(otherDocument);
            Assert.True(thirdHostWaitedWhileHeld);
        }
        finally
        {
            await using UserDataDbContext cleanup = new(options);
            _ = await cleanup.Database.EnsureDeletedAsync(cancellationToken);
        }
    }

    /// <summary>The session lock requests that wait in this test's database: advisory locks on PostgreSQL, application locks on SQL Server.</summary>
    private static int WaitingSessionLocks(string provider, DbContextOptions<UserDataDbContext> options)
    {
        using UserDataDbContext db = new(options);
        return provider == BothProvidersUserDataDatabase.POSTGRESQL
            ? db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_locks
                WHERE locktype = 'advisory' AND NOT granted
                  AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                """).Single()
            : db.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM sys.dm_tran_locks
                WHERE resource_type = 'APPLICATION' AND request_status = 'WAIT' AND resource_database_id = DB_ID()
                """).Single();
    }

    private static async Task<(string DocumentId, string OtherDocumentId)> SeedTwoDocumentsAsync(
        DbContextOptions<UserDataDbContext> options,
        CancellationToken cancellationToken)
    {
        await using UserDataDbContext db = new(options);
        await db.Database.MigrateAsync(cancellationToken);
        Organization organization = new("Document claim owner");
        _ = db.Organizations.Add(organization);
        Document document = new(new FileMetadata(organization.Id, "annual-report.pdf", [0x25, 0x50, 0x44, 0x46]), MediaType.ApplicationPdf);
        Document other = new(new FileMetadata(organization.Id, "spread.pdf", [0x25, 0x50, 0x44, 0x46]), MediaType.ApplicationPdf);
        db.Documents.AddRange(document, other);
        _ = await db.SaveChangesAsync(cancellationToken);

        return (document.Id, other.Id);
    }
}
