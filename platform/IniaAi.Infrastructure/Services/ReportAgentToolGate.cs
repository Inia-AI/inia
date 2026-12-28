using System.Collections.Concurrent;
using IniaAi.Application.ReportAgent;
using IniaAi.Infrastructure.Persistence.UserData.Contexts;

namespace IniaAi.Infrastructure.Services;

/// <summary>
/// The organization's tool-call lock, held by a transaction on the request's own database context,
/// so the counts the work reads and the row it writes commit under it, across hosts
/// (<see cref="UserDataTransactionLock"/>).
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
        if (UserDataTransactionLock.IsSupported(_db))
        {
            return await UserDataTransactionLock.RunAsync(_db, resource, work, cancellationToken);
        }

        SemaphoreSlim gate = _inProcess.For(resource);
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await UserDataTransactionLock.RunAsync(_db, resource: null, work, cancellationToken);
        }
        finally
        {
            _ = gate.Release();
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
