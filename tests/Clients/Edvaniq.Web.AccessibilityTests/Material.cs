using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.Playwright;

namespace Edvaniq.Web.AccessibilityTests;

// A text and its topics as Content and Knowledge answer them, for the stub gateway and for answers a test gives the page
// itself. One topic has a long word without a break, as a heading from the analysis might.
internal static class Material
{
    public static readonly Guid DocumentId = Guid.Parse("0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01");

    // The goals of Goals, the material here belongs to the first.
    public static readonly Guid GoalId = Guid.Parse("1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c5d");

    public static readonly Guid OtherGoalId = Guid.Parse("2b3c4d5e-6f7a-4b8c-9d0e-1f2a3b4c5d6e");

    public const string LongWord = "Donaudampfschifffahrtselektrizitätenhauptbetriebswerkbauunterbeamtengesellschaft";

    public static readonly object[] Topics =
    [
        new
        {
            id = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50"),
            learningGoalId = GoalId,
            name = "Photosynthese",
            documentId = DocumentId,
            position = 0,
            subtopics = new[]
            {
                new { id = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d"), name = "Lichtreaktion", documentId = DocumentId, position = 1 },
                new { id = Guid.Parse("7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e"), name = LongWord, documentId = DocumentId, position = 2 },
            },
        },
    ];

    public static object Document(string status, string? failureReason = null, string title = "Skript Biologie") => new
    {
        id = DocumentId,
        title,
        status,
        failureReason,
        createdAt = new DateTime(2026, 11, 11, 9, 0, 0, DateTimeKind.Utc),
        learningGoalId = GoalId,
    };

    // Answers the page's calls to Content and Knowledge in the browser. Each call takes the next answer of its list and
    // the last one stays. The web host and its routes are tested elsewhere, here only the page counts.
    public static async Task AnswerAsync(IPage page, IReadOnlyList<object> documents, IReadOnlyList<object> topics, object? pasted = null)
    {
        var documentCalls = 0;
        var topicCalls = 0;
        await page.RouteAsync("**/api/content/documents", route =>
            route.Request.Method == "POST"
                ? FulfillAsync(route, pasted ?? Document("Uploaded"))
                : FulfillAsync(route, documents[Math.Min(Interlocked.Increment(ref documentCalls) - 1, documents.Count - 1)]));
        Task Topics(IRoute route) =>
            FulfillAsync(route, topics[Math.Min(Interlocked.Increment(ref topicCalls) - 1, topics.Count - 1)]);
        await page.RouteAsync("**/api/knowledge/topics", Topics);

        // The topic directory asks with the hidden ones (#294), the glob above leaves a query out.
        await page.RouteAsync("**/api/knowledge/topics?includeHidden=true", Topics);
    }

    // Since #278 nothing goes up without the tick. Found by its role and label, so the label has to name it.
    public static ILocator Confirmation(IPage page) =>
        page.GetByRole(AriaRole.Checkbox, new PageGetByRoleOptions { Name = "Ich lade nur eigenes Material hoch" });

    // With material there already, the form for more is folded up.
    public static Task OpenFormAsync(IPage page) =>
        page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Material hinzufügen", Exact = true }).PressAsync("Enter");

    public static Task OpenListAsync(IPage page) => page.Locator("#material-list-heading").PressAsync("Enter");

    public static Task ConfirmAsync(IPage page) => Confirmation(page).CheckAsync();

    public static readonly Guid TopicId = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");

    // The attempt every question of AnswerQuizAsync belongs to, so also the answer's id at LearningEngine.
    public static readonly Guid AttemptId = Guid.Parse("8c9d0e1f-2a3b-4c4d-9e5f-6a7b8c9d0e1f");

    // LearningEngine's mastery of the topic, with the answer of AnswerQuizAsync once arrived returns true.
    public static Task AnswerMasteryAsync(IPage page, Func<bool> arrived) =>
        page.RouteAsync("**/api/learningengine/mastery", route => FulfillAsync(route, new
        {
            ruleVersion = 2,
            topics = new[]
            {
                arrived()
                    ? new { topicId = TopicId, mastery = 62, state = "building", lastAnswerId = (Guid?)AttemptId }
                    : new { topicId = TopicId, mastery = 50, state = "new", lastAnswerId = (Guid?)null },
            },
        }));

    // Today's plan as Planning answers it: a review of the topic and learn time for both subtopics, one of them the
    // long word. Without blocks it says why with emptyReason.
    // First done blocks are finished, all three reach the goal, Lichtreaktion's learn block is BlockId
    public static object Plan(string? emptyReason = null, bool masteryAvailable = true, int? daysToExam = null, int done = 0) => new
    {
        studyDay = new DateOnly(2026, 11, 11),
        blocks = emptyReason is not null
            ? []
            : new[]
            {
                new { id = ReviewBlockId, topicId = TopicId, minutes = 10, kind = "review", done = done > 0, learningGoalId = ExamGoalId, reason = done > 0 ? null : Reason("due") },
                new { id = BlockId, topicId = LightReactionId, minutes = 20, kind = "learn", done = done > 1, learningGoalId = FreeGoalId, reason = done > 1 || !masteryAvailable ? null : Reason("new") },
                new { id = LongWordBlockId, topicId = LongWordTopicId, minutes = 15, kind = "learn", done = done > 2, learningGoalId = ExamGoalId, reason = done > 2 || !masteryAvailable ? null : Reason("weakness") },
            },
        dailyGoal = emptyReason is not null ? "none" : done >= 3 ? "reached" : "open",
        nextBlockId = emptyReason is not null || done >= 3 ? (Guid?)null : new[] { ReviewBlockId, BlockId, LongWordBlockId }[done],
        emptyReason,
        masteryAvailable,
        shortenedTopicIds = emptyReason is not null ? Array.Empty<Guid>() : [LongWordTopicId],
        questionPoolsAvailable = true,
        notReadyTopicIds = Array.Empty<Guid>(),
        examDate = daysToExam is null ? (DateOnly?)null : new DateOnly(2027, 3, 1),
        daysToExam,
        learningGoals = PlannedGoals(daysToExam),
    };

    // Why Planning put a block there (#528), daysToExam only for exam
    private static object? Reason(string kind, int? daysToExam = null) => new { kind, daysToExam };

    // an ordinary day of one goal, without cards it starts with a review
    public static object Day(bool cardsAvailable = true, object? overbooked = null, bool severalGoals = false)
    {
        var blocks = new[]
        {
            (Id: ReviewBlockId, Topic: TopicId, Goal: ExamGoalId, Reason: Reason(cardsAvailable ? "weakness" : "due")),
            (Id: BlockId, Topic: LightReactionId, Goal: severalGoals ? FreeGoalId : ExamGoalId, Reason: Reason("new")),
            (Id: LongWordBlockId, Topic: TopicId, Goal: ExamGoalId, Reason: Reason("continue")),
        };
        return new
        {
            studyDay = new DateOnly(2026, 11, 11),
            blocks = blocks.Select(block => new { id = block.Id, topicId = block.Topic, minutes = 15, kind = !cardsAvailable && block.Id == ReviewBlockId ? "review" : "learn", done = false, learningGoalId = block.Goal, reason = block.Reason }).ToArray(),
            dailyGoal = "open",
            nextBlockId = ReviewBlockId,
            masteryAvailable = true,
            cardsAvailable,
            shortenedTopicIds = Array.Empty<Guid>(),
            questionPoolsAvailable = true,
            notReadyTopicIds = Array.Empty<Guid>(),
            examDate = new DateOnly(2027, 3, 1),
            daysToExam = 110,
            learningGoals = new object[]
            {
                new { id = ExamGoalId, name = "Biologie-Klausur im ersten Halbjahr", examDate = new DateOnly(2027, 3, 1), daysToExam = 110, minutesToday = severalGoals ? 30 : 45, overbooked },
                new { id = FreeGoalId, name = "C# lernen", examDate = (DateOnly?)null, daysToExam = (int?)null, minutesToday = 15 },
            }[..(severalGoals ? 2 : 1)],
        };
    }

    private static readonly Guid ExamGoalId = Guid.Parse("2b3c4d5e-6f7a-4b8c-9d0e-1f2a3b4c5d6e");
    private static readonly Guid FreeGoalId = Guid.Parse("2b3c4d5e-6f7a-4b8c-9d0e-1f2a3b4c5d6f");

    // the goals of the plan's blocks, one with a name that is one long word
    private static object[] PlannedGoals(int? daysToExam) =>
    [
        new { id = ExamGoalId, name = $"Biologie-Klausur {LongWord}", examDate = daysToExam is null ? (DateOnly?)null : new DateOnly(2027, 3, 1), daysToExam },
        new { id = FreeGoalId, name = "C# lernen", examDate = (DateOnly?)null, daysToExam = (int?)null },
    ];

    // Answers the plan and the topics in the browser, each call takes the next plan of the list and the last one stays.
    // The user has a goal and no material in the analysis.
    public static Task AnswerPlanAsync(IPage page, params object[] plans) =>
        AnswerPlanAsync(page, Goals, Document("Ready"), plans);

    public static async Task AnswerPlanAsync(IPage page, object[] goals, object document, params object[] plans)
    {
        var calls = 0;
        await AnswerAsync(page, documents: [new[] { document }], topics: [Topics]);
        await AnswerGoalListAsync(page, goals);
        await page.RouteAsync("**/api/planning/plan/today", route =>
            FulfillAsync(route, plans[Math.Min(Interlocked.Increment(ref calls) - 1, plans.Length - 1)]));
    }

    // The week as Planning answers it (#379): today the blocks of Plan, tomorrow nothing, the day after one learn block.
    // Without blocks it says why with emptyReason.
    public static object Week(string? emptyReason = null, object[]? goals = null)
    {
        var empty = emptyReason is not null;
        var longWord = Guid.Parse("7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e");
        object[] today = empty
            ? []
            :
            [
                new { topicId = TopicId, minutes = 10, kind = "review", learningGoalId = FreeGoalId, reason = Reason("due") },
                new { topicId = longWord, minutes = 15, kind = "learn", learningGoalId = ExamGoalId, reason = Reason("exam", 3) },
            ];
        object[] later = empty ? [] : [new { topicId = TopicId, minutes = 30, kind = "learn", learningGoalId = ExamGoalId, reason = Reason("exam", 1) }];
        return new
        {
            learningGoals = goals ?? PlannedGoals(null),
            days = new[]
            {
                new { studyDay = new DateOnly(2026, 11, 11), blocks = today },
                new { studyDay = new DateOnly(2026, 11, 12), blocks = Array.Empty<object>() },
                new { studyDay = new DateOnly(2026, 11, 13), blocks = later },
            },
            emptyReason,
            masteryAvailable = true,
            shortenedTopicIds = empty ? Array.Empty<Guid>() : [longWord],
            questionPoolsAvailable = true,
            notReadyTopicIds = Array.Empty<Guid>(),
        };
    }

    public static async Task AnswerWeekAsync(IPage page, object week)
    {
        await AnswerAsync(page, documents: [new[] { Document("Ready") }], topics: [Topics]);
        await page.RouteAsync("**/api/planning/plan/week", route => FulfillAsync(route, week));
    }

    // A question of the topic as Assessment asks it, or 409 while there are none. The answer is graded with the given
    // option against the second one being right.
    public static async Task AnswerQuizAsync(IPage page, bool ready = true, string explanation = "Die Lichtreaktion läuft an den Membranen der Thylakoide ab.")
    {
        var attempt = AttemptId;
        await AnswerAsync(page, documents: [new[] { Document("Ready") }], topics: [Topics]);
        await page.RouteAsync("**/api/assessment/attempts", route => ready
            ? FulfillAsync(route, new
            {
                id = attempt,
                topicId = TopicId,
                questionId = Guid.NewGuid(),
                text = $"Wo findet die Lichtreaktion statt? ({LongWord})",
                options = new[] { "Im Zellkern", "In den Thylakoiden", LongWord },
                difficulty = 1,
            }, 201)
            : route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 409,
                ContentType = "application/problem+json",
                Body = """{"status":409,"title":"Zu diesem Thema gibt es noch keine Fragen."}""",
            }));
        await page.RouteAsync("**/api/assessment/attempts/*/answer", route =>
        {
            var option = JsonDocument.Parse(route.Request.PostData!).RootElement.GetProperty("option").GetInt32();
            return FulfillAsync(route, new
            {
                id = attempt,
                topicId = TopicId,
                questionId = Guid.NewGuid(),
                option,
                correct = option == 1,
                answer = 1,
                explanation,
                responseTimeMs = 1000,
                answeredAt = DateTime.UtcNow,
            });
        });
    }

    // A multiple choice question (#357): the first and the third option are right. The grade comes from the options sent.
    public static async Task AnswerMultipleChoiceAsync(IPage page, List<string> sent)
    {
        var attempt = AttemptId;
        await AnswerAsync(page, documents: [new[] { Document("Ready") }], topics: [Topics]);
        await page.RouteAsync("**/api/assessment/attempts", route => FulfillAsync(route, new
        {
            id = attempt,
            topicId = TopicId,
            questionId = Guid.NewGuid(),
            type = "multipleChoice",
            text = "Was braucht die Photosynthese?",
            options = new[] { "Licht", "Sauerstoff", "Wasser", LongWord },
            difficulty = 2,
        }, 201));
        await page.RouteAsync("**/api/assessment/attempts/*/answer", route =>
        {
            sent.Add(route.Request.PostData ?? "");
            var options = JsonDocument.Parse(route.Request.PostData!).RootElement.GetProperty("options")
                .EnumerateArray().Select(option => option.GetInt32()).ToArray();
            return FulfillAsync(route, new
            {
                id = attempt,
                topicId = TopicId,
                questionId = Guid.NewGuid(),
                type = "multipleChoice",
                option = (int?)null,
                options,
                revealed = false,
                correct = options.SequenceEqual([0, 2]),
                answer = 0,
                answers = new[] { 0, 2 },
                explanation = "Licht und Wasser.",
                responseTimeMs = 1000,
                answeredAt = DateTime.UtcNow,
            });
        });
    }

    // A new topic's unit (#358): the standard summary at once, then two check questions (right are "In den Thylakoiden"
    // and "Wahr") or, without a pool, none. Each check-questions call and each answer lands in its list.
    public static async Task AnswerNewTopicUnitAsync(IPage page, bool pool, List<string> started, List<string> sent)
    {
        Guid single = Guid.Parse("2b3c4d5e-6f7a-4b8c-9d0e-1f2a3b4c5d01"), trueFalse = Guid.Parse("2b3c4d5e-6f7a-4b8c-9d0e-1f2a3b4c5d02");
        static object Question(Guid id, string type, string text, string[] options) =>
            new { id, topicId = TopicId, questionId = Guid.NewGuid(), type, text, options, difficulty = 1 };

        await AnswerAsync(page, documents: [new[] { Document("Ready") }], topics: [Topics]);
        await page.RouteAsync("**/api/content/topics/*/summaries/standard", route => FulfillAsync(route, new
        {
            topicId = TopicId,
            length = "standard",
            status = "ready",
            text = "Die Photosynthese wandelt Licht in chemische Energie um.\n\nSie läuft in den Chloroplasten ab.",
            failureCode = (string?)null,
            aiGenerated = true,
            createdAt = new DateTime(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc),
            sources = Array.Empty<object>(),
        }));
        await page.RouteAsync("**/api/assessment/check-questions", route =>
        {
            started.Add(route.Request.PostData ?? "");
            return FulfillAsync(route, pool
                ? new
                {
                    topicId = TopicId,
                    status = "ready",
                    questions = new[]
                    {
                        Question(single, "singleChoice", "Wo findet die Lichtreaktion statt?", ["Im Zellkern", "In den Thylakoiden"]),
                        Question(trueFalse, "trueFalse", "Die Lichtreaktion braucht Licht.", ["Wahr", "Falsch"]),
                    },
                }
                : new { topicId = TopicId, status = "notReady", questions = Array.Empty<object>() });
        });
        await page.RouteAsync("**/api/assessment/attempts/*/answer", route =>
        {
            sent.Add(route.Request.PostData ?? "");
            var id = Guid.Parse(route.Request.Url.Split('/')[^2]);
            var chosen = JsonDocument.Parse(route.Request.PostData!).RootElement.GetProperty("option").GetInt32();
            var right = id == single ? 1 : 0;
            return FulfillAsync(route, new
            {
                id,
                topicId = TopicId,
                questionId = Guid.NewGuid(),
                option = chosen,
                revealed = false,
                correct = chosen == right,
                answer = right,
                answers = new[] { right },
                explanation = "So steht es im Skript.",
                responseTimeMs = 1000,
                answeredAt = DateTime.UtcNow,
            });
        });
    }

    // A block's quiz with one question of each type (#357). Right are "In den Thylakoiden", "Licht" with "Wasser" and
    // "Wahr". Each answer is graded from what was sent to its attempt, and lands in sent.
    public static async Task AnswerBlockQuizAsync(IPage page, List<string> sent)
    {
        Guid single = Guid.Parse("1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c01"), several = Guid.Parse("1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c02"),
            trueFalse = Guid.Parse("1a2b3c4d-5e6f-4a7b-8c9d-0e1f2a3b4c03");
        static object Question(Guid id, string type, string text, string[] options) => new
        {
            id,
            topicId = TopicId,
            questionId = Guid.NewGuid(),
            type,
            text,
            options,
            difficulty = 1,
            answered = false,
            correct = (bool?)null,
        };

        await AnswerAsync(page, documents: [new[] { Document("Ready") }], topics: [Topics]);
        await page.RouteAsync("**/api/assessment/quizzes", route => FulfillAsync(route, new
        {
            id = Guid.NewGuid(),
            blockId = BlockId,
            topicId = TopicId,
            questions = new[]
            {
                Question(single, "singleChoice", "Wo findet die Lichtreaktion statt?", ["Im Zellkern", "In den Thylakoiden"]),
                Question(several, "multipleChoice", "Was braucht die Photosynthese?", ["Licht", "Sauerstoff", "Wasser"]),
                Question(trueFalse, "trueFalse", "Die Lichtreaktion braucht Licht.", ["Wahr", "Falsch"]),
            },
            poolTooSmall = false,
        }));
        await page.RouteAsync("**/api/assessment/attempts/*/answer", route =>
        {
            sent.Add(route.Request.PostData ?? "");
            var id = Guid.Parse(route.Request.Url.Split('/')[^2]);
            var body = JsonDocument.Parse(route.Request.PostData!).RootElement;
            int[] chosen = body.TryGetProperty("options", out var options)
                ? [.. options.EnumerateArray().Select(option => option.GetInt32())]
                : [body.GetProperty("option").GetInt32()];
            int[] right = id == single ? [1] : id == several ? [0, 2] : [0];
            return FulfillAsync(route, new
            {
                id,
                topicId = TopicId,
                questionId = Guid.NewGuid(),
                option = id == several ? (int?)null : chosen[0],
                options = id == several ? chosen : null,
                revealed = false,
                correct = chosen.SequenceEqual(right),
                answer = right[0],
                answers = right,
                explanation = "So steht es im Skript.",
                responseTimeMs = 1000,
                answeredAt = DateTime.UtcNow,
            });
        });
    }

    public static readonly Guid BlockId = Guid.Parse("2e3f4a5b-6c7d-4e8f-9a0b-1c2d3e4f5a62");

    public static readonly Guid ReviewBlockId = Guid.Parse("2e3f4a5b-6c7d-4e8f-9a0b-1c2d3e4f5a61");

    public static readonly Guid LongWordBlockId = Guid.Parse("2e3f4a5b-6c7d-4e8f-9a0b-1c2d3e4f5a63");

    public static readonly Guid LightReactionId = Guid.Parse("6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

    public static readonly Guid LongWordTopicId = Guid.Parse("7b2c3d4e-5f6a-4b7c-9d8e-0f1a2b3c4d5e");

    // #409: the block Planning makes up for a bonus review, none of the plan's
    public static readonly Guid BonusBlockId = Guid.Parse("2e3f4a5b-6c7d-4e8f-9a0b-1c2d3e4f5a64");

    public static readonly Guid SessionId = Guid.Parse("3a4b5c6d-7e8f-4a9b-8c0d-1e2f3a4b5c63");

    // #396: Lichtreaktion is a new topic with unit and two-question quiz, others go straight to quiz
    // checks: what each check-questions call did, none, made or same
    public static async Task AnswerSessionAsync(
        IPage page, List<string> calls, List<int> sizes, List<string>? checks = null, bool twoChecks = false, bool withReview = false,
        int? cards = 0, bool withoutQuestions = false)
    {
        Guid check = Guid.Parse("4c5d6e7f-8a9b-4c0d-8e1f-2a3b4c5d6e01"), secondCheck = Guid.Parse("4c5d6e7f-8a9b-4c0d-8e1f-2a3b4c5d6e04"),
            first = Guid.Parse("4c5d6e7f-8a9b-4c0d-8e1f-2a3b4c5d6e02"),
            second = Guid.Parse("4c5d6e7f-8a9b-4c0d-8e1f-2a3b4c5d6e03"), repeated = Guid.Parse("4c5d6e7f-8a9b-4c0d-8e1f-2a3b4c5d6e05");
        var right = new Dictionary<Guid, int> { [check] = 1, [secondCheck] = 0, [first] = 0, [second] = 0, [repeated] = 0 };
        var graded = new List<bool>();
        var checkGrades = new Dictionary<Guid, bool>();
        var checksMade = false;
        var block = Guid.Empty;
        var bonus = false;
        var current = 0;
        var outcome = "running";
        var review = new { kind = "review", empty = !withReview, questions = (int?)null };
        var unit = new { kind = "introductionUnit", empty = false, questions = (int?)null };
        var quiz = new { kind = "quiz", empty = false, questions = (int?)2 };
        var missing = new List<string> { "decayed" };

        object Session()
        {
            lock (calls)
            {
                var learn = block == BlockId;
                return new
                {
                    id = SessionId,
                    blockId = block,
                    topicId = learn ? LightReactionId : TopicId,
                    kind = learn ? "learn" : "review",
                    steps = learn ? new[] { review, unit, quiz } : [review, quiz],
                    currentStep = current,
                    outcome,
                    existing = false,
                    bonus,
                    review = withReview
                        ? new
                        {
                            cards = new { limit = 2, topicIds = new[] { TopicId }, sessionIds = new[] { SessionId } },
                            questionIds = new[] { repeated },
                            refresh = Array.Empty<object>(),
                            missing = missing.ToArray(),
                        }
                        : null,
                };
            }
        }

        Task Call(IRoute route, string call, Action change, int status = 200)
        {
            lock (calls)
            {
                calls.Add(call);
                change();
            }

            return FulfillAsync(route, Session(), status);
        }

        static object Question(Guid id, string type, string text, string[] options, bool? correct = null) => new
        {
            id,
            topicId = LightReactionId,
            questionId = Guid.NewGuid(),
            type,
            text,
            options,
            difficulty = 1,
            answered = correct is not null,
            correct,
        };

        await page.RouteAsync("**/api/planning/sessions", route =>
            Call(route, "start", () => block = JsonDocument.Parse(route.Request.PostData!).RootElement.GetProperty("blockId").GetGuid(), 201));
        await page.RouteAsync("**/api/planning/sessions/bonus", route => Call(route, "bonus", () => (block, bonus) = (BonusBlockId, true), 201));
        await page.RouteAsync("**/api/planning/sessions/*/advance", route =>
        {
            var step = JsonDocument.Parse(route.Request.PostData!).RootElement.GetProperty("step").GetInt32();
            return Call(route, $"advance {step}", () => current = Math.Max(current, step));
        });
        await page.RouteAsync("**/api/planning/sessions/*/review", route => Call(route, "review", missing.Clear));
        await page.RouteAsync("**/api/assessment/quizzes/review", route =>
        {
            lock (calls)
            {
                calls.Add("review quiz");
            }

            return FulfillAsync(route, new
            {
                id = Guid.NewGuid(),
                blockId = block,
                questions = new[] { Question(repeated, "singleChoice", "Wo sitzt das Chlorophyll?", ["In der Thylakoidmembran", LongWord]) },
            });
        });
        await page.RouteAsync("**/api/planning/sessions/*/complete", route => Call(route, "complete", () => outcome = "completed"));
        await page.RouteAsync("**/api/planning/sessions/*/abort", route => Call(route, "abort", () => outcome = "aborted"));
        await page.RouteAsync("**/api/planning/sessions/*/activity", route => route.FulfillAsync(new() { Status = 204 }));
        await page.RouteAsync("**/api/planning/sessions/*/result", route =>
        {
            lock (calls)
            {
                return FulfillAsync(route, new
                {
                    sessionId = SessionId,
                    outcome,
                    answered = graded.Count,
                    correct = graded.Count(correct => correct),
                    wrong = graded.Count(correct => !correct),
                    complete = true,
                    masteryAvailable = true,
                    topics = new[] { new { topicId = LightReactionId, before = (object?)null, after = new { mastery = 40, state = "building" } } },
                    dailyGoal = "open",
                    nextStep = new { kind = "block", blockId = LongWordBlockId, topicId = LongWordTopicId, blockKind = "learn", minutes = 15 },
                    topicRemoved = false,
                    bonus,
                    cards,
                });
            }
        });
        await page.RouteAsync("**/api/content/topics/*/summaries/standard", route => FulfillAsync(route, new
        {
            topicId = LightReactionId,
            length = "standard",
            status = "ready",
            text = "Die Lichtreaktion wandelt Licht in chemische Energie um.\n\nSie läuft an den Thylakoiden ab.",
            failureCode = (string?)null,
            aiGenerated = true,
            createdAt = new DateTime(2026, 11, 15, 9, 0, 0, DateTimeKind.Utc),
            sources = Array.Empty<object>(),
        }));
        await page.RouteAsync("**/api/assessment/check-questions", route =>
        {
            var startedOnly = JsonDocument.Parse(route.Request.PostData!).RootElement.TryGetProperty("startedOnly", out var only) && only.GetBoolean();
            lock (calls)
            {
                checks?.Add(checksMade ? "same" : startedOnly ? "none" : "made");
                checksMade |= !startedOnly;
                bool? Grade(Guid id) => checkGrades.TryGetValue(id, out var correct) ? correct : null;
                object[] questions =
                [
                    Question(check, "singleChoice", "Wo findet die Lichtreaktion statt?", ["Im Zellkern", "In den Thylakoiden"], Grade(check)),
                    Question(secondCheck, "trueFalse", "Die Lichtreaktion braucht Wasser.", ["Wahr", "Falsch"], Grade(secondCheck)),
                ];
                return FulfillAsync(route, new
                {
                    topicId = LightReactionId,
                    status = checksMade ? "ready" : "notStarted",
                    questions = checksMade ? questions[..(twoChecks ? 2 : 1)] : [],
                });
            }
        });
        await page.RouteAsync("**/api/assessment/quizzes", route =>
        {
            lock (calls)
            {
                sizes.Add(JsonDocument.Parse(route.Request.PostData!).RootElement.GetProperty("size").GetInt32());
            }

            if (withoutQuestions)
            {
                return route.FulfillAsync(new()
                {
                    Status = 409,
                    ContentType = "application/problem+json",
                    Body = """{"status":409,"title":"Zu diesem Thema gibt es noch keine Fragen."}""",
                });
            }

            return FulfillAsync(route, new
            {
                id = Guid.NewGuid(),
                blockId = block,
                topicId = LightReactionId,
                questions = new[]
                {
                    Question(first, "trueFalse", "Die Lichtreaktion braucht Licht.", ["Wahr", "Falsch"]),
                    Question(second, "singleChoice", "Wo läuft die Photosynthese ab?", ["In den Chloroplasten", "In den Mitochondrien"]),
                },
                poolTooSmall = false,
            });
        });
        await page.RouteAsync("**/api/assessment/attempts/*/answer", route =>
        {
            var id = Guid.Parse(route.Request.Url.Split('/')[^2]);
            var chosen = JsonDocument.Parse(route.Request.PostData!).RootElement.GetProperty("option").GetInt32();
            lock (calls)
            {
                graded.Add(chosen == right[id]);
                checkGrades[id] = chosen == right[id];
            }

            return FulfillAsync(route, new
            {
                id,
                topicId = LightReactionId,
                questionId = Guid.NewGuid(),
                option = chosen,
                revealed = false,
                correct = chosen == right[id],
                answer = right[id],
                answers = new[] { right[id] },
                explanation = "So steht es im Skript.",
                responseTimeMs = 1000,
                answeredAt = DateTime.UtcNow,
            });
        });
    }

    // Planning's learning goals: none yet, and a new one comes back as it was sent. What was sent lands in the list.
    public static async Task AnswerGoalsAsync(IPage page, List<string> created)
    {
        var listed = new List<object>();
        var byId = new Dictionary<string, object>();
        await page.RouteAsync("**/api/planning/learning-goals/*", route =>
            byId.TryGetValue(route.Request.Url[^36..], out var goal) ? FulfillAsync(route, goal) : route.FallbackAsync());
        await page.RouteAsync("**/api/planning/learning-goals", route =>
        {
            if (route.Request.Method != "POST")
            {
                return FulfillAsync(route, listed.ToArray());
            }

            created.Add(route.Request.PostData ?? "");
            using var sent = JsonDocument.Parse(route.Request.PostData ?? "{}");
            var goal = sent.RootElement;
            var saved = new
            {
                id = Guid.NewGuid(),
                kind = goal.GetProperty("kind").GetString(),
                name = goal.GetProperty("name").GetString(),
                examType = goal.GetProperty("examType").GetString(),
                examDate = goal.GetProperty("examDate").GetString(),
                level = goal.GetProperty("level").GetString(),
                outputLanguage = goal.GetProperty("outputLanguage").GetString(),
                goal = goal.GetProperty("goal").GetString(),
                createdAt = DateTime.UnixEpoch,
                inPlan = listed.Count == 0,
            };
            listed.Add(saved);
            byId[saved.id.ToString()] = saved;
            return FulfillAsync(route, saved, 201);
        });
    }

    // The overview's list: an exam goal the plan follows, with a name that is one long word, and a free one next to it.
    public static readonly object[] Goals =
    [
        new
        {
            id = GoalId, kind = "ExamPreparation", name = $"Biologie-Klausur {LongWord}", examType = "Klausur",
            examDate = "2027-03-01", level = "UpperSecondary", outputLanguage = "de", goal = (string?)null,
            createdAt = DateTime.UnixEpoch, inPlan = true,
        },
        new
        {
            id = OtherGoalId, kind = "FreeLearning", name = "C# lernen", examType = (string?)null, examDate = (string?)null,
            level = (string?)null, outputLanguage = "en", goal = (string?)null, createdAt = DateTime.UnixEpoch, inPlan = false,
        },
    ];

    // One goal to change (#517), what was sent lands in the list.
    public static Task AnswerGoalAsync(IPage page, List<string> changed)
    {
        var goal = JsonSerializer.SerializeToNode(Goals[0])!.AsObject();
        return page.RouteAsync("**/api/planning/learning-goals/*", route =>
        {
            if (route.Request.Method == "PUT")
            {
                changed.Add(route.Request.PostData ?? "");
                foreach (var (field, value) in JsonNode.Parse(route.Request.PostData ?? "{}")!.AsObject())
                {
                    goal[field] = value?.DeepClone();
                }

                goal["updatedAt"] = new DateTime(2026, 12, 23, 8, 0, changed.Count, DateTimeKind.Utc);
            }

            return FulfillAsync(route, goal);
        });
    }

    public static Task AnswerGoalListAsync(IPage page, object[] goals) =>
        page.RouteAsync("**/api/planning/learning-goals", route => FulfillAsync(route, goals));

    // Knowledge for topics entered by hand: a new one is created, the list shows what was created. What was sent lands
    // in the list.
    public static Task AnswerEnteredTopicsAsync(IPage page, List<string> added) =>
        page.RouteAsync("**/api/knowledge/topics", route =>
        {
            if (route.Request.Method == "POST")
            {
                lock (added)
                {
                    added.Add(route.Request.PostData ?? "");
                }

                return FulfillAsync(route, new { id = Guid.NewGuid() }, 201);
            }

            string[] sent;
            lock (added)
            {
                sent = [.. added];
            }

            return FulfillAsync(route, sent.Select((body, position) =>
            {
                using var topic = JsonDocument.Parse(body);
                return new
                {
                    id = Guid.NewGuid(),
                    learningGoalId = topic.RootElement.GetProperty("learningGoalId").GetGuid(),
                    name = topic.RootElement.GetProperty("name").GetString(),
                    documentId = (Guid?)null,
                    position,
                    subtopics = Array.Empty<object>(),
                };
            }).ToArray());
        });

    // #285: Content restarts a failed document and answers with it, asked ids land in the list
    public static Task AnswerRetryAsync(IPage page, object started, List<string> retried) =>
        page.RouteAsync("**/api/content/documents/*/retry", route =>
        {
            retried.Add(route.Request.Url.Split('/')[^2]);
            return FulfillAsync(route, started, 202);
        });

    private static Task FulfillAsync(IRoute route, object body, int status = 200) =>
        route.FulfillAsync(new RouteFulfillOptions
        {
            Status = status,
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
        });
}