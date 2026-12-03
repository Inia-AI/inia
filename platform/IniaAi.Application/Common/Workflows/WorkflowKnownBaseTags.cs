using IniaAi.Common.Constants;
using IniaAi.Domain.Entities.Workflows;
using IniaAi.Domain.Entities.Workflows.Blocks;

namespace IniaAi.Application.Common.Workflows;

/// <summary>
/// The base replacement tags that can resolve on this workflow for the agent-template grammar:
/// block tags, variable tags, document-class keys, signature fields and reserved inputs. A
/// skill's signature-field reference is legitimate (the rename refusal guards it). The template
/// save's unresolved-reference warnings come from the dependency map instead, which resolves
/// per block as the run does.
/// </summary>
public static class WorkflowKnownBaseTags
{
    public static HashSet<string> Collect(Workflow workflow)
    {
        var known = new HashSet<string>(StringComparer.FromComparison(ReplacementTags.Comparison));

        foreach (Block block in workflow.GetAllBlocks())
        {
            if (!string.IsNullOrWhiteSpace(block.ReplacementTag))
            {
                _ = known.Add(block.ReplacementTag);
            }
        }

        if (workflow.Variables is not null)
        {
            foreach (WorkflowVariable variable in workflow.Variables)
            {
                if (!string.IsNullOrWhiteSpace(variable.ReplacementTag))
                {
                    _ = known.Add(variable.ReplacementTag);
                }
            }
        }

        if (workflow.DocumentClasses is not null)
        {
            foreach (DocumentClass documentClass in workflow.DocumentClasses)
            {
                if (!string.IsNullOrWhiteSpace(documentClass.Key))
                {
                    _ = known.Add(documentClass.Key);
                }
            }
        }

        if (workflow.SignatureFields is not null)
        {
            foreach (WorkflowSignatureField field in workflow.SignatureFields)
            {
                if (!string.IsNullOrWhiteSpace(field.Name))
                {
                    _ = known.Add(field.Name);
                }
            }
        }

        foreach (string reservedTag in SharedInputKeys.ReservedReplacementTags)
        {
            _ = known.Add(reservedTag);
        }

        return known;
    }
}
