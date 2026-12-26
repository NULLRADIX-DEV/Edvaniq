using Bunit;
using Bunit.TestDoubles;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;
using Edvaniq.Client.UI.Shell;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #494: visitors get the start page on "/", everyone signed in gets Home
public sealed class StartPageTests : BunitContext
{
    private readonly BunitAuthorizationContext authorization;

    public StartPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        authorization = AddAuthorization();
    }

    // Prerendered or running, the visitor sees the same.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Visitor_SeesTheBenefit(bool interactive)
    {
        var page = RenderHome(interactive);

        Assert.Equal(FeedbackTexts.Start.Heading, Assert.Single(page.FindAll("h1")).TextContent);
        Assert.Contains(FeedbackTexts.Start.Intro, page.Markup);
        Assert.Equal(
            [FeedbackTexts.Start.StepMaterial, FeedbackTexts.Start.StepTopics, FeedbackTexts.Start.StepPlan, FeedbackTexts.Start.StepProgress],
            page.FindAll(".start-steps li").Select(step => step.TextContent));
        Assert.Equal($"{FeedbackTexts.Sources.MayErr} {FeedbackTexts.Start.CheckAi}", page.Find(".start-ai").TextContent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Visitor_FindsRegistrationAndLogin_AndReadsAboutTheInviteCode(bool interactive)
    {
        var page = RenderHome(interactive);

        Assert.Equal(
            [("Registrieren", "registrieren"), ("Anmelden", "login")],
            page.FindAll(".start-access a").Select(link => (link.TextContent, link.GetAttribute("href")!)));
        Assert.Contains("Einladungscode", FeedbackTexts.Start.Invite);
        Assert.Contains(FeedbackTexts.Start.Invite, page.Markup);
        Assert.Contains(FeedbackTexts.Start.Minors, page.Markup);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Visitor_FindsAnswers_ClosedAtFirst(bool interactive)
    {
        var page = RenderHome(interactive);

        var answers = page.FindAll(".start-faq details");
        Assert.All(answers, answer => Assert.False(answer.HasAttribute("open")));
        Assert.Equal(
            ["Stimmt alles, was die KI schreibt?", "Was passiert mit meinen Daten?", "Welches Material kann ich nutzen?", "Wie erreiche ich euch?"],
            answers.Select(answer => answer.QuerySelector("summary")!.TextContent));
        Assert.Contains("KI kann Fehler machen.", answers[0].TextContent);
        Assert.Contains("Den Text aus deinem Material wertet ein externer KI-Dienst aus.", answers[1].TextContent);
        Assert.Contains("Nimm nur Material, das von dir ist oder das du nutzen darfst", answers[2].TextContent);
        Assert.Contains("Die Kontaktdaten stehen im Impressum.", answers[3].TextContent);
    }

    [Fact]
    public void Answers_LeadToThePrivacyNotice_AndTheImprint()
    {
        var page = RenderHome(interactive: false);

        Assert.Equal(
            [("Zum Datenschutzhinweis", "datenschutz"), ("Zum Impressum", Imprint.Url)],
            page.FindAll(".start-faq a").Select(link => (link.TextContent, link.GetAttribute("href")!)));
    }

    [Fact]
    public void Title_FollowsTheLogin()
    {
        Assert.Equal($"{FeedbackTexts.Start.Heading} – Edvaniq", Title(RenderHome(interactive: false)));

        authorization.SetAuthorized("Lernfuchs");

        Assert.Equal("Start – Edvaniq", Title(RenderHome(interactive: false)));
    }

    // While prerendering nobody asks Planning, Home only says that it loads.
    [Fact]
    public void SignedIn_NeverSeesThePublicPage_WhilePrerendering()
    {
        authorization.SetAuthorized("Lernfuchs");

        var page = RenderHome(interactive: false);

        AssertHome(page);
        Assert.Contains("Wird geladen …", page.Find("[role=status]").TextContent);
    }

    [Fact]
    public void SignedIn_GetsHome()
    {
        authorization.SetAuthorized("Lernfuchs");
        Services.AddSingleton<IHomeStatistics>(new FakeHomeStatistics());
        Services.AddSingleton<ITodayPlan>(new FakeTodayPlan());
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton<ILearningProgress>(new FakeLearningProgress());
        Services.AddSingleton<ILearningMaterial>(new FakeLearningMaterial());
        Services.AddSingleton<ICards>(new FakeCards());
        Services.AddSingleton<IReturnSignal>(new FakeReturnSignal());
        Services.AddQuietAnswerSync();

        var page = RenderHome(interactive: true);

        AssertHome(page);
        Assert.Equal(FeedbackTexts.Plan.WeekLink, page.Find("a[href=plan]").TextContent);
        Assert.Empty(page.FindAll("a[href='themen/verzeichnis']"));
    }

    private static void AssertHome(IRenderedComponent<Home> page)
    {
        Assert.StartsWith("Heute", Assert.Single(page.FindAll("h1")).TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindComponents<StartPage>());
    }

    private IRenderedComponent<Home> RenderHome(bool interactive)
    {
        SetRendererInfo(new RendererInfo(interactive ? "WebAssembly" : "Static", interactive));
        return Render<Home>();
    }

    private string Title(IRenderedComponent<Home> page) =>
        Render(page.FindComponent<PageTitle>().Instance.ChildContent!).Markup;
}