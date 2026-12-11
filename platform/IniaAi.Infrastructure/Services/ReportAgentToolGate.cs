using System.Collections.Concurrent;
using IniaAi.Application.ReportAgent;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// The organization's tool-call lock, held by a transaction on the request's own database context,
/// so the counts the work reads and the row it writes commit under it: an advisory lock on
/// PostgreSQL (<c>pg_advisory_xact_lock</c>) and an application lock on SQL Server
/// (<c>sp_getapplock</c>), each waited for and released at commit, so it holds across hosts.
/// Another provider, such as the tests' SQLite, gets a lock in the host around the same
/// transaction (<see cref="InProcessReportAgentToolLocks"/>).
/// </summary>
public sealed class ReportAgentToolGate : IReportAgentToolGate
{
    private const string LOCK_PREFIX = "report-agent-tools:";

    private readonly UserDataDbContext _db;
    private readonly InProcessReportAgentToolLocks _inProcess;

    public ReportAgentToolGate(UserDataDbContext db, InProcessReportAgentToolLocks inProcess)
    {
        _db = db;
        _inProcess = inProcess;
    }

    public async Task<T> HoldAsync<T>(string organizationId, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        string resource = LOCK_PREFIX + organizationId;
        if (_db.Database.IsNpgsql() || _db.Database.IsSqlServer())
        {
            return await RunInTransactionAsync(resource, work, cancellationToken);
        }

        SemaphoreSlim gate = _inProcess.For(resource);
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await RunInTransactionAsync(resource: null, work, cancellationToken);
        }
        finally
        {
            _ = gate.Release();
        }
    }

    /// <param name="resource">The database lock to take inside the transaction; null when the process already holds the lock.</param>
    private Task<T> RunInTransactionAsync<T>(string? resource, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        return _db.Database.CreateExecutionStrategy().ExecuteAsync(
            async ct =>
            {
                await using IDbContextTransaction transaction = await _db.Database.BeginTransactionAsync(ct);
                if (resource is not null)
                {
                    await LockAsync(resource, ct);
                }

                T result = await work(ct);
                await transaction.CommitAsync(ct);
                return result;
            },
            cancellationToken);
    }

    private async Task LockAsync(string resource, CancellationToken cancellationToken)
    {
        if (_db.Database.IsNpgsql())
        {
            _ = await _db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({resource}))", cancellationToken);
            return;
        }

        // The batch declares a variable, so it cannot be composed: it is read whole, not with SingleAsync.
        List<int> granted = await _db.Database
            .SqlQuery<int>($"DECLARE @result int; EXEC @result = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = -1; SELECT @result AS [Value];")
            .ToListAsync(cancellationToken);
        if (granted.Single() < 0)
        {
            throw new InvalidOperationException($"SQL Server refused the tool-call lock (sp_getapplock returned {granted.Single()}).");
        }
    }
}

/// <summary>The tool-call locks of a database with no lock of its own, one per organization, for the host's lifetime.</summary>
public sealed class InProcessReportAgentToolLocks
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    public SemaphoreSlim For(string resource)
    {
        return _gates.GetOrAdd(resource, _ => new SemaphoreSlim(1, 1));
    }
}
