namespace Edvaniq.Services.Planning.Application;

// the week as the list shows it, without the empty days after the last exam
public sealed class WeekPlans(TodayPlans plans)
{
    public async Task<WeekPlanResult> ShownAsync(CancellationToken cancellationToken)
    {
        var week = await plans.WeekAsync(cancellationToken);
        return week with { Days = [.. week.Days.Take(week.Plan.DaysShown)] };
    }
}