using System.Globalization;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// Runs work in a transaction on a UserData context while it holds a named lock of the database, so
/// what the work reads and writes commits under the lock on every host: an advisory lock on
/// PostgreSQL (<c>pg_advisory_xact_lock</c>) and an application lock on SQL Server
/// (<c>sp_getapplock</c>), each released when the transaction ends. The execution strategy may run
/// the work again after a transient fault.
/// </summary>
internal static class UserDataTransactionLock
{
    private const int SQL_SERVER_NO_TIMEOUT = -1;
    private const int SQL_SERVER_TIMED_OUT = -1;

    /// <summary>Whether the context's database has a lock of its own; the tests' SQLite has none.</summary>
    public static bool IsSupported(UserDataDbContext db)
    {
        return db.Database.IsNpgsql() || db.Database.IsSqlServer();
    }

    /// <param name="resource">The lock to take inside the transaction; null when the process already holds a lock of its own.</param>
    /// <param name="timeout">How long to wait for the lock; null waits as long as the command may run.</param>
    /// <param name="onTimeout">The result when the lock was not free in time; the work has not run then.</param>
    public static Task<T> RunAsync<T>(
        UserDataDbContext db,
        string? resource,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null,
        Func<T>? onTimeout = null)
    {
        return db.Database.CreateExecutionStrategy().ExecuteAsync(
            async ct =>
            {
                await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
                if (resource is not null && !await LockAsync(db, resource, timeout, ct))
                {
                    return onTimeout is null
                        ? throw new InvalidOperationException("The database lock was not free in time.")
                        : onTimeout();
                }

                T result = await work(ct);
                await transaction.CommitAsync(ct);
                return result;
            },
            cancellationToken);
    }

    /// <summary>False when the lock was not free within <paramref name="timeout"/>.</summary>
    private static async Task<bool> LockAsync(UserDataDbContext db, string resource, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        if (db.Database.IsNpgsql())
        {
            return await LockPostgresAsync(db, resource, timeout, cancellationToken);
        }

        int waitMs = timeout is TimeSpan wait ? (int)wait.TotalMilliseconds : SQL_SERVER_NO_TIMEOUT;

        // The batch declares a variable, so it cannot be composed: it is read whole, not with SingleAsync.
        List<int> granted = await db.Database
            .SqlQuery<int>($"DECLARE @result int; EXEC @result = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = {waitMs}; SELECT @result AS [Value];")
            .ToListAsync(cancellationToken);
        if (timeout is not null && granted.Single() == SQL_SERVER_TIMED_OUT)
        {
            return false;
        }

        if (granted.Single() < 0)
        {
            throw new InvalidOperationException($"SQL Server refused the lock (sp_getapplock returned {granted.Single()}).");
        }

        return true;
    }

    private static async Task<bool> LockPostgresAsync(UserDataDbContext db, string resource, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        if (timeout is TimeSpan wait)
        {
            string milliseconds = ((int)wait.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
            _ = await db.Database.ExecuteSqlAsync($"SELECT set_config('lock_timeout', {milliseconds}, true)", cancellationToken);
        }

        try
        {
            _ = await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({resource}))", cancellationToken);
        }
        catch (PostgresException exception) when (timeout is not null && exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return false;
        }

        // The timeout is for this lock only, not for the rows the work writes.
        if (timeout is not null)
        {
            _ = await db.Database.ExecuteSqlAsync($"SET LOCAL lock_timeout TO DEFAULT", cancellationToken);
        }

        return true;
    }
}
