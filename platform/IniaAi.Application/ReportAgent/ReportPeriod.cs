namespace IniaAi.Application.ReportAgent;

/// <summary>
/// The dates a report's exchange rates may come from. A run carries no period of its own, only the
/// date of the review, so the period ends on the review date, or on the day the run completed when
/// it has no review date or one before <see cref="EARLIEST"/>, plus <see cref="END_SLACK_DAYS"/>
/// day: a review date stored at midnight in the analyst's time zone can fall on the day before in
/// UTC. It starts on 1 January <see cref="YEARS_BEFORE"/> years before that date's year: the years
/// of a three-year spread, their comparatives and the lag between a year's end and its review. It
/// never starts before <see cref="EARLIEST"/>, the first date the exchange rate service has rates for.
/// </summary>
public sealed record ReportPeriod(DateOnly Start, DateOnly End)
{
    public const int YEARS_BEFORE = 5;
    public const int END_SLACK_DAYS = 1;

    public static readonly DateOnly EARLIEST = new(1990, 1, 1);

    public static ReportPeriod Of(DateTime? reviewDate, DateTime? completedAt, DateTime createdAt)
    {
        DateOnly anchor = Usable(reviewDate) ?? Usable(completedAt) ?? DateOnly.FromDateTime(createdAt);
        var start = new DateOnly(Math.Max(anchor.Year - YEARS_BEFORE, EARLIEST.Year), 1, 1);
        return new ReportPeriod(start, anchor.AddDays(END_SLACK_DAYS));
    }

    public bool Contains(DateOnly date)
    {
        return date >= Start && date <= End;
    }

    private static DateOnly? Usable(DateTime? date)
    {
        return date is DateTime value && DateOnly.FromDateTime(value) >= EARLIEST ? DateOnly.FromDateTime(value) : null;
    }
}
