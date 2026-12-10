using Ardalis.Specification;
using IniaAi.Domain.Entities.WorkflowExecutions;

namespace IniaAi.Domain.Specifications.WorkflowExecutions;

/// <summary>A run's report with its sections and their paragraphs, in one read.</summary>
public sealed class WorkflowReportWithDetailsSpec : Specification<WorkflowReport>, ISingleResultSpecification<WorkflowReport>
{
    /// <param name="withDataOutputs">Also reads the report's data outputs.</param>
    public WorkflowReportWithDetailsSpec(string workflowExecutionId, string organizationId, bool withDataOutputs = false)
    {
        _ = Query
            .Where(r => r.WorkflowExecutionId == workflowExecutionId
                && r.OrganizationId == organizationId)
            .Include(r => r.Sections.OrderBy(s => s.Order))
                .ThenInclude(s => s.Paragraphs.OrderBy(p => p.Order))
            .AsNoTracking();

        if (withDataOutputs)
        {
            _ = Query
                .Include(r => r.DataOutputs)
                .AsSplitQuery();
        }
    }
}
