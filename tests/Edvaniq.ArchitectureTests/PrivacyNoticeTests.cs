using System.Reflection;

using Edvaniq.BuildingBlocks.Messaging;
using Edvaniq.Services.Assessment.Domain;
using Edvaniq.Services.Content.Infrastructure;
using Edvaniq.Services.Identity.Domain;
using Edvaniq.Services.Identity.Infrastructure;

namespace Edvaniq.ArchitectureTests;

// #482: the periods in the privacy notice are those of the code, a change on one side turns this red.
public class PrivacyNoticeTests
{
    private static readonly string Notice = string.Join(' ', File
        .ReadAllText(Path.Combine(Repository.Root, "src", "Clients", "Edvaniq.Client.UI", "Pages", "Privacy.razor"))
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void FailedLogin_WaitsAsLongAsTheLock()
    {
        var loginLock = Assembly.Load("Edvaniq.Services.Identity.Api").GetType("Edvaniq.Services.Identity.Api.Tokens.LoginLock", throwOnError: true)!;
        var lockedFor = (TimeSpan)loginLock.GetField("LockedFor", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        Assert.Contains($"muss bis zu {lockedFor.TotalMinutes} Minuten warten.", Notice);
    }

    [Fact]
    public void ChosenAnswer_GoesWithTheAttempt() =>
        Assert.Contains($"Welche Antwort du gewählt hast und wie lange du dafür gebraucht hast, löscht Edvaniq nach {Attempt.RetentionDays} Tagen.", Notice);

    [Fact]
    public void UnconfirmedAccount_GoesWithTheSweep() =>
        Assert.Contains($"löscht Edvaniq das Konto nach etwa {AccountSweep.UnconfirmedFor.TotalDays} Tagen.", Notice);

    [Fact]
    public void UnusedAccount_GoesWithTheSweep()
    {
        Assert.Contains($"sie kommt nicht innerhalb von {AccountRetention.ApprovalDays} Tagen, löscht Edvaniq das Konto.", Notice);
        Assert.Contains($"Meldest du dich {AccountRetention.UnusedMonths} Monate lang nicht an, löscht Edvaniq dein Konto.", Notice);
        Assert.Contains($"Mindestens {AccountRetention.NoticeDays} Tage vorher bekommst du eine Mail.", Notice);
        Assert.Contains($"ein ungenutztes frühestens nach {AccountRetention.UnreachableMonths} Monaten.", Notice);
    }

    [Fact]
    public void DeletedAccount_IsRememberedAsLongAsItsMarkers()
    {
        Assert.Equal(DeletionTracker.CompletedFor, new MessagingOptions().DeletedUserRetention);
        Assert.Contains($"merkt sich Edvaniq noch etwa {DeletionTracker.CompletedFor.TotalDays} Tage, dass es das Konto gab", Notice);
    }

    [Fact]
    public void AiRequests_AreKeptUntilTheRollup() =>
        Assert.Contains($"Zu jeder KI-Anfrage speichert Edvaniq etwa {AiUsageRollup.KeepDays} Tage lang", Notice);
}