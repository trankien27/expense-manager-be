using System.Security.Cryptography;
using ChiTieu.Application;
using ChiTieu.Domain;
using ChiTieu.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static ChiTieu.Api.ApiResponses;

namespace ChiTieu.Api;

internal static class FundEndpoints
{
    public static void MapFunds(this RouteGroupBuilder api)
    {
        var funds = api.MapGroup("/funds").RequireAuthorization();
        funds.MapGet("", ListFunds);
        funds.MapPost("", CreateFund);
        var fund = funds.MapGroup("/{fundId:guid}");
        fund.MapPatch("", UpdateFund);
        fund.MapGet("/accounts", ListAccounts);
        fund.MapPost("/accounts", CreateAccount);
        fund.MapPatch("/accounts/{id:guid}", UpdateAccount);
        fund.MapGet("/categories", ListCategories);
        fund.MapPost("/categories", CreateCategory);
        fund.MapPatch("/categories/{id:guid}", UpdateCategory);
        fund.MapGet("/members", ListMembers);
        fund.MapPatch("/members/{id:guid}", UpdateMember);
        fund.MapDelete("/members/{id:guid}", RemoveMember);
        fund.MapGet("/invitations", ListInvitations);
        fund.MapPost("/invitations", CreateInvitation);
        fund.MapDelete("/invitations/{id:guid}", RevokeInvitation);
        api.MapPost("/invitations/accept", AcceptInvitation).RequireAuthorization();
    }

    private static async Task<IResult> ListFunds(HttpContext http, LedgerDb db, CancellationToken ct)
    {
        var userId = http.UserId();
        var owned = db.Funds.Where(row => row.OwnerId == userId)
            .Select(row => new { row.Id, row.Name, Role = "owner" });
        var shared = from member in db.Members
                     join fund in db.Funds on member.FundId equals fund.Id
                     where member.UserId == userId
                     select new { fund.Id, fund.Name, member.Role };
        return Results.Ok(await owned.Concat(shared).OrderBy(row => row.Name).ToListAsync(ct));
    }

    private static async Task<IResult> CreateFund(NameInput input, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (!LedgerRules.ValidName(input.Name))
            return Invalid("Nhập tên quỹ dài tối đa 100 ký tự.", "name");
        var fund = new Fund { Name = input.Name!.Trim(), OwnerId = http.UserId() };
        db.Funds.Add(fund);
        db.Categories.AddRange(DefaultCategories(fund.Id));
        await db.SaveChangesAsync(ct);
        return Results.Json(new FundPage(fund.Id, fund.Name, "owner"), statusCode: 201);
    }

    private static async Task<IResult> UpdateFund(Guid fundId, NameInput input, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (!LedgerRules.ValidName(input.Name))
            return Invalid("Nhập tên quỹ dài tối đa 100 ký tự.", "name");
        await using var change = await db.LockFund(fundId, ct);
        if (CheckRole(await db.FundRole(fundId, http.UserId(), ct), ownerOnly: true) is { } denied)
            return denied;
        var fund = await db.Funds.SingleOrDefaultAsync(row => row.Id == fundId, ct);
        if (fund is null)
            return Missing();
        fund.Name = input.Name!.Trim();
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        return Results.Ok(new FundPage(fund.Id, fund.Name, "owner"));
    }

    private static IEnumerable<Category> DefaultCategories(Guid fundId)
    {
        (string Parent, string[] Children)[] expenses =
        [
            ("Ăn uống", ["Đi chợ", "Cà phê"]),
            ("Hóa đơn", ["Điện nước", "Điện thoại", "Internet"]),
            ("Nhà cửa", ["Sửa chữa", "Đồ gia dụng"]),
            ("Di chuyển", ["Xăng xe", "Gửi xe"]),
            ("Mua sắm", ["Trang phục"]),
            ("Sức khỏe", ["Thuốc", "Bảo hiểm"]),
            ("Gia đình", ["Con cái", "Quà tặng"]),
            ("Học tập", []),
            ("Giải trí", ["Vui chơi", "Du lịch"]),
            ("Chi khác", []),
        ];
        (string Parent, string[] Children)[] incomes =
        [
            ("Lương", []),
            ("Thưởng", []),
            ("Thu khác", ["Kinh doanh", "Hoàn tiền"]),
        ];

        var list = new List<Category>();
        void AddGroups(IEnumerable<(string Parent, string[] Children)> groups, string kind)
        {
            foreach (var (parentName, children) in groups)
            {
                var parent = new Category { FundId = fundId, Name = parentName, Kind = kind };
                list.Add(parent);
                foreach (var childName in children)
                    list.Add(new Category { FundId = fundId, ParentId = parent.Id, Name = childName, Kind = kind });
            }
        }
        AddGroups(expenses, "expense");
        AddGroups(incomes, "income");
        return list;
    }

    private static async Task<IResult> ListAccounts(Guid fundId, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (await db.FundRole(fundId, http.UserId(), ct) is null)
            return Missing();
        var rows = await db.Accounts.Where(row => row.FundId == fundId)
            .OrderBy(row => row.ArchivedAt.HasValue).ThenBy(row => row.Name).ToListAsync(ct);
        return Results.Ok(rows.Select(AccountResponse));
    }

    private static object AccountResponse(MoneyAccount account) => new
    {
        account.Id, account.Name, account.Kind, openingBalance = Money(account.OpeningBalance),
        account.OpeningOn, account.ArchivedAt
    };

    private static async Task<IResult> CreateAccount(Guid fundId, AccountInput input, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (!LedgerRules.ValidName(input.Name) || !LedgerRules.IsAccountKind(input.Kind) ||
            !LedgerRules.TryAmount(input.OpeningBalance, true, out var balance) ||
            input.OpeningOn < new DateOnly(1900, 1, 1) || input.OpeningOn > LedgerRules.Today)
            return Invalid("Kiểm tra tên, loại, số dư ban đầu và ngày mở nguồn tiền.");
        await using var change = await db.LockFund(fundId, ct);
        if (CheckRole(await db.FundRole(fundId, http.UserId(), ct), ownerOnly: true) is { } denied)
            return denied;
        var account = new MoneyAccount
        {
            FundId = fundId, Name = input.Name!.Trim(), Kind = input.Kind!,
            OpeningBalance = balance, OpeningOn = input.OpeningOn
        };
        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        return Results.Json(AccountResponse(account), statusCode: 201);
    }

    private static async Task<IResult> UpdateAccount(Guid fundId, Guid id, AccountPatch input, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        await using var change = await db.LockFund(fundId, ct);
        if (CheckRole(await db.FundRole(fundId, http.UserId(), ct), ownerOnly: true) is { } denied)
            return denied;
        var account = await db.Accounts.SingleOrDefaultAsync(row => row.FundId == fundId && row.Id == id, ct);
        if (account is null)
            return Missing();
        var name = input.Name ?? account.Name;
        var openingOn = input.OpeningOn ?? account.OpeningOn;
        if (!LedgerRules.ValidName(name) || !LedgerRules.TryAmount(input.OpeningBalance ?? Money(account.OpeningBalance), true, out var balance) ||
            openingOn < new DateOnly(1900, 1, 1) || openingOn > LedgerRules.Today)
            return Invalid("Kiểm tra tên, số dư ban đầu và ngày mở nguồn tiền.");
        if ((balance != account.OpeningBalance || openingOn != account.OpeningOn) &&
            await db.Transactions.AnyAsync(row => row.FundId == fundId && (row.AccountId == id || row.TargetAccountId == id), ct))
            return Error(409, "opening_locked", "Nguồn tiền đã có giao dịch nên không thể đổi số dư đầu kỳ hoặc ngày mở.");
        account.Name = name.Trim();
        account.OpeningBalance = balance;
        account.OpeningOn = openingOn;
        if (input.Archived is { } archived)
            account.ArchivedAt = archived ? account.ArchivedAt ?? DateTimeOffset.UtcNow : null;
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        return Results.Ok(AccountResponse(account));
    }

    private static async Task<IResult> ListCategories(Guid fundId, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (await db.FundRole(fundId, http.UserId(), ct) is null)
            return Missing();
        return Results.Ok(await db.Categories.Where(row => row.FundId == fundId)
            .OrderBy(row => row.ArchivedAt.HasValue).ThenBy(row => row.ParentId.HasValue).ThenBy(row => row.Name).ToListAsync(ct));
    }

    private static async Task<IResult> CreateCategory(Guid fundId, CategoryInput input, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (!LedgerRules.ValidName(input.Name) || !LedgerRules.IsCategoryKind(input.Kind))
            return Invalid("Kiểm tra tên và loại danh mục.");
        await using var change = await db.LockFund(fundId, ct);
        if (CheckRole(await db.FundRole(fundId, http.UserId(), ct), ownerOnly: true) is { } denied)
            return denied;
        if (input.ParentId is { } parentId)
        {
            var parentError = await ValidateParentCategory(db, fundId, null, input.Kind!, parentId, null, ct);
            if (parentError is not null)
                return parentError;
        }
        var row = new Category { FundId = fundId, ParentId = input.ParentId, Name = input.Name!.Trim(), Kind = input.Kind! };
        if (await CategoryExists(db, row, row.Name, ct))
            return Error(409, "category_exists", "Danh mục này đã tồn tại.");
        db.Categories.Add(row);
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        return Results.Json(row, statusCode: 201);
    }

    private static async Task<IResult> UpdateCategory(Guid fundId, Guid id, CategoryPatch input, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        await using var change = await db.LockFund(fundId, ct);
        if (CheckRole(await db.FundRole(fundId, http.UserId(), ct), ownerOnly: true) is { } denied)
            return denied;
        var row = await db.Categories.SingleOrDefaultAsync(row => row.FundId == fundId && row.Id == id, ct);
        if (row is null)
            return Missing();
        var name = (input.Name ?? row.Name).Trim();
        if (!LedgerRules.ValidName(name))
            return Invalid("Nhập tên danh mục dài tối đa 100 ký tự.");
        var archived = input.Archived ?? row.ArchivedAt.HasValue;
        var nextParentId = input.ClearParent == true ? null : input.ParentId ?? row.ParentId;
        if (nextParentId is { } parentId && nextParentId != row.ParentId)
        {
            var parentError = await ValidateParentCategory(db, fundId, row.Id, row.Kind, parentId, row.ParentId, ct);
            if (parentError is not null)
                return parentError;
        }
        if (!archived && await CategoryExists(db, row, name, ct))
            return Error(409, "category_exists", "Danh mục này đã tồn tại.");
        row.Name = name;
        row.ParentId = nextParentId;
        row.ArchivedAt = archived ? row.ArchivedAt ?? DateTimeOffset.UtcNow : null;
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        return Results.Ok(row);
    }

    private static async Task<IResult?> ValidateParentCategory(LedgerDb db, Guid fundId, Guid? categoryId, string kind,
        Guid parentId, Guid? currentParentId, CancellationToken ct)
    {
        if (categoryId.HasValue && categoryId.Value == parentId)
            return Invalid("Danh mục không thể thuộc chính nó.", "parentId");
        var parent = await db.Categories.SingleOrDefaultAsync(row => row.FundId == fundId && row.Id == parentId, ct);
        if (parent is null)
            return Invalid("Nhóm chính không tồn tại trong quỹ.", "parentId");
        if (parent.Kind != kind)
            return Invalid("Nhóm chính phải cùng loại thu hoặc chi.", "parentId");
        if (parent.ParentId.HasValue)
            return Invalid("Chỉ hỗ trợ 2 cấp nhóm chính và mục con.", "parentId");
        if (parent.ArchivedAt.HasValue && parentId != currentParentId)
            return Invalid("Nhóm chính đã ngừng sử dụng.", "parentId");
        if (categoryId.HasValue && await db.Categories.AnyAsync(other => other.FundId == fundId && other.ParentId == categoryId.Value, ct))
            return Invalid("Nhóm này đang có mục con nên không thể chuyển thành mục con.", "parentId");
        return null;
    }

    private static Task<bool> CategoryExists(LedgerDb db, Category row, string name, CancellationToken ct) =>
        db.Categories.AnyAsync(other => other.FundId == row.FundId && other.Id != row.Id &&
            other.ArchivedAt == null && other.Kind == row.Kind && other.Name.ToLower() == name.ToLower(), ct);

    private static async Task<IResult> ListMembers(Guid fundId, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (CheckRole(await db.FundRole(fundId, http.UserId(), ct), ownerOnly: true) is { } denied)
            return denied;
        var rows = from member in db.Members
                   join user in db.Users on member.UserId equals user.Id
                   where member.FundId == fundId
                   orderby user.DisplayName
                   select new { member.UserId, username = user.UserName, user.DisplayName, member.Role };
        return Results.Ok(await rows.ToListAsync(ct));
    }

    private static Task<IResult> UpdateMember(Guid fundId, Guid id, RoleInput input, HttpContext http, LedgerDb db, CancellationToken ct) =>
        LedgerRules.IsMemberRole(input.Role)
            ? ChangeMember(fundId, id, input.Role, http, db, ct)
            : Task.FromResult(Invalid("Chọn quyền chỉ xem hoặc được sửa."));

    private static Task<IResult> RemoveMember(Guid fundId, Guid id, HttpContext http, LedgerDb db, CancellationToken ct) =>
        ChangeMember(fundId, id, null, http, db, ct);

    private static async Task<IResult> ChangeMember(Guid fundId, Guid id, string? role, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        await using var change = await db.LockFund(fundId, ct);
        if (CheckRole(await db.FundRole(fundId, http.UserId(), ct), ownerOnly: true) is { } denied)
            return denied;
        var row = await db.Members.SingleOrDefaultAsync(row => row.FundId == fundId && row.UserId == id, ct);
        if (row is null)
            return Missing();
        if (role is null)
            db.Members.Remove(row);
        else
            row.Role = role;
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ListInvitations(Guid fundId, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (CheckRole(await db.FundRole(fundId, http.UserId(), ct), ownerOnly: true) is { } denied)
            return denied;
        var now = DateTimeOffset.UtcNow;
        return Results.Ok(await db.Invitations.Where(row => row.FundId == fundId && row.RevokedAt == null &&
                row.AcceptedAt == null && row.ExpiresAt > now).OrderBy(row => row.ExpiresAt)
            .Select(row => new { row.Id, row.Username, row.Role, row.ExpiresAt }).ToListAsync(ct));
    }

    private static async Task<IResult> CreateInvitation(Guid fundId, InviteInput input, HttpContext http, LedgerDb db,
        IConfiguration configuration, CancellationToken ct)
    {
        if (!LedgerRules.TryUsername(input.Username, out var username) || !LedgerRules.IsMemberRole(input.Role))
            return Invalid("Kiểm tra tên đăng nhập và quyền của người nhận.");
        await using var change = await db.LockFund(fundId, ct);
        if (CheckRole(await db.FundRole(fundId, http.UserId(), ct), ownerOnly: true) is { } denied)
            return denied;
        var recipientId = await db.Users.Where(row => row.UserName == username).Select(row => (Guid?)row.Id).SingleOrDefaultAsync(ct);
        if (recipientId.HasValue && await db.FundRole(fundId, recipientId.Value, ct) is not null)
            return Error(409, "member_exists", "Người này đã có quyền trong quỹ.");
        var origin = configuration["PublicWebOrigin"]?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(origin))
            throw new InvalidOperationException("PublicWebOrigin is required.");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await db.Invitations.Where(row => row.FundId == fundId && row.Username == username &&
            row.AcceptedAt == null && row.RevokedAt == null && row.ExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.RevokedAt, now), ct);
        var row = new FundInvitation
        {
            FundId = fundId, CreatedBy = http.UserId(), Username = username, Role = input.Role!,
            TokenHash = Hash(token), ExpiresAt = now.AddDays(7)
        };
        db.Invitations.Add(row);
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        return Results.Json(new { row.Id, row.Username, row.Role, row.ExpiresAt, url = $"{origin}/loi-moi#{token}" }, statusCode: 201);
    }

    private static async Task<IResult> RevokeInvitation(Guid fundId, Guid id, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        await using var change = await db.LockFund(fundId, ct);
        if (CheckRole(await db.FundRole(fundId, http.UserId(), ct), ownerOnly: true) is { } denied)
            return denied;
        var row = await db.Invitations.SingleOrDefaultAsync(row => row.Id == id && row.FundId == fundId && row.AcceptedAt == null, ct);
        if (row is null)
            return Missing();
        row.RevokedAt ??= DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> AcceptInvitation(TokenInput input, HttpContext http, LedgerDb db, CancellationToken ct)
    {
        if (input.Token?.Length != 64)
            return Invalid("Liên kết mời không hợp lệ.");
        var hash = Hash(input.Token);
        var fundId = await db.Invitations.Where(row => row.TokenHash == hash).Select(row => (Guid?)row.FundId).SingleOrDefaultAsync(ct);
        if (!fundId.HasValue)
            return Missing();
        await using var change = await db.LockFund(fundId.Value, ct);
        var row = await db.Invitations.SingleAsync(row => row.TokenHash == hash, ct);
        if (row.RevokedAt.HasValue || row.AcceptedAt.HasValue || row.ExpiresAt <= DateTimeOffset.UtcNow)
            return Error(410, "invitation_expired", "Liên kết mời đã hết hạn, đã dùng hoặc đã bị thu hồi.");
        if (!string.Equals(row.Username, http.User.Identity?.Name, StringComparison.Ordinal))
            return Error(403, "invitation_recipient", "Hãy đăng nhập bằng tên được mời.");
        if (await db.FundRole(row.FundId, http.UserId(), ct) is not null)
            return Error(409, "member_exists", "Bạn đã có quyền trong quỹ này.");
        db.Members.Add(new FundMember { FundId = row.FundId, UserId = http.UserId(), Role = row.Role });
        row.AcceptedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
        return Results.Ok(new { row.FundId, row.Role });
    }

    private sealed record FundPage(Guid Id, string Name, string Role);
    private sealed record NameInput(string? Name);
    private sealed record AccountInput(string? Name, string? Kind, string? OpeningBalance, DateOnly OpeningOn);
    private sealed record AccountPatch(string? Name, string? OpeningBalance, DateOnly? OpeningOn, bool? Archived);
    private sealed record CategoryInput(string? Name, string? Kind, Guid? ParentId = null);
    private sealed record CategoryPatch(string? Name, bool? Archived, Guid? ParentId = null, bool? ClearParent = null);
    private sealed record RoleInput(string? Role);
    private sealed record InviteInput(string? Username, string? Role);
    private sealed record TokenInput(string? Token);
}
