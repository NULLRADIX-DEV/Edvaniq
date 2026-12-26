using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #459: the review as the first step of a session, cards before questions
public sealed class ReviewStepTests : BunitContext
{
    private static readonly Guid Topic = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
    private static readonly Guid OtherTopic = Guid.NewGuid();
    private static readonly Guid Block = Guid.Parse("2e3f4a5b-6c7d-4e8f-9a0b-1c2d3e4f5a62");
    private static readonly Guid Session = Guid.Parse("3a4b5c6d-7e8f-4a9b-8c0d-1e2f3a4b5c63");
    private static readonly Guid Mistake = Guid.NewGuid();

    private static readonly CardInfo FirstCard = Card("Wo läuft die Lichtreaktion ab?", "In der Thylakoidmembran.");
    private static readonly CardInfo SecondCard = Card("Was entsteht im Calvin-Zyklus?", "Zucker.");
    private static readonly BlockQuizQuestion FirstQuestion = Question("Was ist ein Enzym?");
    private static readonly BlockQuizQuestion SecondQuestion = Question("Was ist ein Substrat?");

    private static readonly SessionStep Step = new(SessionStepKind.Review, Empty: false, null);
    private static readonly SessionStep Unit = new(SessionStepKind.IntroductionUnit, Empty: false, null);
    private static readonly SessionStep Quiz = new(SessionStepKind.Quiz, Empty: false, 5);

    private static readonly SessionReview Both = new(new ReviewCards(2, [Topic], [Session]), [Mistake], [new ReviewRefresh(OtherTopic, 2)], false, false);
    private static readonly SessionReview OnlyCards = Both with { QuestionIds = [], Refresh = [] };
    private static readonly SessionReview OnlyQuestions = Both with { Cards = null };

    private static string StartCall => $"start {Block:D}";

    private readonly FakeCards cards = new();
    private readonly FakeBlockQuiz quizzes = new();
    private readonly FakeQuiz answers = new();

    public ReviewStepTests()
    {
        Services.AddQuietAnswerSync();
        Services.AddSingleton<TimeProvider>(new ManualTime());
        Services.AddSingleton(new RetryTiming(TimeSpan.FromHours(1), TimeSpan.FromHours(1), TimeSpan.Zero, TimeSpan.FromHours(1)));
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial().Topics(new TopicInfo(Topic, "Photosynthese", [])));
        Services.AddSingleton<ITopicDirectory>(new FakeTopicDirectory());
        Services.AddSingleton<ISources>(new FakeSources());
        Services.AddSingleton<ICards>(cards);
        Services.AddSingleton<IBlockQuiz>(quizzes);
        Services.AddSingleton<IQuiz>(answers);
        Services.AddSingleton<ICheckQuestions>(new FakeCheckQuestions().Start(new CheckQuestions(Topic, false, [])));
        Services.AddSingleton<ITopicSummaries>(new FakeTopicSummaries().OnRequest(
            new TopicSummary(Topic, SummaryLength.Standard, SummaryStatus.Ready, "Standardtext.", null, true, [])));
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // AC: the review comes first, then unit and quiz. Every rating names the session.
    [Fact]
    public void CardsThenQuestions_ComeBeforeTheNewTopic()
    {
        cards.Today(0, FirstCard, SecondCard);
        quizzes.Review(QuizOf(FirstQuestion, SecondQuestion));
        answers.Answer(Graded(FirstQuestion, correct: true)).Answer(Graded(SecondQuestion, correct: false));
        var sessions = SessionWith(Both, Unit, Quiz);
        var view = Open(sessions);

        Assert.Equal([StartCall], sessions.Calls);
        Assert.Equal("Schritt 1 von 4: Wiederholung", view.Find("#runner-heading").TextContent);
        Assert.Equal(["Wiederholung", "Neues Thema", "Quiz", "Abschluss"], view.FindAll(".runner-steps li").Select(item => item.TextContent));
        Assert.Equal([Both.Cards!], cards.ListedForReview);
        Assert.Equal("Noch 2 Karten", view.Find(".card-left").TextContent);
        Assert.Empty(quizzes.ReviewsOpened);
        Assert.Empty(Focused());
        Assert.Empty(view.FindAll(".review-missing"));

        Rate(view, "Good");
        Assert.Equal(ReferenceId(view.Find("#card-front-heading")), Focused()[^1]);
        Rate(view, "Easy");

        Assert.Equal(
            [(FirstCard.Id, CardRating.Good, (Guid?)Session), (SecondCard.Id, CardRating.Easy, Session)],
            cards.Reviewed.Select(review => (review.CardId, review.Rating, review.SessionId)));
        Assert.Equal([(Block, Both.QuestionIds, Both.Refresh)], quizzes.ReviewsOpened);
        Assert.Contains("Was ist ein Enzym?", view.Find("legend").TextContent, StringComparison.Ordinal);
        Assert.Equal(ReferenceId(view.Find("legend")), Focused()[^1]);

        Answer(view);
        Answer(view);

        Assert.Equal([FirstQuestion.Id, SecondQuestion.Id], answers.Answered.Select(answer => answer.AttemptId));
        Assert.Equal("Wiederholung geschafft.", view.Find("#review-done-heading").TextContent);
        Assert.Equal("Du hast 2 Karten gelernt.", view.Find(".review-cards").TextContent);
        Assert.Equal("1 von 2 Fragen richtig.", view.Find(".review-tally").TextContent);
        Assert.Equal(ReferenceId(view.Find("#review-done-heading")), Focused()[^1]);
        AssertMainAction(view, FeedbackTexts.Runner.ToNext);
        Assert.Equal([StartCall], sessions.Calls);

        view.Find(".runner-go-on").Click();

        Assert.Equal([StartCall, "advance 1"], sessions.Calls);
        Assert.Equal("Schritt 2 von 4: Neues Thema", view.Find("#runner-heading").TextContent);
        Assert.Empty(quizzes.Opened);
    }

    // A review question belongs to its own topic, not to the one of the session
    [Fact]
    public void Question_ShowsTheProgressOfItsOwnTopic()
    {
        quizzes.Review(QuizOf(FirstQuestion));
        answers.Answer(Graded(FirstQuestion, correct: true));
        var view = Open(SessionWith(OnlyQuestions, Quiz));

        view.Find("#option-0").Change("0");
        view.Find("form").Submit();

        Assert.Equal(OtherTopic, view.FindComponent<AnswerProgress>().Instance.TopicId);
        Assert.Empty(cards.ListedForReview);
    }

    // AC: started again it goes on with the rest, answers from before count
    [Fact]
    public void Rest_GoesOnWithTheOpenQuestion()
    {
        quizzes.Review(QuizOf(FirstQuestion with { Answered = true, Correct = true }, SecondQuestion));
        answers.Answer(Graded(SecondQuestion, correct: true));
        var view = Open(SessionWith(Both, Quiz));

        Assert.Single(cards.ListedForReview);
        Assert.Contains("Was ist ein Substrat?", view.Find("legend").TextContent, StringComparison.Ordinal);
        Assert.Empty(Focused());

        Answer(view);

        Assert.Equal("2 von 2 Fragen richtig.", view.Find(".review-tally").TextContent);
        Assert.Empty(view.FindAll(".review-cards"));
    }

    [Fact]
    public void AllAnsweredBefore_ShowsTheResult()
    {
        quizzes.Review(QuizOf(FirstQuestion with { Answered = true, Correct = false }));
        var sessions = SessionWith(Both, Quiz);
        var view = Open(sessions);

        Assert.Equal("0 von 1 Fragen richtig.", view.Find(".review-tally").TextContent);
        AssertMainAction(view, FeedbackTexts.Runner.ToQuiz);
        Assert.Empty(Focused());
        Assert.Equal([StartCall], sessions.Calls);
    }

    // AC: nothing left moves on by itself, exactly once however often it renders
    [Fact]
    public void NothingLeft_MovesOnOnce()
    {
        var gate = new TaskCompletionSource();
        quizzes.Review(new CallOutcome<ReviewQuiz>(CallResult.NotReady)).Open(BlockQuizOf());
        var sessions = SessionWith(Both, Quiz);
        (sessions.Gate, sessions.GatedCall) = (gate, "advance");
        var view = Open(sessions);

        Assert.Equal([StartCall, "advance 1"], sessions.Calls);
        view.Render();
        view.Render(parameters => parameters.Add(p => p.BlockId, Block));
        view.FindComponent<ReviewStepView>().Render(parameters => parameters.Add(p => p.Review, Both with { QuestionIds = [.. Both.QuestionIds] }));

        Assert.Equal([StartCall, "advance 1"], sessions.Calls);
        Assert.Single(cards.ListedForReview);
        Assert.Single(quizzes.ReviewsOpened);
        Assert.Empty(view.FindAll(".runner-go-on"));

        gate.SetResult();
        view.WaitForAssertion(() => Assert.Equal("Schritt 2 von 3: Quiz", view.Find("#runner-heading").TextContent));
        view.Render();

        Assert.Equal([StartCall, "advance 1"], sessions.Calls);
    }

    // #445: a session just goes on, the hint about new cards belongs to learning cards
    [Fact]
    public void NewCardLimitReached_IsNoTopicHere()
    {
        cards.TodayAtTheLimit(5);
        quizzes.Open(BlockQuizOf());
        var sessions = SessionWith(OnlyCards, Quiz);
        var view = Open(sessions);

        Assert.Equal([StartCall, "advance 1"], sessions.Calls);
        Assert.Equal("Schritt 2 von 3: Quiz", view.Find("#runner-heading").TextContent);
        Assert.DoesNotContain(FeedbackTexts.LearnCards.OnlyNewHint, view.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(FeedbackTexts.LearnCards.ToPlan, view.Markup, StringComparison.Ordinal);
    }

    // A reload after that starts at the step Planning keeps
    [Fact]
    public void NothingLeft_ThenReloaded_StaysOnTheNextStep()
    {
        quizzes.Open(BlockQuizOf());
        var sessions = SessionWith(OnlyCards, Quiz);
        Open(sessions);

        var again = Render<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, Block));

        Assert.Equal([StartCall, "advance 1", StartCall], sessions.Calls);
        Assert.Equal("Schritt 2 von 3: Quiz", again.Find("#runner-heading").TextContent);
        Assert.Single(cards.ListedForReview);
    }

    [Fact]
    public void NothingLeft_StepFailed_OffersARetry()
    {
        quizzes.Open(BlockQuizOf());
        var sessions = SessionWith(OnlyCards, Quiz).Answer("advance", CallOutcome<SessionInfo>.Failed());
        var view = Open(sessions);

        Assert.Contains(FeedbackTexts.Runner.StepFailed, view.Find(".runner-status").TextContent, StringComparison.Ordinal);

        view.Find(".state-actions .button").Click();

        Assert.Equal([StartCall, "advance 1", "advance 1"], sessions.Calls);
        Assert.Equal("Schritt 2 von 3: Quiz", view.Find("#runner-heading").TextContent);
    }

    // AC: Flashcards away, the session goes on without the cards
    [Fact]
    public void CardsDown_OffersRetryFirst_AndTheWayWithoutThem()
    {
        cards.Today(CallOutcome<TodaysCards>.Failed()).Today(CallOutcome<TodaysCards>.Failed());
        quizzes.Review(QuizOf(FirstQuestion));
        var view = Open(SessionWith(Both, Quiz));

        var status = view.Find(".runner-content [role=status]").TextContent;
        Assert.Contains("Die Karten ließen sich gerade nicht laden.", status, StringComparison.Ordinal);
        Assert.Contains("Du kannst auch ohne Karten weitermachen. Sie bleiben fällig und kommen wieder.", status, StringComparison.Ordinal);
        AssertMainAction(view, "Erneut versuchen");

        view.Find(".state-actions .button").Click();
        Assert.Equal(2, cards.ListedForReview.Count);
        Assert.Empty(quizzes.ReviewsOpened);

        Assert.Equal("Ohne Karten weiter", view.Find(".review-skip").TextContent);
        view.Find(".review-skip").Click();

        Assert.Contains("Was ist ein Enzym?", view.Find("legend").TextContent, StringComparison.Ordinal);
        Assert.Equal(ReferenceId(view.Find("legend")), Focused()[^1]);
        Assert.Empty(view.FindAll(".connection-problem"));
    }

    [Fact]
    public void CardsBack_AfterARetry_AreLearned()
    {
        cards.Today(CallOutcome<TodaysCards>.Failed()).Today(0, FirstCard);
        var view = Open(SessionWith(OnlyCards, Quiz));

        view.Find(".state-actions .button").Click();

        Assert.Equal(ReferenceId(view.Find("#card-front-heading")), Focused()[^1]);
        Rate(view, "Good");
        Assert.Equal("Du hast 1 Karte gelernt.", view.Find(".review-cards").TextContent);
    }

    [Fact]
    public void OnlyCards_AndTheyAreDown_GoesOnWithTheQuiz()
    {
        cards.Today(CallOutcome<TodaysCards>.Failed());
        quizzes.Open(BlockQuizOf());
        var sessions = SessionWith(OnlyCards, Quiz);
        var view = Open(sessions);

        view.Find(".review-skip").Click();

        Assert.Equal([StartCall, "advance 1"], sessions.Calls);
        Assert.Equal(ReferenceId(view.Find("#runner-heading")), Focused()[^1]);
    }

    // Stored ratings stay when the next one fails, and a reload brings only what is left
    [Fact]
    public void RatingFails_WithoutCards_KeepsWhatWasRated_AlsoAfterAReload()
    {
        cards.Today(0, FirstCard, SecondCard).Review(CallOutcome<ReviewedCard>.Ok(new ReviewedCard(CardRating.Good, 2))).Review(CallOutcome<ReviewedCard>.Failed());
        quizzes.Review(QuizOf(FirstQuestion, SecondQuestion))
            .Review(QuizOf(FirstQuestion with { Answered = true, Correct = true }, SecondQuestion));
        answers.Answer(Graded(FirstQuestion, correct: true)).Answer(Graded(SecondQuestion, correct: true));
        var sessions = SessionWith(Both, Quiz);
        var view = Open(sessions);

        Rate(view, "Good");
        Assert.Empty(view.FindAll(".review-skip"));
        Rate(view, "Good");
        Assert.Contains("Deine Bewertung ist nicht angekommen.", view.Find("[role=alert]").TextContent, StringComparison.Ordinal);
        Assert.Contains("Was entsteht im Calvin-Zyklus?", view.Find(".card-question").TextContent, StringComparison.Ordinal);

        view.Find(".review-skip").Click();
        Answer(view);

        Assert.Equal([FirstCard.Id, SecondCard.Id], cards.Reviewed.Select(review => review.CardId));

        // Flashcards is back and knows the first one is rated
        cards.Today(0, SecondCard);
        var again = Render<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, Block));

        Assert.Equal([StartCall, StartCall], sessions.Calls);
        Assert.Equal("Noch 1 Karte", again.Find(".card-left").TextContent);
        Assert.Contains("Was entsteht im Calvin-Zyklus?", again.Find(".card-question").TextContent, StringComparison.Ordinal);
        Rate(again, "Good");
        Assert.Contains("Was ist ein Substrat?", again.Find("legend").TextContent, StringComparison.Ordinal);
        Answer(again);
        Assert.Equal("2 von 2 Fragen richtig.", again.Find(".review-tally").TextContent);

        // The first page counts what it stored itself
        Answer(view);
        Assert.Equal("Du hast 1 Karte gelernt.", view.Find(".review-cards").TextContent);
    }

    [Fact]
    public void QuestionsDown_TheCardsStillCount()
    {
        cards.Today(0, FirstCard);
        quizzes.Review(CallOutcome<ReviewQuiz>.Failed());
        var sessions = SessionWith(Both, Quiz);
        var view = Open(sessions);
        Rate(view, "Good");

        Assert.Contains("Die Fragen ließen sich gerade nicht laden.", view.Find(".runner-content [role=status]").TextContent, StringComparison.Ordinal);
        AssertMainAction(view, "Erneut versuchen");
        view.Find(".state-actions .button").Click();
        Assert.Equal(2, quizzes.ReviewsOpened.Count);

        Assert.Equal("Ohne Fragen weiter", view.Find(".review-skip").TextContent);
        view.Find(".review-skip").Click();

        Assert.Equal("Du hast 1 Karte gelernt.", view.Find(".review-cards").TextContent);
        Assert.Empty(view.FindAll(".review-tally"));
        Assert.Equal([StartCall], sessions.Calls);
        AssertMainAction(view, FeedbackTexts.Runner.ToQuiz);
    }

    // One question gone is no reason to end the session
    [Fact]
    public void QuestionGone_GoesOnWithTheOthers()
    {
        quizzes.Review(QuizOf(FirstQuestion, SecondQuestion)).Review(QuizOf(SecondQuestion));
        answers.Answer(new CallOutcome<GradedAnswer>(CallResult.NotFound)).Answer(Graded(SecondQuestion, correct: true));
        var sessions = SessionWith(OnlyQuestions, Quiz);
        var view = Open(sessions);

        view.Find("#option-0").Change("0");
        view.Find("form").Submit();

        Assert.Equal("Diese Frage gibt es nicht mehr.", view.Find(".review-question-gone p").TextContent);
        Assert.Contains("Was ist ein Substrat?", view.Find("legend").TextContent, StringComparison.Ordinal);
        Assert.Equal([StartCall], sessions.Calls);

        Answer(view);

        Assert.Empty(view.FindAll(".review-question-gone"));
        Assert.Equal("1 von 1 Fragen richtig.", view.Find(".review-tally").TextContent);
    }

    // A60: what Planning couldn't reach is named, the rest of the review is there
    [Theory]
    [InlineData(true, false, "Deine Karten sind gerade nicht erreichbar.", "Es geht ohne sie weiter. Sie bleiben fällig und kommen wieder.")]
    [InlineData(false, true, "Ein Teil deiner Fragen ist gerade nicht erreichbar.", "Es geht ohne sie weiter. Sie kommen ein anderes Mal.")]
    [InlineData(true, true, "Deine Karten und ein Teil deiner Fragen sind gerade nicht erreichbar.", "Es geht ohne sie weiter. Sie kommen ein anderes Mal.")]
    public void Missing_IsNamed_AndTheRestIsThere(bool noCards, bool noQuestions, string title, string hint)
    {
        quizzes.Review(QuizOf(FirstQuestion));
        var view = Open(SessionWith(OnlyQuestions with { CardsMissing = noCards, QuestionsMissing = noQuestions }, Quiz));

        var notice = view.Find("[role=status] .review-missing");
        Assert.Equal(title, notice.QuerySelector(".notice-title")!.TextContent);
        Assert.Contains(hint, notice.TextContent, StringComparison.Ordinal);
        Assert.NotNull(view.Find("legend"));
        AssertMainAction(view, "Antwort prüfen");
    }

    [Fact]
    public void Missing_AskedAgain_BringsTheCards()
    {
        var missing = OnlyQuestions with { CardsMissing = true };
        var sessions = SessionWith(missing, Quiz);
        sessions.Answer("review", CallOutcome<SessionInfo>.Failed())
            .Answer("review", CallOutcome<SessionInfo>.Ok(sessions.Session with { Existing = true, Review = missing with { QuestionIds = [.. missing.QuestionIds] } }))
            .Answer("review", CallOutcome<SessionInfo>.Ok(sessions.Session with { Existing = true, Review = Both }));
        quizzes.Review(QuizOf(FirstQuestion));
        cards.Today(0, FirstCard, SecondCard);
        var view = Open(sessions);

        for (var i = 0; i < 2; i++)
        {
            view.Find(".review-again button").Click();
            Assert.Contains("Das hat gerade noch nicht geklappt.", view.Find(".review-missing").TextContent, StringComparison.Ordinal);
            Assert.Single(quizzes.ReviewsOpened);
        }

        view.Find(".review-again button").Click();

        Assert.Equal([StartCall, "review", "review", "review"], sessions.Calls);
        Assert.Empty(view.FindAll(".review-missing"));
        Assert.Empty(view.FindAll(".review-again"));
        Assert.Equal("Noch 2 Karten", view.Find(".card-left").TextContent);
        Assert.Equal(ReferenceId(view.Find("#card-front-heading")), Focused()[^1]);
    }

    // Planning doesn't know what was rated, so asking again is only offered before
    [Fact]
    public void Missing_IsNotAskedAgain_OnceSomethingIsStored()
    {
        cards.Today(0, FirstCard, SecondCard);
        quizzes.Review(QuizOf(FirstQuestion));
        var view = Open(SessionWith(Both with { QuestionsMissing = true }, Quiz));
        Assert.Single(view.FindAll(".review-again"));

        Rate(view, "Good");

        Assert.Empty(view.FindAll(".review-again"));
        Assert.Single(view.FindAll(".review-missing"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Missing_IsNotAskedAgain_WhenBegunBefore(bool withCards)
    {
        cards.Today(0, FirstCard);
        quizzes.Review(QuizOf(FirstQuestion with { Answered = true, Correct = true }, SecondQuestion));
        var view = Open(SessionWith((withCards ? Both : OnlyQuestions) with { QuestionsMissing = true }, Quiz));

        Assert.Single(view.FindAll(".review-missing"));
        Assert.Empty(view.FindAll(".review-again"));
    }

    // Assessment has fixed the set by then, asking again would change nothing
    [Fact]
    public void MissingQuestions_AreNotAskedAgain_OnceTheOthersAreOpen()
    {
        quizzes.Review(QuizOf(FirstQuestion));
        var view = Open(SessionWith(OnlyQuestions with { QuestionsMissing = true }, Quiz));

        Assert.Single(view.FindAll(".review-missing"));
        Assert.Empty(view.FindAll(".review-again"));
    }

    // Moved on in another tab meanwhile
    [Fact]
    public void Missing_AskedAgain_TooLate_FollowsTheSession()
    {
        var sessions = SessionWith(OnlyQuestions with { CardsMissing = true }, Quiz);
        sessions.Answer("review", new CallOutcome<SessionInfo>(CallResult.Rejected))
            .Answer("get", CallOutcome<SessionInfo>.Ok(sessions.Session with { CurrentStep = 1 }));
        quizzes.Review(QuizOf(FirstQuestion)).Open(BlockQuizOf());
        var view = Open(sessions);

        view.Find(".review-again button").Click();

        Assert.Equal([StartCall, "review", "get"], sessions.Calls);
        Assert.Equal("Schritt 2 von 3: Quiz", view.Find("#runner-heading").TextContent);
        Assert.Single(view.FindAll(".runner-moved-on"));
    }

    // Left out for want of an answer: the hint waits on the next step until the user goes on
    [Fact]
    public void EmptyBecauseMissing_IsLeftOut_WithTheHint()
    {
        quizzes.Open(BlockQuizOf());
        var review = new SessionReview(null, [], [], CardsMissing: true, QuestionsMissing: false);
        var sessions = new FakeSessions(FakeSessions.Of(Step with { Empty = true }, Quiz) with { Review = review });
        var view = Open(sessions);

        Assert.Equal([StartCall, "advance 1"], sessions.Calls);
        Assert.Equal("Schritt 1 von 2: Quiz", view.Find("#runner-heading").TextContent);
        Assert.Contains("Deine Karten sind gerade nicht erreichbar.", view.Find(".runner-status .review-missing").TextContent, StringComparison.Ordinal);
        Assert.Empty(view.FindAll(".review-again"));
    }

    [Fact]
    public void Empty_IsLeftOut_WithoutAHint()
    {
        quizzes.Open(BlockQuizOf());
        var sessions = new FakeSessions(FakeSessions.Of(Step with { Empty = true }, Quiz) with { Review = new SessionReview(null, [], [], false, false) });
        var view = Open(sessions);

        Assert.Equal([StartCall, "advance 1"], sessions.Calls);
        Assert.Empty(view.FindAll(".review-missing"));
        Assert.Empty(cards.ListedForReview);
    }

    // The shell leads to the login, nothing here claims a lost connection
    // #523: the goal ends in the middle of the cards, what was rated and answered stays
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GoalEndedDuringTheReview_LeadsHome(bool deleted)
    {
        cards.Today(0, FirstCard);
        quizzes.Review(QuizOf(FirstQuestion));
        answers.Answer(Graded(FirstQuestion, correct: true));
        var sessions = SessionWith(Both, Quiz);
        var view = Open(sessions);
        sessions.Answer("advance", new(deleted ? CallResult.NotFound : CallResult.Rejected)).Answer("get", GoalEnded(sessions, deleted));

        Rate(view, "Good");
        Answer(view);
        view.Find(".runner-go-on").Click();

        Assert.Equal((1, 1), (cards.Reviewed.Count, answers.Answered.Count));
        AssertHome(deleted);
        Assert.Equal([StartCall, "advance 1", "get"], sessions.Calls);
    }

    // #523: with the goal its questions are gone, so the review has no button left to press
    [Fact]
    public void GoalDeletedDuringTheReview_NothingLeft_LeadsHome()
    {
        cards.Today(0);
        quizzes.Review(new CallOutcome<ReviewQuiz>(CallResult.NotReady));
        var sessions = SessionWith(Both, Quiz);
        sessions.Answer("advance", new(CallResult.NotFound)).Answer("get", GoalEnded(sessions, deleted: true));

        Open(sessions);

        AssertHome(deleted: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GoalEnded_AskedAgainForWhatIsMissing_LeadsHome(bool deleted)
    {
        quizzes.Review(QuizOf(FirstQuestion));
        var sessions = SessionWith(OnlyQuestions with { CardsMissing = true }, Quiz);
        sessions.Answer("review", new(deleted ? CallResult.NotFound : CallResult.Rejected)).Answer("get", GoalEnded(sessions, deleted));
        var view = Open(sessions);

        view.Find(".review-again button").Click();

        AssertHome(deleted);
    }

    [Fact]
    public void SignedOut_ShowsNoFailure()
    {
        cards.Today(new CallOutcome<TodaysCards>(CallResult.SignedOut));
        var sessions = SessionWith(Both, Quiz);
        var view = Open(sessions);

        Assert.Empty(view.FindAll(".connection-problem"));
        Assert.Empty(view.FindAll(".review-skip"));
        Assert.Equal([StartCall], sessions.Calls);
    }

    private IRenderedComponent<SessionRunnerView> Open(FakeSessions sessions)
    {
        Services.AddSingleton<ISessions>(sessions);
        return Render<SessionRunnerView>(parameters => parameters.Add(p => p.BlockId, Block));
    }

    private static FakeSessions SessionWith(SessionReview review, params SessionStep[] steps) =>
        new(FakeSessions.Of([Step, .. steps]) with { Review = review });

    private static CallOutcome<SessionInfo> GoalEnded(FakeSessions sessions, bool deleted) => deleted
        ? new(CallResult.NotFound)
        : CallOutcome<SessionInfo>.Ok(sessions.Session with { Outcome = SessionOutcome.Aborted, GoalCompleted = true });

    private void AssertHome(bool deleted)
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        Assert.Equal(navigation.BaseUri + (deleted ? SessionEndedNote.GoalDeletedPath : SessionEndedNote.GoalCompletedPath), navigation.Uri);
    }

    private static void Rate(IRenderedComponent<SessionRunnerView> view, string rating)
    {
        view.Find(".card-reveal").Click();
        view.Find($".card-rate[data-rating={rating}]").Click();
    }

    private static void Answer(IRenderedComponent<SessionRunnerView> view)
    {
        view.Find("#option-0").Change("0");
        view.Find("form").Submit();
        view.Find(".quiz-feedback ~ .quiz-actions button").Click();
    }

    // One filled button per state, every other way out is a quiet one
    private static void AssertMainAction(IRenderedComponent<SessionRunnerView> view, string text) =>
        Assert.Equal(text, Assert.Single(view.FindAll(".runner-content .button")).TextContent.Trim());

    private static CardInfo Card(string front, string back) =>
        new(Guid.NewGuid(), Topic, CardText.Markdown(front), CardText.Markdown(back), CardOrigins.Generated);

    private static BlockQuizQuestion Question(string text) =>
        new(Guid.NewGuid(), OtherTopic, Guid.NewGuid(), text, ["Ja", "Nein"], 1, false, null, QuestionTypes.SingleChoice);

    private static CallOutcome<ReviewQuiz> QuizOf(params BlockQuizQuestion[] questions) =>
        CallOutcome<ReviewQuiz>.Ok(new ReviewQuiz(Guid.NewGuid(), Block, questions));

    private static BlockQuiz BlockQuizOf() => new(Guid.NewGuid(), Block, Topic, [Question("Was macht Licht?")], false);

    private static GradedAnswer Graded(BlockQuizQuestion question, bool correct) =>
        new(question.Id, 0, correct, correct ? 0 : 1, "Darum.", 1000);

    private List<string> Focused() =>
        [.. JSInterop.Invocations
            .Where(invocation => invocation.Identifier.EndsWith("focus", StringComparison.Ordinal))
            .Select(invocation => Assert.IsType<ElementReference>(invocation.Arguments[0]).Id)];

    private static string ReferenceId(AngleSharp.Dom.IElement element) => element.Attributes
        .Single(attribute => attribute.Name.Equals("blazor:elementReference", StringComparison.OrdinalIgnoreCase)).Value;
}