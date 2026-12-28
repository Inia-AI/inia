using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace IniaAi.WebApi.IntegrationTests.Persistence;

/// <summary>A place where a call stops, once, until the test lets it go on.</summary>
internal sealed class Hold
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Reached => _reached.Task;

    public void Release()
    {
        _ = _released.TrySetResult();
    }

    public Task WaitAsync(CancellationToken cancellationToken)
    {
        _ = _reached.TrySetResult();
        return _released.Task.WaitAsync(cancellationToken);
    }
}

/// <summary>Holds a call right before its first statement that names every one of <paramref name="fragments"/>.</summary>
internal sealed class HeldAtStatement(params string[] fragments) : DbCommandInterceptor
{
    private readonly Hold _hold = new();

    public Task Reached => _hold.Reached;

    public void Release()
    {
        _hold.Release();
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await HoldAsync(command, cancellationToken);
        return result;
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await HoldAsync(command, cancellationToken);
        return result;
    }

    private Task HoldAsync(DbCommand command, CancellationToken cancellationToken)
    {
        return Array.TrueForAll(fragments, fragment => command.CommandText.Contains(fragment, StringComparison.Ordinal))
            ? _hold.WaitAsync(cancellationToken)
            : Task.CompletedTask;
    }
}

/// <summary>Holds a call when every statement ran and its transaction is about to commit.</summary>
internal sealed class HeldAtCommit : DbTransactionInterceptor
{
    private readonly Hold _hold = new();

    public Task Reached => _hold.Reached;

    public void Release()
    {
        _hold.Release();
    }

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        await _hold.WaitAsync(cancellationToken);
        return result;
    }
}
