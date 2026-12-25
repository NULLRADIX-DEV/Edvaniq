namespace Edvaniq.ArchitectureTests;

// Monitoring finds a log line by its event id, so within a service it means one thing
public class EventIdTests
{
    [Fact]
    public void EventIds_AreTakenOncePerService() =>
        Rules.AssertNone(EventIdRule.Violations(Repository.Root), "The event id rule", "docs/service-internals.md");

    [Fact]
    public void Check_FindsAnIdTakenTwice_InEveryWayToWriteIt()
    {
        const string log = """
            [LoggerMessage(EventId = 2001, Level = LogLevel.Information, Message = "One")]
            [LoggerMessage(Level = LogLevel.Information, EventId = 2002, Message = "Two")]
            [LoggerMessage(2003, LogLevel.Information, "Three")]
            [LoggerMessage(EventId = Log.Queries.Four, Level = LogLevel.Information, Message = "Four")]
            [LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "Small")]
            // [LoggerMessage(EventId = 2005, Level = LogLevel.Information, Message = "Old")]
            [LoggerMessage(EventId = 2005, Level = LogLevel.Information, Message = "Five")]
            [LoggerMessage(Level = LogLevel.Information, Message = "Without an id")]
            """;
        const string other = """
            public const int Four = 2_004;
            logger.LogInformation(new EventId(2001), "One");
            private static readonly EventId Two = new(2002, "Two");
            logger.LogInformation(new EventId(2003, "Three"), "Three");
            logger.LogInformation(new EventId(2004), "Four");
            logger.LogInformation(new EventId(7), "Small");
            """;

        Assert.Equal(
            [
                "Content: event id 2001 is taken more than once: Log.cs:1, Other.cs:2",
                "Content: event id 2002 is taken more than once: Log.cs:2, Other.cs:3",
                "Content: event id 2003 is taken more than once: Log.cs:3, Other.cs:4",
                "Content: event id 2004 is taken more than once: Log.cs:4, Other.cs:5",
            ],
            EventIdRule.Check("Content", [("Log.cs", log), ("Other.cs", other)]));
    }

    [Fact]
    public void Check_FindsAnIdItCannotRead() =>
        Assert.Equal(
            ["Content: Log.cs:1 has the event id Unknown.Id, use a number or a const int of its own name"],
            EventIdRule.Check("Content", [("Log.cs", "logger.LogInformation(new EventId(Unknown.Id), \"Lost\");")]));
}