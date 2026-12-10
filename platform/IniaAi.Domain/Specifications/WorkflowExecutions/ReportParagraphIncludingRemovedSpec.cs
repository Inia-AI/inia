using Ardalis.Specification;
using IniaAi.Domain.Entities.WorkflowExecutions;

namespace IniaAi.Domain.Specifications.WorkflowExecutions;

/// <summary>
/// A paragraph by id within its run and organization, also when the paragraph itself was removed,
/// so a write to it can say so. A paragraph whose section or report was removed is not found.
/// </summary>
public sealed class ReportParagraphIncludingRemovedSpec : Specification<ReportParagraph>, ISingleResultSpecification<ReportParagraph>
{
    public ReportParagraphIncludingRemovedSpec(string paragraphId, string workflowExecutionId, string organizationId)
    {
        _ = Query
            .IgnoreQueryFilters()
            .Where(p => p.Id == paragraphId
                && !p.Section.IsDeleted
                && !p.Section.WorkflowReport.IsDeleted
                && p.Section.WorkflowReport.WorkflowExecutionId == workflowExecutionId
                && p.Section.WorkflowReport.OrganizationId == organizationId);
    }
}
