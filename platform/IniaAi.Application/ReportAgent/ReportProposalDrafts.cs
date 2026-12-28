using ErrorOr;
using IniaAi.Domain.Entities.AgentRuntime;
using IniaAi.Domain.Entities.ReportAgent;
using IniaAi.Domain.Enums;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

/// <summary>What every proposal tool reads first: the turn that calls it, and the open set its proposals join.</summary>
internal static class ReportProposalDrafts
{
    /// <summary>The turn, when it is one of this report's conversation in this organization.</summary>
    public static Task<AgentConversationTurn?> TurnAsync(
        IUserDataUnitOfWork userData,
        string organizationId,
        string executionId,
        string turnId,
        CancellationToken cancellationToken)
    {
        return userData.Repository<AgentConversationTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(turn => turn.Id == turnId
                && turn.Conversation != null
                && turn.Conversation.OrganizationId == organizationId
                && turn.Conversation.Purpose == ReportAgentConversation.PURPOSE
                && turn.Conversation.SubjectId == executionId)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>True when the turn may still propose: running and not stopped.</summary>
    public static bool MayPropose(AgentConversationTurn? turn)
    {
        return turn is not null && turn.Status.IsInFlight() && turn.StopRequestedAt is null;
    }

    /// <summary>
    /// Runs <paramref name="write"/>, which reads and saves the draft, in one transaction that commits
    /// only while the turn may still propose. The turn can settle, and the next message start, between
    /// <see cref="MayPropose"/> and the save. The last statement therefore writes the turn's row
    /// unchanged under that same condition: it waits for a settle or a stop being written, and one
    /// that comes later waits for this commit. The draft's rows are written first and the turn's last,
    /// as Accept locks the set before it reads the turns.
    /// </summary>
    public static Task<ErrorOr<T>> SaveWhileOpenAsync<T>(
        IUserDataUnitOfWork userData,
        string turnId,
        Func<CancellationToken, Task<ErrorOr<T>>> write,
        CancellationToken cancellationToken)
    {
        return userData.InTransactionAsync(
            async token =>
            {
                ErrorOr<T> written = await write(token);
                if (written.IsError)
                {
                    return written;
                }

                int open = await userData.Repository<AgentConversationTurn>()
                    .GetAll()
                    .Where(turn => turn.Id == turnId
                        && (turn.Status == AgentConversationTurnStatus.Queued || turn.Status == AgentConversationTurnStatus.Running)
                        && turn.StopRequestedAt == null)
                    .ExecuteUpdateAsync(static turn => turn.SetProperty(static row => row.Status, static row => row.Status), token);
                return open == 0 ? ReportProposalErrors.TurnClosed : written;
            },
            static outcome => !outcome.IsError,
            cancellationToken);
    }

    /// <summary>
    /// The open set the turn's proposals join, tracked with its items: the draft the message joined
    /// while it stays open, otherwise the turn's own, opened on its first proposal. A draft the
    /// analyst accepted, discarded or that went stale while the message ran is left as it is, and the
    /// message starts a new one.
    /// </summary>
    public static async Task<ErrorOr<ReportProposalSet>> OpenSetAsync(
        IUserDataUnitOfWork userData,
        string organizationId,
        string executionId,
        AgentConversationTurn turn,
        CancellationToken cancellationToken)
    {
        ReportProposalSet? set = await FindSetAsync(userData, organizationId, executionId, turn, cancellationToken);
        if (set is null)
        {
            set = new ReportProposalSet
            {
                OrganizationId = organizationId,
                WorkflowExecutionId = executionId,
                ConversationId = turn.ConversationId,
                TurnId = turn.Id,
            };
            userData.Repository<ReportProposalSet>().Add(set);
        }

        return set is { State: ReportProposalSetState.Open } ? set : ReportProposalErrors.SetClosed;
    }

    /// <summary>The set <see cref="OpenSetAsync"/> finds, tracked with its items, open or not; null when the turn has none yet.</summary>
    public static async Task<ReportProposalSet?> FindSetAsync(
        IUserDataUnitOfWork userData,
        string organizationId,
        string executionId,
        AgentConversationTurn turn,
        CancellationToken cancellationToken)
    {
        string? joined = await userData.Repository<ReportAgentTurn>()
            .GetAll()
            .AsNoTracking()
            .Where(row => row.TurnId == turn.Id)
            .Select(static row => row.ProposalSetId)
            .SingleOrDefaultAsync(cancellationToken);
        IQueryable<ReportProposalSet> sets = userData.Repository<ReportProposalSet>()
            .GetAll()
            .Include(static row => row.Items)
            .Where(row => row.OrganizationId == organizationId && row.WorkflowExecutionId == executionId);
        List<ReportProposalSet> found = await sets.Where(row => row.Id == joined || row.TurnId == turn.Id).ToListAsync(cancellationToken);
        return found.Find(row => row.Id == joined && row.State == ReportProposalSetState.Open)
            ?? found.Find(row => row.TurnId == turn.Id);
    }

    /// <summary>A new item of <paramref name="kind"/> for <paramref name="targetId"/>, added to the set.</summary>
    public static ReportProposalItem NewItem(IUserDataUnitOfWork userData, ReportProposalSet set, ReportProposalItemKind kind, string targetId)
    {
        var item = new ReportProposalItem { SetId = set.Id, Set = set, Kind = kind, TargetId = targetId };
        set.Items.Add(item);
        userData.Repository<ReportProposalItem>().Add(item);
        return item;
    }

    /// <summary>Takes <paramref name="item"/> out of the set.</summary>
    public static void Remove(IUserDataUnitOfWork userData, ReportProposalSet set, ReportProposalItem item)
    {
        _ = set.Items.Remove(item);
        userData.Repository<ReportProposalItem>().Remove(item);
    }
}
