using IniaAi.Domain.Common;
using IniaAi.Domain.Entities.Documents;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace IniaAi.Domain.Entities.UserManagement;

/// <summary>
/// Represents an organization.
/// </summary>
public class Organization : Entity<Organization>
{
    public const int NAME_MAX_LENGTH = 250;

    [Required]
    [StringLength(NAME_MAX_LENGTH)]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether the organization is active.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Whether customers signed this organization up themselves and pay with a prepaid balance, rather
    /// than under an enterprise contract.
    /// </summary>
    public bool IsSelfServe { get; set; }

    /// <summary>
    /// The tenant API key fields that stored keys replaced. Only the startup move into stored keys
    /// reads them, and it empties them; the columns go in a later release.
    /// </summary>
    [StringLength(500)]
    public string? ParallelApiKey { get; set; }

    [StringLength(500)]
    public string? PerplexityApiKey { get; set; }

    [StringLength(500)]
    public string? FmpApiKey { get; set; }

    /// <summary>
    /// Number of approvals (or rejections) required for a pending signature override to be
    /// promoted (or cancelled). The proposer's submission counts as the first approve, so a
    /// threshold of 2 means one additional reviewer approval is needed. Minimum is 2.
    /// </summary>
    [Range(2, int.MaxValue)]
    public int SignatureReviewThreshold { get; set; } = 2;

    /// <summary>
    /// This organization's daily batch of workflow agent spend, in USD. Null uses the
    /// deployment's <c>PlatformSettings:EditorAgent:DailySpendBatchUsd</c>.
    /// </summary>
    [Range(typeof(decimal), "0.01", "100000")]
    [Precision(18, 2)]
    public decimal? EditorAgentDailySpendBatchUsd { get; set; }

    /// <summary>
    /// The most this organization's Inia messages may spend in a UTC month, in USD, set by an admin.
    /// Null sets no monthly cap: only the deployment's daily cap applies.
    /// </summary>
    [Precision(18, 2)]
    public decimal? ReportAgentMonthlySpendCapUsd { get; set; }

    /// <summary>The user who last set or cleared <see cref="ReportAgentMonthlySpendCapUsd"/>.</summary>
    [StringLength(450)]
    public string? ReportAgentMonthlySpendCapSetByUserId { get; set; }

    /// <summary>When <see cref="ReportAgentMonthlySpendCapUsd"/> was last set or cleared.</summary>
    public DateTime? ReportAgentMonthlySpendCapSetAt { get; set; }

    public ICollection<User> Users { get; private set; } = [];
    public ICollection<UserOrganization> UserOrganizations { get; private set; } = [];
    public ICollection<Document> Documents { get; set; } = [];

    internal Organization()
    {
    }

    public Organization(string name, string? customId = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Organization name cannot be null or empty.", nameof(name));
        }

        if (customId is not null)
        {
            Id = customId;
        }

        Name = name;
    }
}
