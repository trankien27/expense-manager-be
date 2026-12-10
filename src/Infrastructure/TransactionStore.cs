using ChiTieu.Application;
using ChiTieu.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ChiTieu.Infrastructure;

public sealed class TransactionStore(LedgerDb db) : ITransactionStore
{
    public async Task<ILedgerChange> Lock(Guid fundId, CancellationToken ct) => new FundChange(await db.LockFund(fundId, ct));
    public Task<string?> Role(Guid fundId, Guid userId, CancellationToken ct) => db.FundRole(fundId, userId, ct);
    public Task<TransactionCreation?> Creation(Guid fundId, Guid userId, Guid requestId, CancellationToken ct) =>
        db.Creations.FindAsync([fundId, userId, requestId], ct).AsTask();
    public Task<Transaction?> Transaction(Guid fundId, Guid id, CancellationToken ct) =>
        db.Transactions.SingleOrDefaultAsync(row => row.FundId == fundId && row.Id == id, ct);
    public async Task<IReadOnlyList<MoneyAccount>> Accounts(Guid fundId, Guid source, Guid? target, CancellationToken ct) =>
        await db.Accounts.Where(row => row.FundId == fundId && (row.Id == source || row.Id == target)).ToListAsync(ct);
    public Task<Category?> Category(Guid fundId, Guid id, CancellationToken ct) =>
        db.Categories.SingleOrDefaultAsync(row => row.FundId == fundId && row.Id == id, ct);

    public void Add(Transaction row, TransactionCreation creation)
    {
        db.Transactions.Add(row);
        db.Creations.Add(creation);
    }

    public Task Save(CancellationToken ct) => db.SaveChangesAsync(ct);

    private sealed class FundChange(IDbContextTransaction transaction) : ILedgerChange
    {
        public Task Commit(CancellationToken ct) => transaction.CommitAsync(ct);
        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}

public static class FundQueries
{
    public static async Task<string?> FundRole(this LedgerDb db, Guid fundId, Guid userId, CancellationToken ct)
    {
        var owner = await db.Funds.Where(fund => fund.Id == fundId)
            .Select(fund => (Guid?)fund.OwnerId).SingleOrDefaultAsync(ct);
        if (owner == userId)
            return "owner";
        return owner is null ? null : await db.Members.Where(row => row.FundId == fundId && row.UserId == userId)
            .Select(row => row.Role).SingleOrDefaultAsync(ct);
    }

    public static async Task<IDbContextTransaction> LockFund(this LedgerDb db, Guid fundId, CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT "Id" FROM funds WHERE "Id" = {fundId} FOR UPDATE""", ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }
}
