using System.Data;
using System.Globalization;
using ChiTieu.Application;
using ChiTieu.Domain;
using ChiTieu.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static ChiTieu.Api.ApiResponses;

namespace ChiTieu.Api;

internal static class LedgerEndpoints
{
    public static void MapLedger(this RouteGroupBuilder api)
    {
        var fund = api.MapGroup("/funds/{fundId:guid}").RequireAuthorization();
        fund.MapGet("/transactions", ListTransactions);
        fund.MapPost("/transactions", CreateTransaction);
        fund.MapGet("/transactions/{id:guid}", GetTransaction);
        fund.MapPatch("/transactions/{id:guid}", UpdateTransaction);
        fund.MapDelete("/transactions/{id:guid}", DeleteTransaction);
        fund.MapPost("/transaction-suggestions", Suggest);
        fund.MapGet("/summary", Summary);
        fund.MapGet("/reports/monthly", Monthly);
        fund.MapGet("/reports/recurring", Recurring);
    }

    private static IQueryable<Transaction> Active(LedgerDb db, Guid fundId) =>
        db.Transactions.Where(row => row.FundId == fundId && row.DeletedAt == null);

    private static bool TryMonth(string value, out DateOnly first) =>
        DateOnly.TryParseExact(value + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out first)
        && first.Year is >= 1900 and <= 9998;

    private static async Task<IResult> ListTransactions(Guid fundId, string? month, string? kind, Guid? accountId,
        Guid? categoryId, bool? includeChildren, string? cursor, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (await db.FundRole(fundId, http.UserId(), ct) is null)
            return Missing();
        var rows = Active(db, fundId);
        if (month is not null)
        {
            if (!TryMonth(month, out var first))
                return Invalid("Tháng phải có dạng YYYY-MM.");
            var end = first.AddMonths(1);
            rows = rows.Where(row => row.OccurredOn >= first && row.OccurredOn < end);
        }
        if (kind is not null)
        {
            if (!LedgerRules.IsTransactionKind(kind))
                return Invalid("Loại giao dịch không hợp lệ.");
            rows = rows.Where(row => row.Kind == kind);
        }
        if (accountId.HasValue)
            rows = rows.Where(row => row.AccountId == accountId || row.TargetAccountId == accountId);
        if (categoryId.HasValue)
        {
            if (includeChildren == true)
            {
                var childIds = await db.Categories
                    .Where(row => row.FundId == fundId && row.ParentId == categoryId.Value)
                    .Select(row => row.Id)
                    .ToListAsync(ct);
                rows = childIds.Count > 0
                    ? rows.Where(row => row.CategoryId == categoryId.Value || (row.CategoryId.HasValue && childIds.Contains(row.CategoryId.Value)))
                    : rows.Where(row => row.CategoryId == categoryId.Value);
            }
            else
            {
                rows = rows.Where(row => row.CategoryId == categoryId.Value);
            }
        }
        if (cursor is not null)
        {
            var parts = cursor.Split('_', 2);
            if (parts.Length != 2 || !DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date) || !Guid.TryParse(parts[1], out var id))
                return Invalid("Trang giao dịch không hợp lệ.");
            rows = rows.Where(row => row.OccurredOn < date || (row.OccurredOn == date && row.Id.CompareTo(id) < 0));
        }
        const int size = 30;
        var page = await rows.OrderByDescending(row => row.OccurredOn).ThenByDescending(row => row.Id).Take(size + 1).ToListAsync(ct);
        var next = page.Count > size
            ? FormattableString.Invariant($"{page[size - 1].OccurredOn:yyyy-MM-dd}_{page[size - 1].Id}")
            : null;
        return Results.Ok(new { items = page.Take(size).Select(TransactionResponse), nextCursor = next });
    }

    private static async Task<IResult> GetTransaction(Guid fundId, Guid id, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (await db.FundRole(fundId, http.UserId(), ct) is null)
            return Missing();
        var row = await Active(db, fundId).SingleOrDefaultAsync(row => row.Id == id, ct);
        if (row is null)
            return Missing();
        http.Response.Headers.ETag = EntityTag(row);
        return Results.Ok(TransactionResponse(row));
    }

    private static async Task<IResult> CreateTransaction(Guid fundId, TransactionInput input, HttpContext http,
        TransactionWriter writer, CancellationToken ct)
    {
        var result = await writer.Create(fundId, http.UserId(), input, ct);
        if (result.Error is { } error)
            return TransactionError(error);
        if (result.ReplayedId is { } id)
            return Results.Ok(new { id, replayed = true });
        http.Response.Headers.ETag = EntityTag(result.Row!);
        return Results.Json(TransactionResponse(result.Row!), statusCode: 201);
    }

    private static Task<IResult> UpdateTransaction(Guid fundId, Guid id, TransactionInput input, HttpContext http,
        TransactionWriter writer, CancellationToken ct) => ChangeTransaction(fundId, id, input, http, writer, ct);

    private static Task<IResult> DeleteTransaction(Guid fundId, Guid id, HttpContext http, TransactionWriter writer,
        CancellationToken ct) => ChangeTransaction(fundId, id, null, http, writer, ct);

    private static async Task<IResult> ChangeTransaction(Guid fundId, Guid id, TransactionInput? input, HttpContext http,
        TransactionWriter writer, CancellationToken ct)
    {
        var match = http.Request.Headers.IfMatch.ToString();
        int? version = match.Length == 0 ? null
            : int.TryParse(match.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
              && match == FormattableString.Invariant($"\"{parsed}\"") ? parsed : -1;
        var result = await writer.Change(fundId, http.UserId(), id, version, input, ct);
        if (result.Error is { } error)
            return TransactionError(error);
        if (input is null)
            return Results.NoContent();
        http.Response.Headers.ETag = EntityTag(result.Row!);
        return Results.Ok(TransactionResponse(result.Row!));
    }

    private static IResult TransactionError(LedgerError error)
    {
        var status = error.Code switch
        {
            "forbidden" => 403,
            "not_found" => 404,
            "request_conflict" => 409,
            "version_changed" => 412,
            "version_required" => 428,
            _ => 400
        };
        return Error(status, error.Code, error.Message, error.Field);
    }

    private static string EntityTag(Transaction row) => FormattableString.Invariant($"\"{row.Version}\"");
    private static object TransactionResponse(Transaction row) => new
    {
        row.Id, row.Kind, row.AccountId, row.TargetAccountId, row.CategoryId,
        amount = Money(row.Amount), row.OccurredOn, row.Note, row.Version, row.CreatedBy, row.UpdatedAt
    };

    private static async Task<IResult> Suggest(Guid fundId, SuggestionInput input, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (await db.FundRole(fundId, http.UserId(), ct) is null)
            return Missing();
        if (!LedgerRules.IsCategoryKind(input.Kind) || input.Note is null || input.Note.Length > 250)
            return Invalid("Kiểm tra loại giao dịch và ghi chú.");
        var note = LedgerRules.NormalizeNote(input.Note);
        var matches = note.Length == 0 ? [] : await (
            from row in Active(db, fundId)
            join category in db.Categories.Where(category => category.FundId == fundId && category.ArchivedAt == null)
                on row.CategoryId equals category.Id
            where row.Kind == input.Kind && row.NormalizedNote == note
            orderby row.OccurredOn descending, row.CreatedAt descending, row.Id descending
            select category.Id).Take(50).ToListAsync(ct);
        var (suggestedCategoryId, autoFill) = LedgerRules.Suggest(matches);
        return Results.Ok(new { suggestedCategoryId, autoFill });
    }

    private static async Task<IResult> Summary(Guid fundId, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (await db.FundRole(fundId, http.UserId(), ct) is null)
            return Missing();
        var today = LedgerRules.Today;
        var active = Active(db, fundId).Where(row => row.OccurredOn <= today);
        var accounts = await db.Accounts.Where(row => row.FundId == fundId).OrderBy(row => row.Name)
            .Select(account => new
            {
                account.Id, account.Name, account.Kind, account.ArchivedAt,
                Balance = (decimal)account.OpeningBalance
                    + active.Where(row => row.AccountId == account.Id && row.Kind == "income").Sum(row => (decimal)row.Amount)
                    - active.Where(row => row.AccountId == account.Id && row.Kind != "income").Sum(row => (decimal)row.Amount)
                    + active.Where(row => row.TargetAccountId == account.Id).Sum(row => (decimal)row.Amount)
            }).ToListAsync(ct);
        var totals = await Totals(active, ct);
        await snapshot.CommitAsync(ct);
        return Results.Ok(new
        {
            asOf = today,
            accounts = accounts.Select(row => new { row.Id, row.Name, row.Kind, row.ArchivedAt, balance = Money(row.Balance) }),
            totalBalance = Money(accounts.Sum(row => row.Balance)), totalIncome = Money(totals.Income), totalExpense = Money(totals.Expense)
        });
    }

    private static async Task<IResult> Monthly(Guid fundId, string month, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (!TryMonth(month, out var current))
            return Invalid("Tháng phải có dạng YYYY-MM.");
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (await db.FundRole(fundId, http.UserId(), ct) is null)
            return Missing();
        var today = LedgerRules.Today;
        var currentEnd = current.AddMonths(1);
        var active = Active(db, fundId);
        var rows = active.Where(row => row.OccurredOn >= current && row.OccurredOn < currentEnd);
        var totals = await Totals(rows, ct);
        var breakdown = await Expenses(rows, ct);
        var previous = current.AddMonths(-1);
        var truncated = today.Year == current.Year && today.Month == current.Month;
        var previousEnd = truncated ? previous.AddDays(Math.Min(today.Day, DateTime.DaysInMonth(previous.Year, previous.Month))) : current;
        var previousRows = active.Where(row => row.OccurredOn >= previous && row.OccurredOn < previousEnd);
        var previousTotals = await Totals(previousRows, ct);
        var previousBreakdown = await Expenses(previousRows, ct);
        var categories = await db.Categories.Where(row => row.FundId == fundId).ToDictionaryAsync(row => row.Id, ct);
        string CategoryName(Guid? id) => id.HasValue && categories.TryGetValue(id.Value, out var cat) ? cat.Name : "Không phân loại";
        Guid? CategoryParent(Guid? id) => id.HasValue && categories.TryGetValue(id.Value, out var cat) ? cat.ParentId : null;
        var currentAmounts = breakdown.ToDictionary(row => row.CategoryId ?? Guid.Empty, row => row.Amount);
        var previousAmounts = previousBreakdown.ToDictionary(row => row.CategoryId ?? Guid.Empty, row => row.Amount);
        var changes = currentAmounts.Keys.Union(previousAmounts.Keys).Select(key =>
        {
            var difference = currentAmounts.GetValueOrDefault(key) - previousAmounts.GetValueOrDefault(key);
            var categoryId = key == Guid.Empty ? (Guid?)null : key;
            return new { categoryId, name = CategoryName(categoryId), difference };
        }).Where(row => row.difference != 0).OrderByDescending(row => Math.Abs(row.difference))
            .ThenBy(row => row.name).Take(3).Select(row => new { row.categoryId, row.name, difference = Money(row.difference) });
        await snapshot.CommitAsync(ct);
        return Results.Ok(new
        {
            month, totalIncome = Money(totals.Income), totalExpense = Money(totals.Expense),
            net = Money(totals.Income - totals.Expense),
            expenseByCategory = breakdown.Select(row => new { row.CategoryId, parentId = CategoryParent(row.CategoryId), name = CategoryName(row.CategoryId), amount = Money(row.Amount) }),
            comparison = new
            {
                previousMonth = previous.ToString("yyyy-MM", CultureInfo.InvariantCulture), partialMonth = truncated,
                previousExpense = Money(previousTotals.Expense), difference = Money(totals.Expense - previousTotals.Expense), changes
            }
        });
    }

    private static async Task<IResult> Recurring(Guid fundId, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (await db.FundRole(fundId, http.UserId(), ct) is null)
            return Missing();
        var today = LedgerRules.Today;
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(-5);
        var rows = await Active(db, fundId)
            .Where(row => row.Kind == "expense" && row.NormalizedNote != "" && row.OccurredOn >= first && row.OccurredOn <= today)
            .OrderByDescending(row => row.OccurredOn).ThenByDescending(row => row.CreatedAt)
            .Select(row => new { row.NormalizedNote, row.CategoryId, row.Note, row.Amount, row.OccurredOn }).ToListAsync(ct);
        var recurring = rows.GroupBy(row => new { row.NormalizedNote, row.CategoryId })
            .Select(group => new { last = group.First(), months = group.Select(row => (row.OccurredOn.Year, row.OccurredOn.Month)).Distinct().Count() })
            .Where(row => row.months >= 3).OrderByDescending(row => row.months).ThenByDescending(row => row.last.OccurredOn)
            .Take(10).Select(row => new { row.last.Note, row.last.CategoryId, row.months, lastAmount = Money(row.last.Amount), lastDate = row.last.OccurredOn });
        return Results.Ok(recurring);
    }

    private static async Task<(decimal Income, decimal Expense)> Totals(IQueryable<Transaction> query, CancellationToken ct)
    {
        var totals = await query.Where(row => row.Kind != "transfer").GroupBy(row => row.Kind)
            .Select(group => new { Kind = group.Key, Amount = group.Sum(row => (decimal)row.Amount) }).ToDictionaryAsync(row => row.Kind, row => row.Amount, ct);
        return (totals.GetValueOrDefault("income"), totals.GetValueOrDefault("expense"));
    }

    private static async Task<IEnumerable<ExpenseGroup>> Expenses(IQueryable<Transaction> query, CancellationToken ct)
    {
        var rows = await query.Where(row => row.Kind == "expense").GroupBy(row => row.CategoryId)
            .Select(group => new { CategoryId = group.Key, Amount = group.Sum(row => (decimal)row.Amount) })
            .OrderByDescending(row => row.Amount).ThenBy(row => row.CategoryId).ToListAsync(ct);
        return rows.Select(row => new ExpenseGroup(row.CategoryId, row.Amount));
    }

    private sealed record ExpenseGroup(Guid? CategoryId, decimal Amount);
    private sealed record SuggestionInput(string? Kind, string? Note);
}
