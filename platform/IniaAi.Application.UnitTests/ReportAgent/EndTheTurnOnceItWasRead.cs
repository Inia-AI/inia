using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace IniaAi.Application.UnitTests.ReportAgent;

/// <summary>
/// Ends or stops a turn between a proposal's own check of it and the proposal's save: with
/// <see cref="Armed"/> set, the next query that has read the turns is followed by that change of the
/// turn, outside any transaction the proposal opens later.
/// </summary>
internal sealed class EndTheTurnOnceItWasRead : DbCommandInterceptor
{
    private const string READS_TURNS = "FROM \"AgentConversationTurns\"";
    private const string SETTLE = "UPDATE \"AgentConversationTurns\" SET \"Status\" = 2 WHERE \"Id\" = $id";
    private const string STOP = "UPDATE \"AgentConversationTurns\" SET \"StopRequestedAt\" = '2026-12-24 10:00:00' WHERE \"Id\" = $id";

    /// <summary>The turn, and whether it is stopped rather than completed.</summary>
    public (string TurnId, bool Stopped)? Armed { get; set; }

    public override InterceptionResult DataReaderDisposing(DbCommand command, DataReaderDisposingEventData eventData, InterceptionResult result)
    {
        if (Armed is { } armed && command.CommandText.Contains(READS_TURNS, StringComparison.Ordinal))
        {
            Armed = null;
            using DbCommand change = command.Connection!.CreateCommand();
            change.CommandText = armed.Stopped ? STOP : SETTLE;
            DbParameter id = change.CreateParameter();
            id.ParameterName = "$id";
            id.Value = armed.TurnId;
            _ = change.Parameters.Add(id);
            Assert.Equal(1, change.ExecuteNonQuery());
        }

        return base.DataReaderDisposing(command, eventData, result);
    }
}
