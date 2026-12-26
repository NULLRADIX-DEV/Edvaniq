using System.Net;
using System.Text;

using Edvaniq.Client.Core;

namespace Edvaniq.Client.UnitTests;

// Documents and topics through the web host: what goes out, how answers and errors come back.
public sealed class HttpLearningMaterialTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";
    private const string DocumentId = "0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01";

    private const string DocumentJson =
        $$"""{"id":"{{DocumentId}}","title":"Skript Bio","status":"Analyzing","failureReason":null,"createdAt":"2026-11-11T09:00:00Z"}""";

    [Fact]
    public async Task Documents_AreAskedFromContent_OnTheHost()
    {
        var requests = new List<HttpRequestMessage>();
        var material = Material(requests, Json($"[{DocumentJson}]"));

        var outcome = await material.ListDocumentsAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(new Uri("https://edvaniq.test/api/content/documents"), request.RequestUri);
        Assert.Equal(CallResult.Ok, outcome.Result);
        var document = Assert.Single(outcome.Value!);
        Assert.Equal(
            new DocumentInfo(Guid.Parse(DocumentId), "Skript Bio", DocumentStatus.Analyzing, new DateTimeOffset(2026, 11, 11, 9, 0, 0, TimeSpan.Zero)),
            document);
    }

    [Fact]
    public async Task FailedDocument_SaysWhy()
    {
        var material = Material(Json($$"""[{"id":"{{DocumentId}}","title":"T","status":"Failed","failureReason":"Grund.","createdAt":"2026-11-11T09:00:00Z"}]"""));

        var outcome = await material.ListDocumentsAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Grund.", Assert.Single(outcome.Value!).FailureReason);
    }

    // #285: a file names its kind, a pasted text none.
    [Fact]
    public async Task Documents_NameTheKindOfFile()
    {
        var material = Material(Json($$"""
            [{"id":"{{DocumentId}}","title":"Skript","status":"Ready","createdAt":"2026-11-11T09:00:00Z","source":"File","format":"Pdf"},
             {{DocumentJson}}]
            """));

        var outcome = await material.ListDocumentsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [(DocumentSource.File, DocumentFormats.Pdf), (DocumentSource.Text, null)],
            outcome.Value!.Select(document => (document.Source, document.Format)));
    }

    [Fact]
    public async Task RefusedDocument_SaysWhetherHelpIsOffered()
    {
        var material = Material(Json($$"""
            [{"id":"{{DocumentId}}","title":"Skript","status":"Failed","createdAt":"2026-12-26T09:00:00Z","offersHelp":true},
             {{DocumentJson}}]
            """));

        var outcome = await material.ListDocumentsAsync(TestContext.Current.CancellationToken);

        Assert.Equal([true, false], outcome.Value!.Select(document => document.OffersHelp));
    }

    // #555: an answer without the fields is one from before them
    [Fact]
    public async Task Documents_SayTheirStep_AndOldOnesNone()
    {
        var material = Material(Json($$"""
            [{"id":"{{DocumentId}}","title":"Skript","status":"Analyzing","createdAt":"2026-11-11T09:00:00Z","step":"questions","waitsForAi":true},
             {{DocumentJson}}]
            """));

        var outcome = await material.ListDocumentsAsync(TestContext.Current.CancellationToken);

        Assert.Equal([(DocumentSteps.Questions, true), (null, false)], outcome.Value!.Select(document => (document.Step, document.WaitsForAi)));
    }

    // The tree of Knowledge, both levels with the document they came from.
    [Fact]
    public async Task Topics_AreAskedFromKnowledge_AsATree()
    {
        var requests = new List<HttpRequestMessage>();
        var material = Material(requests, Json($$"""
            [{"id":"5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50","learningGoalId":"00000000-0000-0000-0000-000000000000",
              "name":"Photosynthese","documentId":"{{DocumentId}}","position":0,
              "subtopics":[{"id":"6a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d","name":"Lichtreaktion","documentId":"{{DocumentId}}","position":1}]}]
            """));

        var outcome = await material.ListTopicsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new Uri("https://edvaniq.test/api/knowledge/topics"), Assert.Single(requests).RequestUri);
        var topic = Assert.Single(outcome.Value!);
        Assert.Equal("Photosynthese", topic.Name);
        Assert.Equal("Lichtreaktion", Assert.Single(topic.Subtopics).Name);
        Assert.Equal(Guid.Parse(DocumentId), topic.DocumentId);
        Assert.Equal(Guid.Parse(DocumentId), topic.Subtopics[0].DocumentId);
    }

    // A topic that came another way names no document.
    [Fact]
    public async Task TopicWithoutDocument_ComesFromNone()
    {
        var material = Material(Json("""[{"id":"5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50","name":"Eigenes","subtopics":[]}]"""));

        var topic = Assert.Single((await material.ListTopicsAsync(TestContext.Current.CancellationToken)).Value!);

        Assert.Null(topic.DocumentId);
    }

    [Fact]
    public async Task Paste_PostsTitleAndText_ToContent()
    {
        var requests = new List<HttpRequestMessage>();
        var bodies = new List<string>();
        var material = Material(requests, bodies, Created(DocumentJson));

        var outcome = await material.PasteAsync("Skript", "Text", cancellationToken: TestContext.Current.CancellationToken);

        var request = Assert.Single(requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("https://edvaniq.test/api/content/documents"), request.RequestUri);
        Assert.Equal("""{"title":"Skript","text":"Text","confirmation":"material-1"}""", Assert.Single(bodies));
        Assert.Equal(CallResult.Ok, outcome.Result);
        Assert.Equal(Guid.Parse(DocumentId), outcome.Value!.Id);
    }

    // #532: text and file go into the goal the page names.
    [Fact]
    public async Task PasteAndUpload_NameTheGoal()
    {
        var goal = Guid.Parse("5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50");
        var requests = new List<HttpRequestMessage>();
        var bodies = new List<string>();
        var material = Material(requests, bodies, Created(DocumentJson), Created(DocumentJson));

        await material.PasteAsync("Skript", "Text", goal, TestContext.Current.CancellationToken);
        using var file = new MemoryStream([1, 2, 3]);
        await material.UploadAsync("Skript.pdf", file, goal, TestContext.Current.CancellationToken);

        Assert.Equal($$"""{"title":"Skript","text":"Text","confirmation":"material-1","learningGoalId":"{{goal}}"}""", bodies[0]);
        Assert.Equal(new Uri($"https://edvaniq.test/api/content/documents/files?confirmation=material-1&learningGoalId={goal}"), requests[1].RequestUri);
    }

    [Fact]
    public async Task Documents_SayTheirGoal_AndOldOnesNone()
    {
        const string goal = "5f0c4a3e-1b2d-4c5e-8f9a-0b1c2d3e4f50";
        const string document = $$"""{"id":"{{DocumentId}}","title":"Skript","status":"Ready","createdAt":"2026-11-11T09:00:00Z" """;
        var material = Material(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""[{{document}},"learningGoalId":"{{goal}}"},{{document}},"learningGoalId":null}]""", Encoding.UTF8, "application/json"),
        });

        var outcome = await material.ListDocumentsAsync(TestContext.Current.CancellationToken);

        Assert.Equal([Guid.Parse(goal), null], outcome.Value!.Select(item => item.LearningGoalId));
    }

    // 200.000 characters have to get through the proxies' limit of a megabyte: an umlaut stays two bytes, not the six of
    // ü. Quotes and control characters are still escaped, so the body stays valid JSON.
    [Fact]
    public async Task Paste_KeepsUmlautsAsTheyAre()
    {
        var bodies = new List<string>();
        var material = Material([], bodies, Created(DocumentJson));

        await material.PasteAsync(null, "Grüße \"Ä\"\n", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("""{"title":null,"text":"Grüße \"Ä\"\n","confirmation":"material-1"}""", Assert.Single(bodies));
    }

    // #278: the file goes up with the confirmation in the query, Content checks it before it reads a byte.
    [Fact]
    public async Task Upload_PostsTheFile_WithTheConfirmation()
    {
        var requests = new List<HttpRequestMessage>();
        var material = Material(requests, Created(DocumentJson));

        using var file = new MemoryStream([1, 2, 3]);
        var outcome = await material.UploadAsync("Skript.pdf", file, cancellationToken: TestContext.Current.CancellationToken);

        var request = Assert.Single(requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("https://edvaniq.test/api/content/documents/files?confirmation=material-1"), request.RequestUri);
        Assert.Equal(CallResult.Ok, outcome.Result);
    }

    // #319: a file goes up through its own client, so the short timeout of the other calls doesn't cut off 20 MB on a
    // slow line.
    [Fact]
    public async Task Upload_GoesThroughTheClientForFiles()
    {
        var uploads = new List<HttpRequestMessage>();
        var material = new HttpLearningMaterial(
            Client(NeverAsync, timeout: TimeSpan.FromMilliseconds(100)),
            Client((request, _) =>
            {
                uploads.Add(request);
                return Task.FromResult(Created(DocumentJson));
            }));

        using var file = new MemoryStream([1, 2, 3]);
        var outcome = await material.UploadAsync("Skript.pdf", file, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Ok, outcome.Result);
        Assert.Equal(new Uri("https://edvaniq.test/api/content/documents/files?confirmation=material-1"), Assert.Single(uploads).RequestUri);
        Assert.Equal(CallResult.Failed, (await material.ListDocumentsAsync(TestContext.Current.CancellationToken)).Result);
    }

    // Content refuses a missing or outdated confirmation: 400 for a text, 422 for a file, both with its message.
    [Fact]
    public async Task ConfirmationRefused_GivesContentsMessage_ForTextAndFile()
    {
        var material = Material(
            Problem(HttpStatusCode.BadRequest, $$"""
                {"status":400,"errors":{"Confirmation":["{{MaterialConfirmationValues.Missing}}"]},"traceId":"{{TraceId}}"}
                """),
            Problem(HttpStatusCode.UnprocessableEntity, $$"""
                {"status":422,"errors":{"confirmation":["{{MaterialConfirmationValues.Missing}}"]},"traceId":"{{TraceId}}"}
                """));

        var paste = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);
        using var file = new MemoryStream([1, 2, 3]);
        var upload = await material.UploadAsync("Skript.pdf", file, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([CallResult.Rejected, CallResult.Rejected], [paste.Result, upload.Result]);
        Assert.Equal([MaterialConfirmationValues.Missing], paste.Messages);
        Assert.Equal([MaterialConfirmationValues.Missing], upload.Messages);
    }

    [Fact]
    public async Task Paste_OfTheLongestText_StaysBelowAMegabyte()
    {
        var bodies = new List<string>();
        var material = Material([], bodies, Created(DocumentJson));

        await material.PasteAsync(null, new string('ü', HttpLearningMaterial.TextMaxLength), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(Encoding.UTF8.GetByteCount(Assert.Single(bodies)) < 1_000_000);
    }

    // Content's validation problem: its messages, meant to be shown as they are.
    [Fact]
    public async Task Refused_GivesContentsMessages()
    {
        var material = Material(Problem(HttpStatusCode.BadRequest, $$"""
            {"title":"One or more validation errors occurred.","status":400,
             "errors":{"Text":["Der Text ist leer."],"Title":["Der Titel ist zu lang."]},"traceId":"{{TraceId}}"}
            """));

        var outcome = await material.PasteAsync(null, " ", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Rejected, outcome.Result);
        Assert.Equal(["Der Text ist leer.", "Der Titel ist zu lang."], outcome.Messages);
    }

    // A 400 without messages, from the antiforgery check for instance, tells the user nothing to fix.
    [Theory]
    [InlineData("application/problem+json", "{\"status\":400}")]
    [InlineData("text/html", "<html>Bad Request</html>")]
    public async Task BadRequestWithoutMessages_DidNotGetThrough(string type, string body)
    {
        var material = Material(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(body, Encoding.UTF8, type) });

        var outcome = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Failed, outcome.Result);
    }

    // Content can't get the learning goal from Planning: the text did not get through, the page offers to send it again.
    [Fact]
    public async Task PasteWithoutPlanning_DidNotGetThrough_AndPassesTheTraceOn()
    {
        var material = Material(Problem(HttpStatusCode.ServiceUnavailable, $$"""{"status":503,"traceId":"{{TraceId}}"}"""));

        var outcome = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal((CallResult.Failed, TraceId), (outcome.Result, outcome.TraceId));
    }

    // nginx refuses a body above its limit before anything else sees it.
    [Fact]
    public async Task TooLarge_SaysTheLimit()
    {
        var material = Material(new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge)
        {
            Content = new StringContent("<html>413</html>", Encoding.UTF8, "text/html"),
        });

        var outcome = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.TooLarge, outcome.Result);
        Assert.Equal([HttpLearningMaterial.TextTooLong], outcome.Messages);
    }

    // Content's 429 (#303/#305): its title is the sentence for the user, shown as it is, never with a trace.
    [Fact]
    public async Task Limit_GivesContentsSentence_WithoutTheTrace()
    {
        const string sentence = "Das KI-Kontingent für diesen Monat ist aufgebraucht. Versuch es im nächsten Monat noch einmal.";
        var material = Material(Problem(HttpStatusCode.TooManyRequests, $$"""{"title":"{{sentence}}","status":429,"traceId":"{{TraceId}}"}"""));

        var outcome = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Limited, outcome.Result);
        Assert.Equal([sentence], outcome.Messages);
        Assert.Null(outcome.TraceId);
    }

    [Fact]
    public async Task Limit_OnUploadAndRetry_IsLimitedToo()
    {
        var material = Material(
            Problem(HttpStatusCode.TooManyRequests, """{"title":"Satz.","status":429}"""),
            Problem(HttpStatusCode.TooManyRequests, """{"title":"Satz.","status":429}"""));

        using var file = new MemoryStream([1, 2, 3]);
        var upload = await material.UploadAsync("a.pdf", file, cancellationToken: TestContext.Current.CancellationToken);
        var retry = await material.RetryAsync(Guid.Parse(DocumentId), TestContext.Current.CancellationToken);

        Assert.Equal([CallResult.Limited, CallResult.Limited], [upload.Result, retry.Result]);
        Assert.Equal(["Satz."], upload.Messages);
        Assert.Equal(["Satz."], retry.Messages);
    }

    // A 429 without a sentence of its own, from a proxy or a framework, leaves the words to the page: still a limit, never
    // "not reachable", never a trace.
    [Theory]
    [InlineData("application/problem+json", $$"""{"status":429,"traceId":"{{TraceId}}"}""")]
    [InlineData("application/problem+json", """{"title":"","status":429}""")]
    [InlineData("application/problem+json", """{"title":"   ","status":429}""")]
    [InlineData("application/problem+json", """{"title":"Too Many Requests","status":429}""")]
    [InlineData("application/problem+json", """{"title":"too many requests","status":429}""")]
    [InlineData("application/problem+json", """{"title":"Zeile\neins","status":429}""")]
    [InlineData("application/problem+json", """{"title":42,"status":429}""")]
    [InlineData("application/problem+json", "kein JSON")]
    [InlineData("application/json", """{"title":"Satz.","status":429}""")]
    [InlineData("text/html", "<html>429 Too Many Requests</html>")]
    public async Task LimitWithoutAUsableTitle_IsLimited_WithoutWords(string type, string body)
    {
        var material = Material(new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(body, Encoding.UTF8, type) });

        var outcome = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Limited, outcome.Result);
        Assert.Empty(outcome.Messages!);
        Assert.Null(outcome.TraceId);
    }

    [Fact]
    public async Task LimitTitle_UpToTheMost_IsShown_AndLongerIsNot()
    {
        var longest = new string('a', HttpLearningMaterial.LimitTitleMaxLength);
        var material = Material(
            Problem(HttpStatusCode.TooManyRequests, $$"""{"title":"{{longest}}"}"""),
            Problem(HttpStatusCode.TooManyRequests, $$"""{"title":"{{longest}}a"}"""));

        var fits = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);
        var tooLong = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([longest], fits.Messages);
        Assert.Equal((CallResult.Limited, 0), (tooLong.Result, tooLong.Messages!.Count));
    }

    // #277/#307: a learning goal with 10 documents already refuses a new one with 409 and its sentence in the title. That
    // is something the user can act on, so Rejected with the sentence, never a trace.
    [Fact]
    public async Task GoalFull_OnPasteAndUpload_IsRejectedWithContentsSentence()
    {
        const string sentence = "Dieses Lernziel hat schon 10 Dokumente. Lösche eines, das du nicht mehr brauchst, oder lege ein neues Lernziel an.";
        var material = Material(
            Problem(HttpStatusCode.Conflict, $$"""{"title":"{{sentence}}","status":409,"traceId":"{{TraceId}}"}"""),
            Problem(HttpStatusCode.Conflict, $$"""{"title":"{{sentence}}","status":409,"traceId":"{{TraceId}}"}"""));

        var paste = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);
        using var file = new MemoryStream([1, 2, 3]);
        var upload = await material.UploadAsync("Skript.pdf", file, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([CallResult.Rejected, CallResult.Rejected], [paste.Result, upload.Result]);
        Assert.Equal([sentence], paste.Messages);
        Assert.Equal([sentence], upload.Messages);
        Assert.Null(paste.TraceId);
    }

    // #532: a goal that is gone answers 404 with a sentence the user can act on.
    [Fact]
    public async Task GoalGone_OnPasteAndUpload_IsRejectedWithContentsSentence()
    {
        const string sentence = "Dieses Lernziel gibt es nicht. Wähle eines deiner Lernziele aus.";
        var material = Material(
            Problem(HttpStatusCode.NotFound, $$"""{"title":"{{sentence}}","status":404}"""),
            Problem(HttpStatusCode.NotFound, $$"""{"title":"{{sentence}}","status":404}"""),
            Problem(HttpStatusCode.NotFound, """{"title":"Not Found","status":404}"""));

        var paste = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);
        using var file = new MemoryStream([1, 2, 3]);
        var upload = await material.UploadAsync("Skript.pdf", file, cancellationToken: TestContext.Current.CancellationToken);
        var plain = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([CallResult.Rejected, CallResult.Rejected, CallResult.Failed], [paste.Result, upload.Result, plain.Result]);
        Assert.Equal([sentence], paste.Messages);
        Assert.Equal([sentence], upload.Messages);
    }

    // Same checks as for a 429: without a sentence that passes them there is nothing to show.
    [Theory]
    [InlineData("application/problem+json", """{"status":409}""")]
    [InlineData("application/problem+json", """{"title":"Conflict","status":409}""")]
    [InlineData("application/problem+json", """{"title":"Zeile\neins","status":409}""")]
    [InlineData("text/html", "<html>409 Conflict</html>")]
    public async Task ConflictWithoutAUsableTitle_DidNotGetThrough(string type, string body)
    {
        var material = Material(new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent(body, Encoding.UTF8, type) });

        var outcome = await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Failed, outcome.Result);
    }

    // A retry that isn't needed any more stays Failed, the page asks for the newest state then.
    [Fact]
    public async Task Retry_Conflict_StaysFailed()
    {
        var material = Material(Problem(HttpStatusCode.Conflict, """{"title":"Die Analyse dieses Textes läuft schon oder ist fertig.","status":409}"""));

        var outcome = await material.RetryAsync(Guid.Parse(DocumentId), TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Failed, outcome.Result);
    }

    // #533: gone already, in another tab for instance, is as good as deleted.
    [Theory]
    [InlineData(HttpStatusCode.NoContent, CallResult.Ok)]
    [InlineData(HttpStatusCode.NotFound, CallResult.Ok)]
    [InlineData(HttpStatusCode.Unauthorized, CallResult.SignedOut)]
    [InlineData(HttpStatusCode.TooManyRequests, CallResult.Limited)]
    [InlineData(HttpStatusCode.InternalServerError, CallResult.Failed)]
    [InlineData(HttpStatusCode.BadGateway, CallResult.Failed)]
    public async Task Delete_SaysWhetherTheDocumentIsGone(HttpStatusCode code, CallResult result)
    {
        var material = Material(new HttpResponseMessage(code));

        Assert.Equal(result, (await material.DeleteAsync(Guid.Parse(DocumentId), cancellationToken: TestContext.Current.CancellationToken)).Result);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(true, "?deleteOwnCards=true")]
    [InlineData(false, "?deleteOwnCards=false")]
    public async Task Delete_SendsTheChoiceAboutOwnCards_OnlyWhenThereIsOne(bool? choice, string query)
    {
        List<HttpRequestMessage> requests = [];
        var material = Material(requests, new HttpResponseMessage(HttpStatusCode.NoContent));

        await material.DeleteAsync(Guid.Parse(DocumentId), choice, TestContext.Current.CancellationToken);

        Assert.Equal($"/api/content/documents/{DocumentId}{query}", Assert.Single(requests).RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task RemovedTopics_AreReadAsIds()
    {
        List<HttpRequestMessage> requests = [];
        var topic = Guid.NewGuid();
        var material = Material(requests, new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""[{"id":"{{topic}}","parentId":null,"name":"Zellen","hidden":true}]""", System.Text.Encoding.UTF8, "application/json"),
        });

        var outcome = await material.RemovedTopicsAsync(Guid.Parse(DocumentId), TestContext.Current.CancellationToken);

        Assert.Equal($"/api/knowledge/documents/{DocumentId}/removed-topics", Assert.Single(requests).RequestUri!.PathAndQuery);
        Assert.Equal([topic], outcome.Value!);
    }

    [Fact]
    public async Task WithoutALogin_SaysSignedOut()
    {
        var material = Material(Problem(HttpStatusCode.Unauthorized, $$"""{"status":401,"traceId":"{{TraceId}}"}"""));

        Assert.Equal(CallResult.SignedOut, (await material.ListDocumentsAsync(TestContext.Current.CancellationToken)).Result);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Problem_PassesTheTraceOn(HttpStatusCode code)
    {
        var material = Material(Problem(code, $$"""{"status":500,"traceId":"{{TraceId}}"}"""));

        var outcome = await material.ListTopicsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CallResult.Failed, outcome.Result);
        Assert.Equal(TraceId, outcome.TraceId);
    }

    // An answer without what makes a document is no document.
    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[{}]")]
    [InlineData("""[{"id":"0b6f7a1e-6a5d-4a8e-9a11-2b9f1c3d4e01","title":"T","status":"Unknown","createdAt":"2026-11-11T09:00:00Z"}]""")]
    [InlineData("<html></html>")]
    public async Task AnswerWithoutTheDocuments_DidNotGetThrough(string body)
    {
        var material = Material(Json(body));

        Assert.Equal(CallResult.Failed, (await material.ListDocumentsAsync(TestContext.Current.CancellationToken)).Result);
    }

    [Fact]
    public async Task NoConnection_DidNotGetThrough()
    {
        var material = new HttpLearningMaterial(Client((_, _) => throw new HttpRequestException("Connection refused")));

        Assert.Equal(CallResult.Failed, (await material.PasteAsync(null, "Text", cancellationToken: TestContext.Current.CancellationToken)).Result);
    }

    [Fact]
    public async Task NoAnswerInTime_DidNotGetThrough()
    {
        var material = new HttpLearningMaterial(Client(NeverAsync, timeout: TimeSpan.FromMilliseconds(100)));

        Assert.Equal(CallResult.Failed, (await material.ListDocumentsAsync(TestContext.Current.CancellationToken)).Result);
    }

    // Leaving the page cancels, that is no failure to show.
    [Fact]
    public async Task CancelByTheCaller_IsACancel()
    {
        var material = new HttpLearningMaterial(Client(NeverAsync));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => material.ListDocumentsAsync(cancellation.Token));
    }

    private static async Task<HttpResponseMessage> NeverAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
        return new HttpResponseMessage(HttpStatusCode.OK);
    }

    private static HttpLearningMaterial Material(params HttpResponseMessage[] answers) => Material([], [], answers);

    private static HttpLearningMaterial Material(List<HttpRequestMessage> requests, params HttpResponseMessage[] answers) =>
        Material(requests, [], answers);

    // Answers the requests in the given order and records them with their bodies.
    private static HttpLearningMaterial Material(List<HttpRequestMessage> requests, List<string> bodies, params HttpResponseMessage[] answers)
    {
        var queue = new Queue<HttpResponseMessage>(answers);
        return new HttpLearningMaterial(Client(async (request, cancellationToken) =>
        {
            requests.Add(request);
            if (request.Content is not null)
            {
                bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            }

            return queue.Dequeue();
        }));
    }

    private static HttpClient Client(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer, TimeSpan? timeout = null) =>
        new(new Handler(answer))
        {
            BaseAddress = new Uri("https://edvaniq.test/"),
            Timeout = timeout ?? TimeSpan.FromSeconds(100),
        };

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Created(string body) =>
        new(HttpStatusCode.Created) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/problem+json") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(request, cancellationToken);
    }
}