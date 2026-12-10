using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChiTieu.Domain;

namespace ChiTieu.Application;

public interface ITransactionStore
{
    Task<ILedgerChange> Lock(Guid fundId, CancellationToken ct);
    Task<string?> Role(Guid fundId, Guid userId, CancellationToken ct);
    Task<TransactionCreation?> Creation(Guid fundId, Guid userId, Guid requestId, CancellationToken ct);
    Task<Transaction?> Transaction(Guid fundId, Guid id, CancellationToken ct);
    Task<IReadOnlyList<MoneyAccount>> Accounts(Guid fundId, Guid source, Guid? target, CancellationToken ct);
    Task<Category?> Category(Guid fundId, Guid id, CancellationToken ct);
    void Add(Transaction row, TransactionCreation creation);
    Task Save(CancellationToken ct);
}

public interface ILedgerChange : IAsyncDisposable
{
    Task Commit(CancellationToken ct);
}

public sealed record TransactionInput(Guid? RequestId, string? Kind, string? Amount, Guid AccountId,
    Guid? TargetAccountId, Guid? CategoryId, DateOnly OccurredOn, string? Note);

public sealed record LedgerError(string Code, string Message, string? Field = null);
public sealed record TransactionResult(Transaction? Row = null, Guid? ReplayedId = null, LedgerError? Error = null);

public sealed class TransactionWriter(ITransactionStore store)
{
    public async Task<TransactionResult> Create(Guid fundId, Guid userId, TransactionInput input, CancellationToken ct)
    {
        if (input.RequestId is not { } requestId || requestId == Guid.Empty)
            return Fail("invalid_input", "Thiếu mã yêu cầu lưu giao dịch.", "requestId");
        if (Validate(input, out var amount, out var note) is { } invalid)
            return new(Error: invalid);

        await using var change = await store.Lock(fundId, ct);
        if (await CheckAccess(fundId, userId, ct) is { } denied)
            return denied;
        var fingerprint = Fingerprint(input, amount, note);
        var creation = await store.Creation(fundId, userId, requestId, ct);
        if (creation is not null)
            return creation.Fingerprint == fingerprint
                ? new(ReplayedId: creation.TransactionId)
                : Fail("request_conflict", "Mã lưu này đã được dùng cho giao dịch khác.");
        if (await ValidateReferences(fundId, input, null, ct) is { } referenceError)
            return Fail("invalid_input", referenceError);

        var row = new Transaction { FundId = fundId, Kind = input.Kind!, CreatedBy = userId };
        Assign(row, input, amount, note, userId);
        store.Add(row, new TransactionCreation
        {
            FundId = fundId, UserId = userId, RequestId = requestId, TransactionId = row.Id, Fingerprint = fingerprint
        });
        await store.Save(ct);
        await change.Commit(ct);
        return new(Row: row);
    }

    public async Task<TransactionResult> Change(Guid fundId, Guid userId, Guid id, int? version, TransactionInput? input, CancellationToken ct)
    {
        await using var change = await store.Lock(fundId, ct);
        if (await CheckAccess(fundId, userId, ct) is { } denied)
            return denied;
        if (version is null)
            return Fail("version_required", "Thiếu phiên bản giao dịch.");
        var row = await store.Transaction(fundId, id, ct);
        if (row is null)
            return Fail("not_found", "Không tìm thấy dữ liệu.");
        if (row.DeletedAt.HasValue || version != row.Version)
            return Fail("version_changed", "Giao dịch đã thay đổi. Hãy tải lại danh sách.");
        if (input is null)
        {
            row.DeletedAt = DateTimeOffset.UtcNow;
            row.DeletedBy = userId;
            row.UpdatedAt = row.DeletedAt.Value;
            row.UpdatedBy = userId;
        }
        else
        {
            if (Validate(input, out var amount, out var note) is { } invalid)
                return new(Error: invalid);
            if (await ValidateReferences(fundId, input, row, ct) is { } referenceError)
                return Fail("invalid_input", referenceError);
            Assign(row, input, amount, note, userId);
        }
        row.Version++;
        await store.Save(ct);
        await change.Commit(ct);
        return new(Row: row);
    }

    private async Task<TransactionResult?> CheckAccess(Guid fundId, Guid userId, CancellationToken ct)
    {
        var role = await store.Role(fundId, userId, ct);
        return role is null ? Fail("not_found", "Không tìm thấy dữ liệu.") :
            LedgerRules.CanWrite(role) ? null : Fail("forbidden", "Bạn không có quyền thực hiện thao tác này.");
    }

    private async Task<string?> ValidateReferences(Guid fundId, TransactionInput input, Transaction? previous, CancellationToken ct)
    {
        var accounts = await store.Accounts(fundId, input.AccountId, input.TargetAccountId, ct);
        var category = input.CategoryId is { } id ? await store.Category(fundId, id, ct) : null;
        return LedgerRules.ValidateReferences(input.Kind!, input.OccurredOn,
            accounts.FirstOrDefault(row => row.Id == input.AccountId),
            accounts.FirstOrDefault(row => row.Id == input.TargetAccountId),
            category, input.TargetAccountId, input.CategoryId, previous);
    }

    private static LedgerError? Validate(TransactionInput input, out long amount, out string note)
    {
        note = input.Note?.Trim() ?? "";
        if (!LedgerRules.TryAmount(input.Amount, false, out amount))
            return new("invalid_input", "Số tiền phải là số nguyên VND dương.", "amount");
        if (!LedgerRules.IsTransactionKind(input.Kind))
            return new("invalid_input", "Loại giao dịch không hợp lệ.", "kind");
        if (note.Length > 250 || LedgerRules.NormalizeNote(note).Length > 250)
            return new("invalid_input", "Ghi chú dài tối đa 250 ký tự.", "note");
        return null;
    }

    private static void Assign(Transaction row, TransactionInput input, long amount, string note, Guid userId)
    {
        row.Kind = input.Kind!;
        row.AccountId = input.AccountId;
        row.TargetAccountId = input.TargetAccountId;
        row.CategoryId = input.CategoryId;
        row.Amount = amount;
        row.OccurredOn = input.OccurredOn;
        row.Note = note;
        row.NormalizedNote = LedgerRules.NormalizeNote(note);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.UpdatedBy = userId;
    }

    private static string Fingerprint(TransactionInput input, long amount, string note)
    {
        var payload = JsonSerializer.Serialize(new
        {
            input.Kind, amount, input.AccountId, input.TargetAccountId, input.CategoryId, input.OccurredOn, note
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static TransactionResult Fail(string code, string message, string? field = null) =>
        new(Error: new(code, message, field));
}
