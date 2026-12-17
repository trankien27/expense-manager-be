namespace ChiTieu.Domain;

public sealed class Fund
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public Guid OwnerId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class FundMember
{
    public Guid FundId { get; set; }
    public Guid UserId { get; set; }
    public required string Role { get; set; }
    public DateTimeOffset JoinedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class FundInvitation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FundId { get; set; }
    public Guid CreatedBy { get; set; }
    public required string Username { get; set; }
    public required string Role { get; set; }
    public required string TokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class MoneyAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FundId { get; set; }
    public required string Name { get; set; }
    public required string Kind { get; set; }
    public long OpeningBalance { get; set; }
    public DateOnly OpeningOn { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
}

public sealed class Category
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FundId { get; set; }
    public Guid? ParentId { get; set; }
    public required string Name { get; set; }
    public required string Kind { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
}

public sealed class Transaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FundId { get; set; }
    public required string Kind { get; set; }
    public Guid AccountId { get; set; }
    public Guid? TargetAccountId { get; set; }
    public Guid? CategoryId { get; set; }
    public long Amount { get; set; }
    public DateOnly OccurredOn { get; set; }
    public string Note { get; set; } = "";
    public string NormalizedNote { get; set; } = "";
    public Guid CreatedBy { get; set; }
    public Guid UpdatedBy { get; set; }
    public Guid? DeletedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }
    public int Version { get; set; } = 1;
}

public sealed class TransactionCreation
{
    public Guid FundId { get; set; }
    public Guid UserId { get; set; }
    public Guid RequestId { get; set; }
    public Guid TransactionId { get; set; }
    public required string Fingerprint { get; set; }
}
