namespace Edvaniq.Services.Planning.Domain;

// a day of one goal the planner leaves as it is (#524)
public sealed record FixedDay(DateOnly StudyDay, IReadOnlyList<Block> Done, IReadOnlyList<Block> Open)
{
    public IEnumerable<Block> Blocks => Done.Concat(Open);
}

// where the planner starts after the fixed days, with the topics as they are by then
internal sealed record FixedStart(DateOnly Start, IReadOnlyList<TopicToPlan> Topics, IReadOnlySet<Guid> Introduced, IReadOnlyList<DayPlan> Days)
{
    private readonly Dictionary<Guid, int> open = [];

    public long LearnMinutes => Days.SelectMany(day => day.Blocks).Where(block => block.Kind == BlockKind.Learn).Sum(block => (long)block.Minutes);

    // in whole steps, done blocks already show in the mastery
    public long OpenMinutes(Guid topicId) => open.GetValueOrDefault(topicId) / StudyPlanner.Step * StudyPlanner.Step;

    public static FixedStart Of(IReadOnlyCollection<TopicToPlan> topics, IReadOnlyList<FixedDay> days, DateOnly today)
    {
        var byId = topics.ToDictionary(topic => topic.TopicId);
        var introduced = new HashSet<Guid>();
        for (var i = 0; i < days.Count; i++)
        {
            var day = days[i].StudyDay;
            if (day != today.AddDays(i))
            {
                throw new ArgumentException("The fixed days have to follow each other from today on.", nameof(days));
            }

            foreach (var block in days[i].Blocks)
            {
                if (!byId.TryGetValue(block.TopicId, out var topic))
                {
                    continue;
                }

                if (block.Kind == BlockKind.Review)
                {
                    byId[block.TopicId] = topic with { Past = topic.Past with { LastReview = day } };
                }
                else if (topic.IsNew)
                {
                    introduced.Add(block.TopicId);
                    byId[block.TopicId] = topic with { IsNew = false, Past = topic.Past with { FirstLearned = topic.Past.FirstLearned ?? day } };
                }
            }
        }

        var start = new FixedStart(
            today.AddDays(days.Count),
            [.. topics.Select(topic => byId[topic.TopicId])],
            introduced,
            [.. days.Select(day => new DayPlan(day.StudyDay, [.. day.Blocks])).Where(day => day.Blocks.Count > 0)]);
        foreach (var block in days.SelectMany(day => day.Open).Where(block => block.Kind == BlockKind.Learn))
        {
            start.open[block.TopicId] = start.open.GetValueOrDefault(block.TopicId) + block.Minutes;
        }

        return start;
    }
}