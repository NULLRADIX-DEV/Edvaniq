using Edvaniq.BuildingBlocks.Application;
using Edvaniq.BuildingBlocks.Infrastructure;
using Edvaniq.Services.Identity.Domain;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Edvaniq.Services.Identity.Infrastructure;

// The service's own database. Every change to the model needs a migration
// (docs/service-internals.md#datenbank-und-migrationen).
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options, ICurrentUser currentUser)
    : ServiceDbContext(options, currentUser)
{
    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<InviteCode> InviteCodes => Set<InviteCode>();

    public DbSet<OutgoingMail> OutgoingMails => Set<OutgoingMail>();

    public DbSet<AccountToken> AccountTokens => Set<AccountToken>();

    public DbSet<DeletionOperation> DeletionOperations => Set<DeletionOperation>();

    // MySQL quotes the address in a duplicate key error, EF would log it.
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.SaveChangesFailed));

    protected override void ConfigureModel(ModelBuilder modelBuilder)
    {
        var account = modelBuilder.Entity<Account>();
        account.Property(item => item.Name).HasMaxLength(Account.NameMaxLength);
        account.Property(item => item.PasswordHash).HasMaxLength(Account.PasswordHashMaxLength);
        account.HasIndex(item => item.Name).IsUnique();

        // #244: user accounts. Every new column takes a default or null, so the previous release still writes its team
        // accounts after the migration.
        account.Property(item => item.Kind).HasConversion<string>().HasMaxLength(16).HasDefaultValue(AccountKind.Team);
        account.Property(item => item.Status).HasConversion<string>().HasMaxLength(16).HasDefaultValue(AccountStatus.Active);
        account.Property(item => item.Email).HasMaxLength(AccountEmail.MaxLength);
        account.Property(item => item.Pseudonym).HasMaxLength(Account.PseudonymMaxLength);
        account.HasIndex(item => item.Email).IsUnique();

        // #1278: not unique, only the confirmed address is held.
        account.Property(item => item.PendingEmail).HasMaxLength(AccountEmail.MaxLength);

        // #261: the versions of the legal texts agreed to at registration.
        account.Property(item => item.TermsVersion).HasMaxLength(Account.LegalVersionMaxLength);
        account.Property(item => item.PrivacyVersion).HasMaxLength(Account.LegalVersionMaxLength);

        // #245: invitation codes, only their hash. The status is computed from the two times.
        var invite = modelBuilder.Entity<InviteCode>();
        invite.Property(item => item.Label).HasMaxLength(InviteCode.LabelLength);
        invite.Property(item => item.CodeHash).HasMaxLength(64);
        invite.Ignore(item => item.Status);
        invite.HasIndex(item => item.Label).IsUnique();
        invite.HasIndex(item => item.CodeHash).IsUnique();

        // #248: system mails on their way, gone with their account.
        var mail = modelBuilder.Entity<OutgoingMail>();
        mail.Property(item => item.Kind).HasConversion<string>().HasMaxLength(32);
        mail.Ignore(item => item.ExpiresAt);
        mail.HasOne<Account>().WithMany().HasForeignKey(item => item.AccountId).OnDelete(DeleteBehavior.Cascade);
        mail.HasIndex(item => item.DueAt);
        mail.HasIndex(item => item.CreatedAt);

        // #248: the hash of the token of a link in a mail, gone with its account.
        var token = modelBuilder.Entity<AccountToken>();
        token.Property(item => item.Purpose).HasConversion<string>().HasMaxLength(32);
        token.Property(item => item.Hash).HasMaxLength(AccountToken.HashLength);
        token.HasIndex(item => item.Hash).IsUnique();
        token.HasIndex(item => new { item.AccountId, item.Purpose, item.CreatedAt });
        token.HasOne<Account>().WithMany().HasForeignKey(item => item.AccountId).OnDelete(DeleteBehavior.Cascade);

        // #535: outlives its account, so no foreign key to it.
        var deletion = modelBuilder.Entity<DeletionOperation>();
        deletion.Property(item => item.UserId).HasMaxLength(DeletionOperation.UserIdLength);
        deletion.Property(item => item.UserHash).HasMaxLength(DeletionOperation.HashLength);
        deletion.Property(item => item.Trigger).HasConversion<string>().HasMaxLength(16);
        deletion.HasIndex(item => item.CompletedAt);
        deletion.HasMany(item => item.Confirmations).WithOne().HasForeignKey(item => item.OperationId).OnDelete(DeleteBehavior.Cascade);
        var confirmation = modelBuilder.Entity<DeletionConfirmation>();
        confirmation.ToTable("DeletionConfirmations");
        confirmation.HasKey(item => new { item.OperationId, item.Service });
        confirmation.Property(item => item.Service).HasMaxLength(DeletionConfirmation.ServiceMaxLength);
    }
}