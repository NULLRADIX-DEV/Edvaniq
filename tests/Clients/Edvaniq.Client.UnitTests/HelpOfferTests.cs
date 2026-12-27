using Bunit;

using Edvaniq.Client.Core;
using Edvaniq.Client.UI.Feedback;
using Edvaniq.Client.UI.Pages;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Edvaniq.Client.UnitTests;

// #1286: where to find help, next to material refused for violence or self-harm
public sealed class HelpOfferTests : BunitContext
{
    private const string Refusal = "Ein Programm hat dieses Material abgelehnt.";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private static readonly DateTimeOffset Created = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

    private static readonly DocumentInfo Refused = new(Guid.NewGuid(), "Aufsatz", DocumentStatus.Failed, Created, Refusal, OffersHelp: true);
    private static readonly DocumentInfo OlderRefused = Refused with { Id = Guid.NewGuid(), Title = "Mitschrift" };
    private static readonly DocumentInfo Script = new(Guid.NewGuid(), "Skript", DocumentStatus.Ready, Created);

    public HelpOfferTests()
    {
        Services.AddQuietProgress();
        Services.AddSingleton<ILearningGoals>(new FakeLearningGoals());
        Services.AddSingleton(new RetryTiming(
            Interval: TimeSpan.FromMilliseconds(10),
            SlowInterval: TimeSpan.FromMilliseconds(10),
            SlowAfter: TimeSpan.FromMilliseconds(20),
            AnalysisLimit: TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Offer_SaysWordForWord_WhatWasApproved()
    {
        var offer = Render<HelpOffer>();

        Assert.Equal("Falls du mal reden möchtest", offer.Find("h2").TextContent);
        Assert.Equal(
            [
                "Die „Nummer gegen Kummer“ ist für alle Kinder und Jugendlichen da, egal, worum es geht. Das ist kostenlos und anonym.",
                "Bei akuter Lebensgefahr ruf sofort die 112 an.",
                "Dieser Hinweis steht bei jeder Ablehnung aus diesem Grund.",
            ],
            offer.FindAll("p").Select(line => line.TextContent));
        Assert.Equal(
            [
                "Anrufen: 116 111, montags bis samstags von 14 bis 20 Uhr",
                "Schreiben: jederzeit per Mail über nummergegenkummer.de (öffnet eine neue Seite)",
                "Tag und Nacht: TelefonSeelsorge, 0800 1110111",
            ],
            offer.FindAll("li").Select(line => line.TextContent));
        Assert.Equal(
            ["tel:116111", "https://www.nummergegenkummer.de/kinder-und-jugendberatung/", "tel:08001110111", "tel:112"],
            offer.FindAll("a").Select(link => link.GetAttribute("href")));
        var page = offer.Find("a[target]");
        Assert.Equal(("_blank", "noopener noreferrer"), (page.GetAttribute("target"), page.GetAttribute("rel")));

        // The rules know "sofort" as pressure while learning, in danger it is the point
        Assert.All(
            offer.FindAll("p, li, h2").Select(line => line.TextContent).Where(text => !text.Contains("112", StringComparison.Ordinal)),
            text => Assert.Empty(FeedbackTextTests.Violations(text)));
    }

    [Fact]
    public void NewestRefusal_KeepsItsReason_AndOffersHelpOnceBesideIt()
    {
        var page = RenderPage(Refused, Script, OlderRefused);

        Assert.Contains(Refusal, page.Find(".material-status").TextContent, StringComparison.Ordinal);
        Assert.Single(page.FindAll(".help-offer"));
        Assert.Empty(page.FindAll("[role=status] .help-offer, .material-list .help-offer"));
    }

    [Fact]
    public void OlderRefusal_OffersHelpInTheList_OnlyAtTheNewestOne()
    {
        var page = RenderPage(Script, Refused, OlderRefused);

        var offer = Assert.Single(page.FindAll(".help-offer"));
        Assert.Equal("Aufsatz", offer.Closest(".material-item")!.QuerySelector(".material-item-title")!.TextContent);
        Assert.Equal("H3", offer.QuerySelector("#help-offer-heading")!.TagName);
    }

    [Fact]
    public void OtherFailures_OfferNothing() =>
        Assert.Empty(RenderPage(Refused with { OffersHelp = false }, OlderRefused with { OffersHelp = false }).FindAll(".help-offer"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeletedMaterial_TakesTheOfferAlong(bool newest)
    {
        var page = RenderPage(new FakeLearningMaterial()
            .Documents(newest ? [Refused, Script] : [Script, Refused])
            .Documents(Script)
            .Delete(CallOutcome<bool>.Ok(true)));
        Assert.Single(page.FindAll(".help-offer"));

        page.FindAll(".material-item")[newest ? 0 : 1].QuerySelector(".material-delete-open")!.Click();
        page.Find(".material-delete-confirm").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".material-item")), Wait);
        Assert.Empty(page.FindAll(".help-offer"));
        Assert.DoesNotContain("Kummer", page.Markup, StringComparison.Ordinal);
    }

    // Titles, addresses and logs must never show it, so nothing else may even know it
    [Fact]
    public void OnlyTheMaterialView_KnowsAboutIt()
    {
        var clients = Path.Combine(Repository.Root, "src", "Clients");
        var files = Directory.EnumerateFiles(clients, "*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".cs" or ".razor" or ".js" or ".json")
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or "node_modules"))
            .Where(file => File.ReadAllText(file).Contains("OffersHelp", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileName);

        Assert.Equal(["ILearningMaterial.cs", "MaterialView.razor"], files.Order(StringComparer.Ordinal));
    }

    private IRenderedComponent<Topics> RenderPage(params DocumentInfo[] documents) => RenderPage(new FakeLearningMaterial().Documents(documents));

    private IRenderedComponent<Topics> RenderPage(FakeLearningMaterial material)
    {
        Services.AddSingleton<ILearningMaterial>(material);
        JSInterop.Mode = JSRuntimeMode.Loose;
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        return Render<Topics>();
    }
}