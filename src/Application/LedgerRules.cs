using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ChiTieu.Domain;

namespace ChiTieu.Application;

public static partial class LedgerRules
{
    private const long MaximumAmount = 999_999_999_999_999;
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    public static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Vietnam).DateTime);
    public static bool CanWrite(string? role) => role is "owner" or "editor";
    public static bool IsMemberRole(string? role) => role is "viewer" or "editor";
    public static bool IsAccountKind(string? kind) => kind is "cash" or "bank";
    public static bool IsCategoryKind(string? kind) => kind is "income" or "expense";
    public static bool IsTransactionKind(string? kind) => IsCategoryKind(kind) || kind == "transfer";

    public static bool TryAmount(string? input, bool opening, out long amount) =>
        long.TryParse(input, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount)
        && amount <= MaximumAmount && amount >= (opening ? -MaximumAmount : 1)
        && amount.ToString(CultureInfo.InvariantCulture) == input;

    public static bool TryUsername(string? input, out string username)
    {
        username = input?.Trim().ToLowerInvariant() ?? "";
        return UsernamePattern().IsMatch(username);
    }

    public static bool ValidName(string? value) => value?.Trim().Length is > 0 and <= 100;
    public static string NormalizeNote(string value) =>
        Whitespace().Replace(value.Normalize(NormalizationForm.FormC).Trim(), " ").ToLowerInvariant();

    public static string? ValidateReferences(
        string kind, DateOnly day, MoneyAccount? source, MoneyAccount? target, Category? category,
        Guid? targetId, Guid? categoryId, Transaction? previous)
    {
        if (source is null || (source.ArchivedAt.HasValue && source.Id != previous?.AccountId))
            return "Nguồn tiền không khả dụng.";
        if (day < source.OpeningOn || day > Today)
            return "Ngày giao dịch phải nằm từ ngày mở nguồn đến hôm nay.";
        if (kind == "transfer")
        {
            if (target is null || target.Id == source.Id ||
                (target.ArchivedAt.HasValue && target.Id != previous?.TargetAccountId))
                return "Chọn nguồn nhận khác nguồn chuyển.";
            if (day < target.OpeningOn)
                return "Ngày giao dịch phải từ ngày mở nguồn nhận.";
            return categoryId.HasValue ? "Giao dịch chuyển tiền không có danh mục." : null;
        }
        if (targetId.HasValue)
            return "Nguồn nhận chỉ dùng khi chuyển tiền.";
        if (categoryId.HasValue && (category is null || category.Kind != kind ||
            (category.ArchivedAt.HasValue && category.Id != previous?.CategoryId)))
            return "Danh mục không khả dụng cho loại giao dịch này.";
        return null;
    }

    public static (Guid? CategoryId, bool AutoFill) Suggest(IEnumerable<Guid> recentCategories)
    {
        var ranked = recentCategories.GroupBy(id => id)
            .OrderByDescending(group => group.Count()).ToList();
        return ranked.Count == 0
            ? (null, false)
            : (ranked[0].Key, ranked.Count == 1 || ranked[0].Count() > ranked[1].Count());
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_.-]{2,49}$")]
    private static partial Regex UsernamePattern();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
