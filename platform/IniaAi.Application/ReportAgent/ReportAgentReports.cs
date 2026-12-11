using IniaAi.Domain.Entities.WorkflowExecutions;
using IniaAi.Domain.UserData.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Application.ReportAgent;

public static class ReportAgentReports
{
    /// <summary>Whether the organization has a report of the run.</summary>
    public static Task<bool> ExistsAsync(IUserDataUnitOfWork userData, string organizationId, string executionId, CancellationToken cancellationToken)
    {
        return userData.Repository<WorkflowReport>()
            .GetAll()
            .AnyAsync(row => row.WorkflowExecutionId == executionId && row.OrganizationId == organizationId, cancellationToken);
    }
}
