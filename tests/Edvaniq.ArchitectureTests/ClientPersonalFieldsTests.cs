namespace Edvaniq.ArchitectureTests;

// #315: no field for real names, school names or health data
public class ClientPersonalFieldsTests
{
    [Fact]
    public void Clients_AskForNoRealNameSchoolOrHealth() =>
        Rules.AssertNone(ClientPersonalFieldsRule.Violations(Repository.Root), "No real names, schools or health data", "docs/spec/non-goals.md");

    [Fact]
    public void PersonalFields_AreReported()
    {
        string[] lines =
        [
            """<TextField Id="goal-name" Label="Name" autocomplete="off" />""",
            """<TextField Id="first" Label="Vorname" />""",
            """<input id="school" name="schule" autocomplete="organization" />""",
            """<input id="who" autocomplete="name" />""",
            """<input id="day" autocomplete="bday" />""",
            """<label for="sick">Hast du eine Krankheit?</label>""",
            """<p>Wir fragen nie nach deiner Gesundheit.</p>""",
        ];

        Assert.Equal(
            [
                "Pages/View.razor:2 asks for \"Vorname\"",
                "Pages/View.razor:3 asks for \"school\"",
                "Pages/View.razor:3 asks for \"schule\"",
                "Pages/View.razor:4 asks for \"name\"",
                "Pages/View.razor:5 asks for \"bday\"",
                "Pages/View.razor:6 asks for \"Hast du eine Krankheit?\"",
            ],
            ClientPersonalFieldsRule.Check("Pages/View.razor", lines));
    }

    [Fact]
    public void BirthYear_IsAllowed_TheFullDateIsNot()
    {
        string[] lines =
        [
            """<TextField Id="birth-year" Label="Geburtsjahr" autocomplete="bday-year" />""",
            """<TextField Id="born" Label="Geburtsdatum" autocomplete="bday" />""",
            """<input id="born-month" autocomplete="bday-month" />""",
        ];

        Assert.Equal(
            [
                "Pages/View.razor:2 asks for \"Geburtsdatum\"",
                "Pages/View.razor:2 asks for \"bday\"",
                "Pages/View.razor:3 asks for \"bday-month\"",
            ],
            ClientPersonalFieldsRule.Check("Pages/View.razor", lines));
    }

    [Fact]
    public void LabelConstants_AreChecked_ProseIsNot()
    {
        string[] lines =
        [
            """public const string NameLabel = "Name";""",
            """public const string SchoolLabel = "Deine Schule";""",
            """public const string BirthYearLabel = "Geburtsjahr";""",
            """public const string Note = "Schreib nichts über deine Gesundheit hinein.";""",
        ];

        Assert.Equal(
            ["Feedback/FeedbackTexts.cs:2 asks for \"Deine Schule\""],
            ClientPersonalFieldsRule.Check("Feedback/FeedbackTexts.cs", lines));
    }
}