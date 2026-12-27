extern alias le;
using System.Globalization;
using Edvaniq.Services.Planning.Application;
using Edvaniq.Services.Planning.Domain;
using LE = le::Edvaniq.Services.LearningEngine.Domain;

namespace Edvaniq.Services.Planning.UnitTests;

public class HintSeries
{
    private static readonly DateTime Start = new(2026, 11, 16, 15, 0, 0, DateTimeKind.Utc);

    private sealed class Counts
    {
        public int Runs, Days, Night, Session, Any, AnyNight, WithNew;
        public List<int> PerRun = [];
        public int WeeksOverOne, Weeks; public Dictionary<string, List<HashSet<int>>> Variants = []; public List<int> Lengths = [];
    }

    [Fact(Explicit = true)]
    public async Task Count()
    {
        var lines = new List<string>();
        var total = new Counts();
        foreach (var budget in new[] { 30, 60 })
        foreach (var topics in new[] { 4, 8, 15 })
        foreach (var goals in new[] { 1, 2 })
        foreach (var exam in new int?[] { 14, 35, null })
        foreach (var right in new[] { 0.55, 0.75, 0.9 })
        foreach (var active in new[] { 0.8 })
        {
            var counts = new Counts();
            for (var seed = 0; seed < 4; seed++)
            {
                await RunAsync(counts, total, budget, topics, goals, exam, right, active, seed);
            }
            var week = 7.0 / counts.Days;
            lines.Add(string.Join('\t', budget, topics, goals, exam?.ToString(CultureInfo.InvariantCulture) ?? "-", right.ToString(CultureInfo.InvariantCulture), active.ToString(CultureInfo.InvariantCulture),
                F(counts.PerRun.Sum() * week), F(counts.Night * week), F(counts.Session * week), F(counts.WithNew * week), F(counts.Any * week), F(counts.AnyNight * week), string.Join('\t', counts.Variants.OrderBy(v => v.Key).Select(v => $"{v.Key}={F(v.Value.Sum(d => d.Count) * week)}/{F(100.0 * v.Value.SelectMany((d, i) => Enumerable.Range(0, counts.Lengths[i] / 7).Select(w => d.Count(x => x / 7 == w) > 1 ? 1 : 0)).Average())}"))));
        }
        await File.WriteAllLinesAsync(Environment.GetEnvironmentVariable("SERIES_OUT")!, lines);
    }

    private static string F(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static async Task RunAsync(Counts a, Counts b, int budget, int topics, int goals, int? exam, double right, double active, int seed)
    {
        var random = new Random(seed * 7919 + budget * 31 + topics * 17 + goals);
        var world = new PlanWorld { Default = DailyBudget.Uniform(budget), Now = Start };
        var records = new Dictionary<Guid, List<LE.LearningRecord>>();
        var introduced = new Dictionary<Guid, LE.TopicIntroduction>();
        var skill = new Dictionary<Guid, double>();
        for (var g = 0; g < goals; g++)
        {
            var goal = world.AddGoal($"g{g}", exam is { } days ? DateOnly.FromDateTime(Start).AddDays(days + g * 7) : null);
            for (var t = 0; t < topics; t++)
            {
                var topic = world.AddTopic(goal, 50, TopicState.New, size: random.Next(1, 5));
                records[topic] = [];
                skill[topic] = Math.Clamp(right + (random.NextDouble() - 0.5) * 0.3, 0.2, 0.98);
            }
        }

        Dictionary<Guid, TopicStanding> Assess() => records.ToDictionary(entry => entry.Key, entry =>
        {
            var first = entry.Value.Count == 0 ? null : introduced.GetValueOrDefault(entry.Key);
            if (!introduced.ContainsKey(entry.Key)) return new TopicStanding(50, TopicState.New);
            var standing = LE.TopicStates.Assess(entry.Value, first, world.Now);
            return new TopicStanding(standing.Mastery, Enum.Parse<TopicState>(standing.State.ToString()));
        });

        WeekPlanResult? last = null;
        Dictionary<Guid, TopicStanding>? lastStandings = null;
        var hintDays = new HashSet<int>();
        var variants = new Dictionary<string, HashSet<int>>();
        void Hit(string name, bool hit, int day) { if (!variants.TryGetValue(name, out var set)) variants[name] = set = []; if (hit) set.Add(day); }
        WeekPlanResult? morning = null; Dictionary<Guid, TopicStanding>? morningStandings = null; int? shownAt = null; int? shownWeak = null;
        async Task<WeekPlanResult> FetchAsync(int day, bool night)
        {
            var now = Assess();
            world.Standings = now;
            var week = await world.Plans().WeekAsync(TestContext.Current.CancellationToken);
            if (last is not null && !(exam is { } e && day >= e))
            {
                var from = week.Days[2].StudyDay;
                var to = last.Days[^1].StudyDay;
                Dictionary<Guid, int> Minutes(WeekPlanResult plan) => plan.Days.Where(d => d.StudyDay >= from && d.StudyDay <= to).SelectMany(d => d.Blocks)
                    .GroupBy(block => block.Block.TopicId).ToDictionary(group => group.Key, group => group.Sum(block => block.Block.Minutes));
                var (before, after) = (Minutes(last), Minutes(week));
                var more = after.Where(entry => entry.Value > before.GetValueOrDefault(entry.Key)).Select(entry => entry.Key).ToList();
                bool Worse(Guid topic) => lastStandings![topic].State != TopicState.New && now[topic].State < lastStandings[topic].State;
                bool NewWeak(Guid topic) => lastStandings![topic].State == TopicState.New && now[topic].State == TopicState.Weakness;
                if (more.Count > 0) { a.Any++; if (night) a.AnyNight++; }
                if (more.Any(Worse))
                {
                    if (night) a.Night++; else a.Session++;
                    hintDays.Add(day);
                }
                if (more.Any(topic => Worse(topic) || NewWeak(topic))) a.WithNew++;
            }
            if (last is not null && !(exam is { } e2 && day >= e2))
            {
                void Compare(string name, WeekPlanResult old, Dictionary<Guid, TopicStanding> was)
                {
                    var from = week.Days[2].StudyDay; var to = old.Days[^1].StudyDay;
                    Dictionary<Guid, int> Sum(WeekPlanResult plan) => plan.Days.Where(d => d.StudyDay >= from && d.StudyDay <= to).SelectMany(d => d.Blocks)
                        .GroupBy(block => block.Block.TopicId).ToDictionary(group => group.Key, group => group.Sum(block => block.Block.Minutes));
                    var (before, after) = (Sum(old), Sum(week));
                    foreach (var least in new[] { 1, 10, 20 })
                    {
                        var more = after.Where(entry => entry.Value - before.GetValueOrDefault(entry.Key) >= least).Select(entry => entry.Key).ToList();
                        bool Worse(Guid t) => was[t].State != TopicState.New && now[t].State < was[t].State;
                        Hit($"{name} worse {least:00}", more.Any(Worse), day);
                        Hit($"{name} weak {least:00}", more.Any(t => Worse(t) && now[t].State == TopicState.Weakness), day);
                    }
                }
                Compare("each", last, lastStandings!);
                if (night && morning is not null) Compare("daily", morning, morningStandings!);
                if (night) Compare("night", last, lastStandings!);
            }
            if (morning is not null && night && !(exam is { } e3 && day >= e3))
            {
                // the same moment, only with the standings from back then
                var kept = world.Kept;
                world.Standings = morningStandings;
                var old = await world.Plans().WeekAsync(TestContext.Current.CancellationToken);
                world.Kept = kept; world.Standings = now;
                Dictionary<Guid, int> Sum(WeekPlanResult plan) => plan.Days.Skip(2).SelectMany(d => d.Blocks).GroupBy(block => block.Block.TopicId).ToDictionary(group => group.Key, group => group.Sum(block => block.Block.Minutes));
                var (before, after) = (Sum(old), Sum(week));
                foreach (var least in new[] { 1, 10, 20, 30 })
                {
                    var more = after.Where(entry => entry.Value - before.GetValueOrDefault(entry.Key) >= least).Select(entry => entry.Key).ToList();
                    bool Worse(Guid t) => morningStandings![t].State != TopicState.New && now[t].State < morningStandings[t].State;
                    Hit($"cf worse {least:00}", more.Any(Worse), day);
                    Hit($"cf weak {least:00}", more.Any(t => Worse(t) && now[t].State == TopicState.Weakness), day);
                }
            }
            if (night) { morning = week; morningStandings = now; }
            last = week;
            lastStandings = now;
            return week;
        }

        var length = Math.Min(28, exam ?? 28);
        for (var day = 0; day < length; day++)
        {
            world.Now = Start.AddDays(day);
            world.Done.Clear();
            var learns = random.NextDouble() < active;
            if (!learns) continue;
            var week = await FetchAsync(day, night: true);
            for (var guard = 0; guard < 30; guard++)
            {
                if (week.Today.Blocks.FirstOrDefault(block => !block.Done) is not { } block) break;
                var topic = block.Block.TopicId;
                var isNew = !introduced.ContainsKey(topic);
                var unit = world.Now;
                world.Now = world.Now.AddMinutes(block.Block.Minutes);
                var questions = block.Block.Kind == BlockKind.Review ? 5 : SessionSteps.QuestionsFor(block.Block, isNew) + (isNew ? 3 : 0);
                if (block.Block.Kind == BlockKind.Review)
                    for (var c = 0; c < 8; c++) Answer(topic, card: true);
                for (var q = 0; q < questions; q++) Answer(topic, card: false);
                if (isNew && block.Block.Kind == BlockKind.Learn)
                    introduced[topic] = LE.TopicIntroduction.Create(PlanWorld.Owner, topic, Guid.NewGuid(), unit.AddSeconds(-1), unit.AddSeconds(-1));
                skill[topic] = Math.Min(0.97, skill[topic] + 0.01);
                world.Finish(block);
                week = await FetchAsync(day, night: false);
            }
        }
        a.Runs++; b.Runs++;
        a.Days += length;
        a.PerRun.Add(hintDays.Count); a.Lengths.Add(length);
        foreach (var (name, set) in variants) { if (!a.Variants.TryGetValue(name, out var list)) a.Variants[name] = list = []; list.Add(set); }
        foreach (var w in Enumerable.Range(0, length / 7))
        {
            a.Weeks++;
            if (hintDays.Count(day => day / 7 == w) > 1) a.WeeksOverOne++;
        }

        void Answer(Guid topic, bool card)
        {
            var ok = random.NextDouble() < skill[topic];
            records[topic].Add(LE.LearningRecord.Create(Guid.NewGuid(), PlanWorld.Owner, topic, Guid.NewGuid(), null, ok, random.Next(1, 4), null, LE.Mode.Practice,
                world.Now.AddSeconds(-60 + records[topic].Count % 50), card ? (ok ? LE.CardRating.Good : LE.CardRating.Again) : null));
        }
    }
}
