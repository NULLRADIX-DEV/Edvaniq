using Edvaniq.BuildingBlocks.Infrastructure.Export;
using Edvaniq.Services.Identity.Domain;

namespace Edvaniq.Services.Identity.Infrastructure;

internal sealed class IdentityExport : ExportPlan
{
    public IdentityExport()
    {
        Table<Account>("Konto", user =>
        {
            var id = Guid.Parse(user);
            return account => account.Id == id;
        });
        Table<OutgoingMail>("E-Mails der letzten 24 Stunden", user =>
        {
            var id = Guid.Parse(user);
            return mail => mail.AccountId == id;
        });

        LeaveOutColumn<Account>(nameof(Account.PasswordHash), "opens the account to whoever cracks it");
        LeaveOut<AccountToken>("only the hash of a link in a mail, OutgoingMail says when one went out");
        LeaveOut<DeletionOperation>("only of accounts that are already gone, then a hash and times");
        LeaveOut<DeletionConfirmation>("which service confirmed a deletion, goes with its operation");
        LeaveOut<InviteCode>("the operator's codes, nothing says who redeemed one");
    }
}