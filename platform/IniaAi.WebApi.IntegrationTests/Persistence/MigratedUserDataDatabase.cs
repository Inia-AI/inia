using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace IniaAi.WebApi.IntegrationTests.Persistence;

/// <summary>
/// One throwaway UserData database on one provider, migrated from empty by the first test that asks
/// for it and dropped at the end. The migration is most of what these tests cost, so the classes that
/// race the report's writes share one through a collection. Each test writes its own organization's rows.
/// The test skips when the provider's server is not set or not reachable.
/// </summary>
public abstract class MigratedUserDataDatabase : IAsyncDisposable
{
    private const string TEST_DB_PREFIX = "iniaai_report_races_";

    private const string PG_LOCK_WAITERS = "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'";
    private const string MSSQL_LOCK_WAITERS = "SELECT count(*) AS [Value] FROM sys.dm_exec_requests WHERE database_id = DB_ID() AND blocking_session_id <> 0";

    private readonly string _provider;
    private DbContextOptions<UserDataDbContext>? _options;

    protected MigratedUserDataDatabase(string provider)
    {
        _provider = provider;
    }

    /// <summary>Migrates the database once, or skips the test. The tests of one collection run one after another.</summary>
    public async Task ReadyOrSkipAsync(string guardName, CancellationToken cancellationToken)
    {
        if (_options is not null)
        {
            return;
        }

        DbContextOptions<UserDataDbContext> options = await BothProvidersUserDataDatabase.OptionsOrSkipAsync(_provider, TEST_DB_PREFIX, guardName, cancellationToken, retryOnFailure: true);
        _options = options;
        await using UserDataDbContext setup = new(options);
        await setup.Database.MigrateAsync(cancellationToken);
    }

    public UserDataDbContext CreateContext(params IInterceptor[] interceptors)
    {
        return new UserDataDbContext(new DbContextOptionsBuilder<UserDataDbContext>(_options!).AddInterceptors(interceptors).Options);
    }

    /// <summary>How many connections of this database wait for a lock another one holds.</summary>
    public int LockWaiters()
    {
        using UserDataDbContext context = CreateContext();
        return context.Database
            .SqlQueryRaw<int>(_provider == BothProvidersUserDataDatabase.MSSQL ? MSSQL_LOCK_WAITERS : PG_LOCK_WAITERS)
            .AsEnumerable()
            .First();
    }

    public async ValueTask DisposeAsync()
    {
        if (_options is not null)
        {
            await using UserDataDbContext cleanup = new(_options);
            _ = await cleanup.Database.EnsureDeletedAsync(CancellationToken.None);
        }

        GC.SuppressFinalize(this);
    }
}

public sealed class PostgresMigratedUserDataDatabase() : MigratedUserDataDatabase(BothProvidersUserDataDatabase.POSTGRESQL);

public sealed class SqlServerMigratedUserDataDatabase() : MigratedUserDataDatabase(BothProvidersUserDataDatabase.MSSQL);

/// <summary>The tests that race the report's writes on PostgreSQL, on one database.</summary>
[CollectionDefinition(NAME)]
public sealed class PostgresReportRaces : ICollectionFixture<PostgresMigratedUserDataDatabase>
{
    public const string NAME = "Report races on PostgreSQL";
}

/// <summary>The tests that race the report's writes on SQL Server, on one database.</summary>
[CollectionDefinition(NAME)]
public sealed class SqlServerReportRaces : ICollectionFixture<SqlServerMigratedUserDataDatabase>
{
    public const string NAME = "Report races on SQL Server";
}
