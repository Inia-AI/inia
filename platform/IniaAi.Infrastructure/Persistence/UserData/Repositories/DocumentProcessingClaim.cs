using Microsoft.EntityFrameworkCore;

namespace IniaAi.Infrastructure.Persistence.UserData.Repositories;

/// <summary>
/// One processing pass's hold on a document. Runs sent the same file share one stored document,
/// and a pass beside another would store its pages twice, or delete vectors the other pass has
/// already replaced. A pass holds the database session lock named for the document, which on
/// PostgreSQL and SQL Server makes every other pass wait, in this process or another. Before it
/// asks the database, a pass takes this process's gate for the document: a pass waiting at the
/// database would hold an open, unpooled connection for as long as it waits, so the gate keeps the
/// passes of one process off the database until it is their turn. Where the session lock holds
/// nothing, on SQLite and the in-memory store, the gate is the whole claim.
/// </summary>
internal sealed class DocumentProcessingClaim : IAsyncDisposable
{
    private static readonly Dictionary<string, Gate> _gates = [];
    private static readonly Lock _gatesLock = new();

    private readonly string _documentId;
    private readonly Gate _gate;
    private readonly DatabaseSessionLock _sessionLock;
    private bool _released;

    private DocumentProcessingClaim(string documentId, Gate gate, DatabaseSessionLock sessionLock)
    {
        _documentId = documentId;
        _gate = gate;
        _sessionLock = sessionLock;
    }

    public static async Task<DocumentProcessingClaim> AcquireAsync(DbContext context, string documentId, CancellationToken cancellationToken)
    {
        Gate gate = Enter(documentId);
        try
        {
            await gate.Turn.WaitAsync(cancellationToken);
        }
        catch
        {
            Leave(documentId, gate);
            throw;
        }

        try
        {
            DatabaseSessionLock sessionLock = await DatabaseSessionLock.AcquireAsync(
                context,
                DatabaseLockName.ForDocumentProcessing(documentId),
                cancellationToken);

            return new DocumentProcessingClaim(documentId, gate, sessionLock);
        }
        catch
        {
            _ = gate.Turn.Release();
            Leave(documentId, gate);
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        if (!_released)
        {
            _released = true;
            _sessionLock.Dispose();
            _ = _gate.Turn.Release();
            Leave(_documentId, _gate);
        }

        return ValueTask.CompletedTask;
    }

    private static Gate Enter(string documentId)
    {
        lock (_gatesLock)
        {
            if (!_gates.TryGetValue(documentId, out Gate? gate))
            {
                gate = new Gate();
                _gates[documentId] = gate;
            }

            gate.Passes++;

            return gate;
        }
    }

    private static void Leave(string documentId, Gate gate)
    {
        lock (_gatesLock)
        {
            gate.Passes--;
            if (gate.Passes == 0)
            {
                _ = _gates.Remove(documentId);
            }
        }
    }

    /// <summary>The passes on one document in this process: the one that holds it and those that wait.</summary>
    private sealed class Gate
    {
        public SemaphoreSlim Turn { get; } = new(1, 1);

        public int Passes { get; set; }
    }
}
