using System.Globalization;
using FluentValidation;
using IniaAi.Configuration.Platform;
using Microsoft.Extensions.Options;

namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The monthly cap is null, or dollars and cents from one message's ceiling
/// (<see cref="AgentMessageSettings.MaxBudgetUsdPerMessage"/>) up: a lower cap would refuse every message.
/// </summary>
public sealed class SetReportAgentMonthlyCapCommandValidator : AbstractValidator<SetReportAgentMonthlyCapCommand>
{
    public const decimal MAX_CAP_USD = 1_000_000m;
    public const string OUT_OF_RANGE = "Enter a monthly cap from {0} to $1,000,000.00, or clear the field to set no monthly cap.";
    public const string TOO_PRECISE = "Enter the monthly cap in dollars and cents, with at most two decimals.";

    private const string USD_FORMAT = "$#,0.00";

    public SetReportAgentMonthlyCapCommandValidator(IOptions<ReportAgentSettings> settings)
    {
        decimal floor = settings.Value.MaxBudgetUsdPerMessage;
        _ = RuleFor(command => command.OrganizationId).NotEmpty();
        _ = RuleFor(command => command.UserId).NotEmpty();
        _ = RuleFor(command => command.MonthlyCapUsd)
            .InclusiveBetween(floor, MAX_CAP_USD)
            .WithMessage(string.Format(CultureInfo.InvariantCulture, OUT_OF_RANGE, floor.ToString(USD_FORMAT, CultureInfo.InvariantCulture)))
            .PrecisionScale(18, 2, ignoreTrailingZeros: true)
            .WithMessage(TOO_PRECISE)
            .When(command => command.MonthlyCapUsd is not null);
    }
}
