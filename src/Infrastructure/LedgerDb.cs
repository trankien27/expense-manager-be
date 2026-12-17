using ChiTieu.Domain;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ChiTieu.Infrastructure;

public sealed class LedgerUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = "";
}

public sealed class MobileRefreshToken
{
    public Guid Id { get; set; }
    public Guid FamilyId { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class LedgerDb(DbContextOptions<LedgerDb> options)
    : IdentityDbContext<LedgerUser, IdentityRole<Guid>, Guid>(options), IDataProtectionKeyContext
{
    public DbSet<Fund> Funds => Set<Fund>();
    public DbSet<FundMember> Members => Set<FundMember>();
    public DbSet<FundInvitation> Invitations => Set<FundInvitation>();
    public DbSet<MoneyAccount> Accounts => Set<MoneyAccount>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<TransactionCreation> Creations => Set<TransactionCreation>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<MobileRefreshToken> MobileRefreshTokens => Set<MobileRefreshToken>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<LedgerUser>().ToTable("users").Property(user => user.DisplayName).HasMaxLength(100);
        model.Entity<DataProtectionKey>().ToTable("data_protection_keys");
        model.Entity<MobileRefreshToken>(token =>
        {
            token.ToTable("mobile_refresh_tokens");
            token.HasKey(row => row.Id);
            token.HasIndex(row => row.TokenHash).IsUnique();
            token.HasIndex(row => row.FamilyId);
            token.HasIndex(row => row.UserId);
            token.Property(row => row.TokenHash).HasMaxLength(64);
            token.HasOne<LedgerUser>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<Fund>(fund =>
        {
            fund.ToTable("funds");
            fund.Property(row => row.Name).HasMaxLength(100);
            fund.HasOne<LedgerUser>().WithMany().HasForeignKey(row => row.OwnerId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<FundMember>(member =>
        {
            member.ToTable("fund_members", table => table.HasCheckConstraint("ck_member_role", "\"Role\" IN ('viewer', 'editor')"));
            member.HasKey(row => new { row.FundId, row.UserId });
            member.HasIndex(row => row.UserId);
            member.HasOne<Fund>().WithMany().HasForeignKey(row => row.FundId);
            member.HasOne<LedgerUser>().WithMany().HasForeignKey(row => row.UserId);
        });
        model.Entity<FundInvitation>(invite =>
        {
            invite.ToTable("fund_invitations", table => table.HasCheckConstraint("ck_invite_role", "\"Role\" IN ('viewer', 'editor')"));
            invite.HasIndex(row => row.TokenHash).IsUnique();
            invite.Property(row => row.TokenHash).HasMaxLength(64);
            invite.Property(row => row.Username).HasMaxLength(50);
            invite.HasOne<Fund>().WithMany().HasForeignKey(row => row.FundId);
            invite.HasOne<LedgerUser>().WithMany().HasForeignKey(row => row.CreatedBy);
        });
        model.Entity<MoneyAccount>(account =>
        {
            account.ToTable("money_accounts", table => table.HasCheckConstraint("ck_account_kind", "\"Kind\" IN ('bank', 'cash')"));
            account.HasAlternateKey(row => new { row.FundId, row.Id });
            account.Property(row => row.Name).HasMaxLength(100);
            account.HasOne<Fund>().WithMany().HasForeignKey(row => row.FundId);
        });
        model.Entity<Category>(category =>
        {
            category.ToTable("categories", table =>
            {
                table.HasCheckConstraint("ck_category_kind", "\"Kind\" IN ('income', 'expense')");
                table.HasCheckConstraint("ck_category_parent_not_self", "\"ParentId\" IS NULL OR \"ParentId\" <> \"Id\"");
            });
            category.HasAlternateKey(row => new { row.FundId, row.Id });
            category.HasIndex(row => new { row.FundId, row.Kind, row.Name }).IsUnique().HasFilter("\"ArchivedAt\" IS NULL");
            category.HasIndex(row => new { row.FundId, row.ParentId });
            category.Property(row => row.Name).HasMaxLength(100);
            category.HasOne<Fund>().WithMany().HasForeignKey(row => row.FundId);
            category.HasOne<Category>().WithMany().HasForeignKey(row => new { row.FundId, row.ParentId })
                .HasPrincipalKey(row => new { row.FundId, row.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<Transaction>(transaction =>
        {
            transaction.ToTable("transactions", table =>
            {
                table.HasCheckConstraint("ck_transaction_amount", "\"Amount\" > 0");
                table.HasCheckConstraint("ck_transaction_kind", """
                    ("Kind" IN ('income', 'expense') AND "TargetAccountId" IS NULL)
                    OR ("Kind" = 'transfer' AND "TargetAccountId" IS NOT NULL AND "AccountId" <> "TargetAccountId" AND "CategoryId" IS NULL)
                    """);
            });
            transaction.HasAlternateKey(row => new { row.FundId, row.Id });
            transaction.HasIndex(row => new { row.FundId, row.OccurredOn, row.Id }).IsDescending(false, true, true)
                .HasFilter("\"DeletedAt\" IS NULL");
            transaction.HasIndex(row => new { row.FundId, row.AccountId, row.OccurredOn });
            transaction.HasIndex(row => new { row.FundId, row.TargetAccountId, row.OccurredOn });
            transaction.HasIndex(row => new { row.FundId, row.Kind, row.NormalizedNote, row.OccurredOn })
                .HasFilter("\"DeletedAt\" IS NULL");
            transaction.Property(row => row.Note).HasMaxLength(250);
            transaction.Property(row => row.NormalizedNote).HasMaxLength(250);
            transaction.HasOne<MoneyAccount>().WithMany().HasForeignKey(row => new { row.FundId, row.AccountId })
                .HasPrincipalKey(row => new { row.FundId, row.Id }).OnDelete(DeleteBehavior.Restrict);
            transaction.HasOne<MoneyAccount>().WithMany().HasForeignKey(row => new { row.FundId, row.TargetAccountId })
                .HasPrincipalKey(row => new { row.FundId, row.Id }).OnDelete(DeleteBehavior.Restrict);
            transaction.HasOne<Category>().WithMany().HasForeignKey(row => new { row.FundId, row.CategoryId })
                .HasPrincipalKey(row => new { row.FundId, row.Id }).OnDelete(DeleteBehavior.Restrict);
            transaction.HasOne<LedgerUser>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.Restrict);
            transaction.HasOne<LedgerUser>().WithMany().HasForeignKey(row => row.UpdatedBy).OnDelete(DeleteBehavior.Restrict);
            transaction.HasOne<LedgerUser>().WithMany().HasForeignKey(row => row.DeletedBy).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<TransactionCreation>(creation =>
        {
            creation.ToTable("transaction_creations");
            creation.HasKey(row => new { row.FundId, row.UserId, row.RequestId });
            creation.Property(row => row.Fingerprint).HasMaxLength(64);
            creation.HasOne<Transaction>().WithMany().HasForeignKey(row => new { row.FundId, row.TransactionId })
                .HasPrincipalKey(row => new { row.FundId, row.Id });
        });
    }
}
