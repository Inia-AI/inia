using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using IniaAi.Domain.Common;
using IniaAi.Domain.Reruns;
using Microsoft.EntityFrameworkCore;

namespace IniaAi.Domain.Business.Reporting;

[Index(nameof(JobId))]
[Index(nameof(PrivateEquityMonitoringObservationId), nameof(JobId), IsUnique = true)]
[LiveData]
public class PrivateEquityMonitoringObservationJob : Entity<PrivateEquityMonitoringObservationJob>
{
    [Required]
    [MaxLength(450)]
    public string PrivateEquityMonitoringObservationId { get; set; } = string.Empty;

    [Required]
    [MaxLength(450)]
    public string JobId { get; set; } = string.Empty;

    [ForeignKey(nameof(PrivateEquityMonitoringObservationId))]
    [DeleteBehavior(DeleteBehavior.Cascade)]
    public PrivateEquityMonitoringObservation? Observation { get; set; }
}
